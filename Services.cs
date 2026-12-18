using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;

namespace AEDictation
{
    public static class Log
    {
        private static readonly object L = new object();
        public static void Write(string m)
        {
            try
            {
                lock (L)
                {
                    Directory.CreateDirectory(AppSettings.Dir);
                    string path = Path.Combine(AppSettings.Dir, "dictate.log");
                    try
                    {
                        var fi = new FileInfo(path);
                        if (fi.Exists && fi.Length > 512 * 1024)
                        {
                            string old = path + ".old";
                            if (File.Exists(old)) File.Delete(old);
                            File.Move(path, old);
                        }
                    }
                    catch { }
                    File.AppendAllText(path,
                        DateTime.Now.ToString("s") + " " + m + Environment.NewLine);
                }
            }
            catch { }
        }
    }

    public sealed class AudioService : IDisposable
    {
        public const int SampleRate = 16000;
        private readonly AudioRecorder _r;

        public bool IsRecording => _r.IsRecording;

        public int DeviceId
        {
            get => _r.DeviceId;
            set => _r.DeviceId = value;
        }

        public int SilenceMs
        {
            get => _r.SilenceMs;
            set => _r.SilenceMs = value;
        }

        public event Action<float> Level;
        public event Action SilenceTimeout;

        public AudioService()
        {
            _r = new AudioRecorder();
            _r.Level += v => Level?.Invoke(v);
            _r.SilenceTimeout += () => SilenceTimeout?.Invoke();
        }

        public void Start() { _r.Start(); }

        public byte[] Stop()
        {
            byte[] raw = _r.Stop();
            byte[] trimmed = TrimSilence(raw);
            if (trimmed.Length != raw.Length)
                Log.Write("audio trim: " + raw.Length + " -> " + trimmed.Length + " bytes");
            return trimmed;
        }

        public static int Peak(short sample) => sample < 0 ? -sample : sample;

        public static byte[] TrimSilence(byte[] pcm)
        {
            const int frameSamples = SampleRate / 50;
            const int marginSamples = SampleRate / 4;
            int totalSamples = pcm.Length / 2;
            if (totalSamples < frameSamples) return pcm;

            int firstLoud = -1, lastLoud = -1;
            for (int f = 0; f * frameSamples < totalSamples; f++)
            {
                int peak = 0;
                int start = f * frameSamples;
                int end = Math.Min(totalSamples, start + frameSamples);
                for (int i = start; i < end; i++)
                {
                    int v = Peak(BitConverter.ToInt16(pcm, i * 2));
                    if (v > peak) peak = v;
                }
                if (peak > 700)
                {
                    if (firstLoud < 0) firstLoud = start;
                    lastLoud = end;
                }
            }
            if (firstLoud < 0) return new byte[0];

            int from = Math.Max(0, firstLoud - marginSamples);
            int to = Math.Min(totalSamples, lastLoud + marginSamples);
            var outBuf = new byte[(to - from) * 2];
            Array.Copy(pcm, from * 2, outBuf, 0, outBuf.Length);
            return outBuf;
        }

        public void Dispose() { _r.Dispose(); }
    }

    public sealed class TranscriptionResult
    {
        public string Text { get; set; } = "";
        public string ProviderUsed { get; set; } = "";
        public string Notice { get; set; } = "";
    }

    public static class SpeechToTextService
    {
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        private const string GroqModel = "whisper-large-v3-turbo";
        private const string DeepgramModel = "nova-3";
        private const string GeminiFallbackModel = "gemini-3.5-transcribe";

        private static readonly string[] AllProviders = { "gemini", "groq", "deepgram", "openai" };

        public static byte[] BuildWav(byte[] pcm)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(Encoding.ASCII.GetBytes("RIFF"));
                w.Write(36 + pcm.Length);
                w.Write(Encoding.ASCII.GetBytes("WAVE"));
                w.Write(Encoding.ASCII.GetBytes("fmt "));
                w.Write(16);
                w.Write((short)1);
                w.Write((short)1);
                w.Write(AudioService.SampleRate);
                w.Write(AudioService.SampleRate * 2);
                w.Write((short)2);
                w.Write((short)16);
                w.Write(Encoding.ASCII.GetBytes("data"));
                w.Write(pcm.Length);
                w.Write(pcm);
                w.Flush();
                return ms.ToArray();
            }
        }

        public static async Task<string> TranscribeAsync(AppSettings settings, byte[] pcm, CancellationToken ct = default)
        {
            var res = await TranscribeWithFallbackAsync(settings, pcm, ct);
            return res.Text;
        }

        public static async Task<TranscriptionResult> TranscribeWithFallbackAsync(
            AppSettings settings, byte[] pcm, CancellationToken ct = default)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (pcm == null || pcm.Length == 0)
                throw new InvalidOperationException("No audio was captured");
            if (string.IsNullOrWhiteSpace(settings.ActiveApiKey))
                throw new InvalidOperationException("Add your " + settings.ProviderName + " API key in Settings");

            string primary = (settings.Provider ?? "gemini").Trim().ToLowerInvariant();
            if (Array.IndexOf(AllProviders, primary) < 0) primary = "gemini";

            var order = new List<string> { primary };
            if (settings.AutoFallback)
            {
                foreach (string p in AllProviders)
                {
                    if (p != primary && !string.IsNullOrWhiteSpace(settings.KeyForProvider(p)))
                        order.Add(p);
                }
            }

            Exception firstError = null;
            for (int i = 0; i < order.Count; i++)
            {
                string prov = order[i];
                bool isFallback = i > 0;
                try
                {
                    string text = await TranscribeSingleProviderAsync(prov, settings, pcm, ct);
                    string notice = isFallback
                        ? $"Switched to {AppSettings.DisplayName(prov)} ({ShortReason(firstError)})"
                        : "";
                    if (isFallback)
                        Log.Write("fallback succeeded: " + primary + " -> " + prov + " (" + ShortReason(firstError) + ")");
                    return new TranscriptionResult
                    {
                        Text = text,
                        ProviderUsed = prov,
                        Notice = notice
                    };
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (settings.AutoFallback && i < order.Count - 1 && IsFallbackEligible(ex))
                {
                    if (firstError == null) firstError = ex;
                    Log.Write("provider " + prov + " failed (" + ShortReason(ex) + "), trying next configured provider");
                }
            }

            throw firstError ?? new InvalidOperationException("Transcription failed");
        }

        private static async Task<string> TranscribeSingleProviderAsync(
            string provider, AppSettings settings, byte[] pcm, CancellationToken ct)
        {
            if (provider == "gemini")
                return await TranscribeGeminiAsync(settings, pcm, ct);

            Exception last = null;
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    if (provider == "deepgram")
                        return await TranscribeDeepgramAsync(settings, pcm, ct);
                    if (provider == "openai")
                        return await TranscribeOpenAiAsync(settings, pcm, ct);
                    return await TranscribeGroqAsync(settings, pcm, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (TaskCanceledException)
                {
                    throw new InvalidOperationException("Request timed out. Check the connection and try again.");
                }
                catch (Exception ex) when (attempt < 3 && IsTransient(ex))
                {
                    last = ex;
                    Log.Write("retry " + attempt + "/3 (" + provider + ") after: " + ex.Message);
                    await Task.Delay(600 * attempt, ct);
                }
            }
            throw last ?? new InvalidOperationException("Transcription failed");
        }

        private static bool IsTransient(Exception ex)
        {
            if (ex is HttpRequestException) return true;
            string m = ex.Message ?? "";
            return m.Contains("API 429") || m.Contains("API 5");
        }

        private static bool IsFallbackEligible(Exception ex)
        {
            if (ex is HttpRequestException) return true;
            string m = ex.Message ?? "";
            return m.Contains("API 429") || m.Contains("API 503") || m.Contains("API 502")
                || m.Contains("API 504") || m.Contains("API 500") || m.Contains("API 404")
                || m.StartsWith("Request timed out", StringComparison.Ordinal);
        }

        private static string ShortReason(Exception ex)
        {
            if (ex == null) return "error";
            string m = ex.Message ?? "error";
            if (m.Contains("API 429")) return "rate limit 429";
            if (m.Contains("API 503")) return "busy 503";
            if (m.Contains("API 404")) return "model 404";
            if (m.StartsWith("Request timed out", StringComparison.Ordinal)) return "timeout";
            if (ex is HttpRequestException) return "network";
            return "unavailable";
        }

        // ---------- Groq Whisper ----------

        private static async Task<string> TranscribeGroqAsync(AppSettings s, byte[] pcm, CancellationToken ct)
        {
            using (var form = new MultipartFormDataContent())
            using (var file = new ByteArrayContent(BuildWav(pcm)))
            {
                file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
                form.Add(file, "file", "dictation.wav");
                form.Add(new StringContent(GroqModel), "model");
                form.Add(new StringContent("json"), "response_format");

                // Strict language lock: send ISO-639-1 language code for ar / en.
                // Never send a prompt field to Groq Whisper (measured 2026-12-14:
                // sending an English instruction prompt made Whisper translate Arabic).
                if (s.Language == "ar")
                    form.Add(new StringContent("ar"), "language");
                else if (s.Language == "en")
                    form.Add(new StringContent("en"), "language");

                using (var req = new HttpRequestMessage(HttpMethod.Post,
                    "https://api.groq.com/openai/v1/audio/transcriptions"))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", s.GroqApiKey.Trim());
                    req.Content = form;
                    var sw = Stopwatch.StartNew();
                    using (var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct))
                    {
                        string body = await resp.Content.ReadAsStringAsync();
                        sw.Stop();
                        Log.Write("timing groq: model=" + GroqModel + " lang=" + s.Language
                            + " audioKB=" + (pcm.Length / 1024) + " total=" + sw.ElapsedMilliseconds + "ms");
                        EnsureSuccess(resp, body, "Groq");
                        using (var doc = JsonDocument.Parse(body))
                            return doc.RootElement.TryGetProperty("text", out var t) ? t.GetString()?.Trim() : "";
                    }
                }
            }
        }

        // ---------- OpenAI (gpt-transcribe default) ----------

        private static async Task<string> TranscribeOpenAiAsync(AppSettings s, byte[] pcm, CancellationToken ct)
        {
            string model = string.IsNullOrWhiteSpace(s.OpenAiModel)
                ? AppSettings.DefaultOpenAiModel
                : s.OpenAiModel.Trim();

            using (var form = new MultipartFormDataContent())
            using (var file = new ByteArrayContent(BuildWav(pcm)))
            {
                file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
                form.Add(file, "file", "dictation.wav");
                form.Add(new StringContent(model), "model");
                form.Add(new StringContent("json"), "response_format");

                // Strict language lock: force ISO-639-1 language code when user chooses ar or en.
                // Omit language only in mixed ar-en mode so OpenAI preserves both verbatim.
                if (s.Language == "ar")
                    form.Add(new StringContent("ar"), "language");
                else if (s.Language == "en")
                    form.Add(new StringContent("en"), "language");

                using (var req = new HttpRequestMessage(HttpMethod.Post,
                    "https://api.openai.com/v1/audio/transcriptions"))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", s.OpenAiApiKey.Trim());
                    req.Content = form;
                    var sw = Stopwatch.StartNew();
                    using (var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct))
                    {
                        string body = await resp.Content.ReadAsStringAsync();
                        sw.Stop();
                        Log.Write("timing openai: model=" + model + " lang=" + s.Language
                            + " audioKB=" + (pcm.Length / 1024) + " total=" + sw.ElapsedMilliseconds + "ms");
                        EnsureSuccess(resp, body, "OpenAI");
                        using (var doc = JsonDocument.Parse(body))
                            return doc.RootElement.TryGetProperty("text", out var t) ? t.GetString()?.Trim() : "";
                    }
                }
            }
        }

        // ---------- Deepgram Nova-3 ----------

        private static async Task<string> TranscribeDeepgramAsync(AppSettings s, byte[] pcm, CancellationToken ct)
        {
            string language = s.Language == "ar" ? "ar-EG" : s.Language == "en" ? "en" : "multi";
            string url = "https://api.deepgram.com/v1/listen?model=" + DeepgramModel
                + "&language=" + Uri.EscapeDataString(language)
                + "&smart_format=true&punctuate=true";

            using (var req = new HttpRequestMessage(HttpMethod.Post, url))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Token", s.DeepgramApiKey.Trim());
                req.Content = new ByteArrayContent(BuildWav(pcm));
                req.Content.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");

                var sw = Stopwatch.StartNew();
                using (var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    string body = await resp.Content.ReadAsStringAsync();
                    sw.Stop();
                    Log.Write("timing deepgram: model=" + DeepgramModel + " language=" + language
                        + " audioKB=" + (pcm.Length / 1024) + " total=" + sw.ElapsedMilliseconds + "ms");
                    EnsureSuccess(resp, body, "Deepgram");
                    using (var doc = JsonDocument.Parse(body))
                    {
                        if (!doc.RootElement.TryGetProperty("results", out var results) ||
                            !results.TryGetProperty("channels", out var channels) ||
                            channels.GetArrayLength() == 0)
                            return "";
                        var alternatives = channels[0].GetProperty("alternatives");
                        if (alternatives.GetArrayLength() == 0) return "";
                        return alternatives[0].TryGetProperty("transcript", out var transcript)
                            ? transcript.GetString()?.Trim() : "";
                    }
                }
            }
        }

        // ---------- Google Gemini ----------

        private static string GeminiPrompt(string language)
        {
            switch (language)
            {
                case "ar":
                    return "STRICT LANGUAGE LOCK: ARABIC ONLY. " +
                           "Transcribe speech in Arabic script only, exactly as spoken (Egyptian dialect is fine). " +
                           "Do NOT auto-detect another language. Do NOT translate into English or any other language. " +
                           "If a non-Arabic word is spoken, transliterate it into Arabic script. " +
                           "Return only the Arabic transcribed text with punctuation, no commentary.";
                case "en":
                    return "STRICT LANGUAGE LOCK: ENGLISH ONLY. " +
                           "Transcribe speech in English only, exactly as spoken. " +
                           "Do NOT auto-detect another language. Do NOT translate from or into Arabic or any other language. " +
                           "Return only the English transcribed text with punctuation, no commentary.";
                default:
                    return "Transcribe Arabic and English speech only, exactly as spoken " +
                           "(Egyptian dialect is fine). Keep English words in English and Arabic words " +
                           "in Arabic - do not translate. Ignore any other language. " +
                           "Return only the transcribed text, with punctuation, no commentary.";
            }
        }

        private static async Task<string> TranscribeGeminiAsync(AppSettings s, byte[] pcm, CancellationToken ct)
        {
            try
            {
                return await TranscribeGeminiOnceAsync(s, pcm, null, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (InvalidOperationException ex) when (
                ex.Message.StartsWith("Gemini API 404", StringComparison.Ordinal) &&
                s.GeminiModel != GeminiFallbackModel)
            {
                Log.Write("gemini model retired (" + s.GeminiModel + "), falling back to " + GeminiFallbackModel);
                s.GeminiModel = GeminiFallbackModel;
                s.Save();
                return await TranscribeGeminiOnceAsync(s, pcm, GeminiFallbackModel, ct);
            }
            catch (InvalidOperationException ex) when (
                (ex.Message.StartsWith("Gemini API 503", StringComparison.Ordinal) ||
                 ex.Message.StartsWith("Gemini API 429", StringComparison.Ordinal)) &&
                s.GeminiModel != GeminiFallbackModel)
            {
                Log.Write("gemini busy (" + ex.Message.Substring(0, Math.Min(60, ex.Message.Length))
                    + "), retrying with " + GeminiFallbackModel);
                return await TranscribeGeminiOnceAsync(s, pcm, GeminiFallbackModel, ct);
            }
            catch (TaskCanceledException)
            {
                throw new InvalidOperationException("Request timed out. Check the connection and try again.");
            }
        }

        private static async Task<string> TranscribeGeminiOnceAsync(
            AppSettings s, byte[] pcm, string forcedModel, CancellationToken ct)
        {
            string model = forcedModel;
            if (string.IsNullOrWhiteSpace(model))
                model = string.IsNullOrWhiteSpace(s.GeminiModel) ? AppSettings.DefaultGeminiModel : s.GeminiModel.Trim();
            string b64 = Convert.ToBase64String(BuildWav(pcm));

            string m = model.ToLowerInvariant();
            object generationConfig;
            if (m.Contains("transcribe") || m.Contains("tts") || m.Contains("image"))
                generationConfig = new { temperature = 0 };
            else if (m.Contains("2.5"))
                generationConfig = new { temperature = 0, thinkingConfig = new { thinkingBudget = 0 } };
            else if (m.Contains("3.") || m.Contains("4.") || m.Contains("latest"))
                generationConfig = new { temperature = 0, thinkingConfig = new { thinkingLevel = "MINIMAL" } };
            else
                generationConfig = new { temperature = 0 };

            string body = JsonSerializer.Serialize(new
            {
                contents = new[]
                {
                    new { parts = new object[]
                    {
                        new { text = GeminiPrompt(s.Language) },
                        new { inline_data = new { mime_type = "audio/wav", data = b64 } }
                    } }
                },
                generationConfig
            });

            string url = "https://generativelanguage.googleapis.com/v1beta/models/" +
                         Uri.EscapeDataString(model) + ":generateContent";

            using (var req = new HttpRequestMessage(HttpMethod.Post, url))
            {
                req.Headers.Add("x-goog-api-key", s.GeminiApiKey.Trim());
                req.Content = new StringContent(body, Encoding.UTF8, "application/json");

                var sw = Stopwatch.StartNew();
                using (var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    string text = await resp.Content.ReadAsStringAsync();
                    sw.Stop();
                    Log.Write("timing gemini: model=" + model + " lang=" + s.Language
                        + " audioKB=" + (pcm.Length / 1024) + " total=" + sw.ElapsedMilliseconds + "ms");
                    EnsureSuccess(resp, text, "Gemini");
                    using (var doc = JsonDocument.Parse(text))
                    {
                        if (!doc.RootElement.TryGetProperty("candidates", out var c) || c.GetArrayLength() == 0)
                            return "";
                        if (!c[0].TryGetProperty("content", out var ctEl) || !ctEl.TryGetProperty("parts", out var parts))
                            return "";
                        var sb = new StringBuilder();
                        foreach (var p in parts.EnumerateArray())
                            if (p.TryGetProperty("text", out var t)) sb.Append(t.GetString());
                        return sb.ToString().Trim();
                    }
                }
            }
        }

        // ---------- lightweight key verification ----------

        public static async Task<(bool Ok, string Message)> TestConnectionAsync(
            string provider, string apiKey, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(apiKey))
                return (false, "Paste an API key first");

            string key = apiKey.Trim();
            HttpRequestMessage req;
            if (provider == "gemini")
            {
                req = new HttpRequestMessage(HttpMethod.Get,
                    "https://generativelanguage.googleapis.com/v1beta/models?pageSize=1");
                req.Headers.Add("x-goog-api-key", key);
            }
            else if (provider == "deepgram")
            {
                req = new HttpRequestMessage(HttpMethod.Get, "https://api.deepgram.com/v1/projects");
                req.Headers.Authorization = new AuthenticationHeaderValue("Token", key);
            }
            else if (provider == "openai")
            {
                req = new HttpRequestMessage(HttpMethod.Get, "https://api.openai.com/v1/models");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            }
            else
            {
                req = new HttpRequestMessage(HttpMethod.Get, "https://api.groq.com/openai/v1/models");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            }

            try
            {
                using (req)
                {
                    var sw = Stopwatch.StartNew();
                    using (var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct))
                    {
                        sw.Stop();
                        if (resp.IsSuccessStatusCode)
                            return (true, $"Connected ({sw.ElapsedMilliseconds} ms)");
                        int code = (int)resp.StatusCode;
                        if (code == 401 || code == 403)
                            return (false, $"Invalid or unauthorized key (HTTP {code})");
                        return (false, $"Server responded HTTP {code}");
                    }
                }
            }
            catch (TaskCanceledException)
            {
                return (false, "Connection timed out");
            }
            catch (Exception ex)
            {
                return (false, "Network error: " + ex.Message);
            }
        }

        private static void EnsureSuccess(HttpResponseMessage response, string body, string provider)
        {
            if (response.IsSuccessStatusCode) return;
            string detail = body ?? "";
            try
            {
                using (var doc = JsonDocument.Parse(body))
                {
                    if (doc.RootElement.TryGetProperty("error", out var error))
                    {
                        if (error.ValueKind == JsonValueKind.Object &&
                            error.TryGetProperty("message", out var message))
                            detail = message.GetString();
                        else detail = error.ToString();
                    }
                    else if (doc.RootElement.TryGetProperty("err_msg", out var err))
                        detail = err.GetString();
                }
            }
            catch { }
            if (string.IsNullOrWhiteSpace(detail)) detail = response.ReasonPhrase;
            if (detail.Length > 220) detail = detail.Substring(0, 220);
            throw new InvalidOperationException(provider + " API " + (int)response.StatusCode + ": " + detail);
        }
    }

    public static class UpdateChecker
    {
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };

        public static async Task<(bool HasUpdate, string LatestVersion, string Url, string Message)> CheckLatestAsync(
            string currentVersion)
        {
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get,
                    "https://api.github.com/repos/Elmoshy/aedictation/releases/latest"))
                {
                    req.Headers.UserAgent.ParseAdd("AEDictation/" + (currentVersion ?? "2.3.0"));
                    req.Headers.Accept.ParseAdd("application/vnd.github+json");
                    using (var resp = await Http.SendAsync(req))
                    {
                        if (!resp.IsSuccessStatusCode)
                            return (false, "", "https://github.com/Elmoshy/aedictation/releases",
                                "Could not check releases (HTTP " + (int)resp.StatusCode + ")");
                        string body = await resp.Content.ReadAsStringAsync();
                        using (var doc = JsonDocument.Parse(body))
                        {
                            string tag = doc.RootElement.TryGetProperty("tag_name", out var t) ? t.GetString() : "";
                            string url = doc.RootElement.TryGetProperty("html_url", out var u)
                                ? u.GetString()
                                : "https://github.com/Elmoshy/aedictation/releases";
                            string cleanLatest = (tag ?? "").Trim().TrimStart('v', 'V');
                            string cleanCur = (currentVersion ?? "").Trim().TrimStart('v', 'V');
                            if (Version.TryParse(cleanLatest, out var vLatest) && Version.TryParse(cleanCur, out var vCur))
                            {
                                if (vLatest > vCur)
                                    return (true, cleanLatest, url, $"Update available: v{cleanLatest}");
                                return (false, cleanLatest, url, $"You are up to date (v{cleanCur})");
                            }
                            return (false, cleanLatest, url, string.IsNullOrEmpty(cleanLatest)
                                ? "No release version found"
                                : $"Latest release: v{cleanLatest}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                return (false, "", "https://github.com/Elmoshy/aedictation/releases", "Check failed: " + ex.Message);
            }
        }
    }

    public static class Paster
    {
        public static async Task PasteAsync(string text)
        {
            var d = Application.Current.Dispatcher;

            System.Windows.IDataObject oldData = null;
            bool hadData = false;
            await d.InvokeAsync(() =>
            {
                try
                {
                    oldData = Clipboard.GetDataObject();
                    hadData = oldData != null && oldData.GetFormats().Length > 0;
                }
                catch { }
            });
            for (int i = 0; i < 5; i++)
            {
                bool ok = false;
                await d.InvokeAsync(() =>
                {
                    try { Clipboard.SetText(text); ok = true; }
                    catch { }
                });
                if (ok) break;
                await Task.Delay(40);
            }
            await Task.Delay(120);
            // Always release Ctrl and V in finally so Ctrl can never get stuck down
            try
            {
                Keys.Send(0x11, false);
                Keys.Send(0x56, false);
                Keys.Send(0x56, true);
            }
            finally
            {
                Keys.Send(0x11, true);
            }
            await Task.Delay(400);
            if (hadData)
                await d.InvokeAsync(() =>
                {
                    try { Clipboard.SetDataObject(oldData, true); }
                    catch (Exception ex) { Log.Write("clipboard restore failed: " + ex.Message); }
                });
        }
    }

    public static class Keys
    {
        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        public static void Send(byte vk, bool up, bool extended = false)
        {
            uint f = (up ? 0x2u : 0u) | (extended ? 0x1u : 0u);
            keybd_event(vk, 0, f, UIntPtr.Zero);
        }

        public static void Media(string name)
        {
            byte vk;
            switch (name)
            {
                case "Next": vk = 0xB0; break;
                case "Prev": vk = 0xB1; break;
                case "Stop": vk = 0xB2; break;
                case "Mute": vk = 0xAD; break;
                case "VolDown": vk = 0xAE; break;
                case "VolUp": vk = 0xAF; break;
                default: vk = 0xB3; break;
            }
            Send(vk, false, true);
            Send(vk, true, true);
        }
    }

    public static class Startup
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "AEDictation";

        public static bool IsEnabled()
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k?.GetValue(ValueName) != null; }
            catch { return false; }
        }

        public static void Set(bool enable)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (enable) k.SetValue(ValueName, "\"" + Environment.ProcessPath + "\"");
                    else k.DeleteValue(ValueName, false);
                }
            }
            catch (Exception e) { Log.Write("startup toggle failed: " + e.Message); }
        }
    }
}