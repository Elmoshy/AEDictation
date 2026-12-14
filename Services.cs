using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Diagnostics;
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
                        // the log contains the transcribed text, so cap its size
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

        /// <summary>waveIn device index, or -1 for the system default.</summary>
        public int DeviceId
        {
            get => _r.DeviceId;
            set => _r.DeviceId = value;
        }

        /// <summary>Silence in milliseconds that stops a recording. 0 = never.</summary>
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

        /// <summary>
        /// Absolute value of a PCM sample, safe for short.MinValue where
        /// Math.Abs(short) throws an OverflowException.
        /// </summary>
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

    public static class SpeechToTextService
    {
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        private const string GroqModel = "whisper-large-v3-turbo";
        private const string DeepgramModel = "nova-3";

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

        public static async Task<string> TranscribeAsync(AppSettings settings, byte[] pcm)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (pcm == null || pcm.Length == 0)
                throw new InvalidOperationException("No audio was captured");
            if (string.IsNullOrWhiteSpace(settings.ActiveApiKey))
                throw new InvalidOperationException("Add your " + settings.ProviderName + " API key in Settings");

            if (string.Equals(settings.Provider, "gemini", StringComparison.OrdinalIgnoreCase))
                return await TranscribeGeminiAsync(settings, pcm);

            // Groq and Deepgram used to be one-shot: a single 429/503 or a dropped
            // connection failed the whole dictation. Retry transient errors twice.
            bool deepgram = string.Equals(settings.Provider, "deepgram", StringComparison.OrdinalIgnoreCase);
            Exception last = null;
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    return deepgram
                        ? await TranscribeDeepgramAsync(settings, pcm)
                        : await TranscribeGroqAsync(settings, pcm);
                }
                catch (TaskCanceledException)
                {
                    throw new InvalidOperationException("Request timed out. Check the connection and try again.");
                }
                catch (Exception ex) when (attempt < 3 && IsTransient(ex))
                {
                    last = ex;
                    Log.Write("retry " + attempt + "/3 after: " + ex.Message);
                    await Task.Delay(600 * attempt);
                }
            }
            throw last ?? new InvalidOperationException("Transcription failed");
        }

        private static bool IsTransient(Exception ex)
        {
            if (ex is HttpRequestException) return true;
            string m = ex.Message ?? "";
            return m.StartsWith("Groq API 429", StringComparison.Ordinal)
                || m.StartsWith("Deepgram API 429", StringComparison.Ordinal)
                || m.StartsWith("Groq API 5", StringComparison.Ordinal)
                || m.StartsWith("Deepgram API 5", StringComparison.Ordinal);
        }

        private static async Task<string> TranscribeGroqAsync(AppSettings s, byte[] pcm)
        {
            using (var form = new MultipartFormDataContent())
            using (var file = new ByteArrayContent(BuildWav(pcm)))
            {
                file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
                form.Add(file, "file", "dictation.wav");
                form.Add(new StringContent(GroqModel), "model");
                form.Add(new StringContent("json"), "response_format");

                if (s.Language == "ar")
                    form.Add(new StringContent("ar"), "language");
                else if (s.Language == "en")
                    form.Add(new StringContent("en"), "language");

                // No "prompt" field on purpose. Measured on 2026-12-14: sending
                // "Egyptian Arabic. Transcribe exactly as spoken..." made
                // whisper-large-v3 return an English translation of Arabic audio
                // instead of the Arabic text. Without the prompt the same clip
                // came back verbatim. The language field is enough.

                using (var req = new HttpRequestMessage(HttpMethod.Post,
                    "https://api.groq.com/openai/v1/audio/transcriptions"))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", s.GroqApiKey.Trim());
                    req.Content = form;
                    var sw = Stopwatch.StartNew();
                    using (var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead))
                    {
                        string body = await resp.Content.ReadAsStringAsync();
                        sw.Stop();
                        Log.Write("timing groq: model=" + GroqModel + " audioKB=" + (pcm.Length / 1024)
                            + " total=" + sw.ElapsedMilliseconds + "ms");
                        EnsureSuccess(resp, body, "Groq");
                        using (var doc = JsonDocument.Parse(body))
                            return doc.RootElement.TryGetProperty("text", out var t) ? t.GetString()?.Trim() : "";
                    }
                }
            }
        }

        private static async Task<string> TranscribeDeepgramAsync(AppSettings s, byte[] pcm)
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
                using (var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead))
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

        // Measured on 2026-12-14, same 7 s Egyptian-Arabic clip, same network,
        // two runs each: gemini-transcribe-1 628/636 ms, gemini-3.5-transcribe
        // 769/1559 ms, gemini-3.5-flash-lite 942/1092 ms, gemini-3.1-flash-lite
        // 2335 ms, gemini-flash-lite-latest 3749 ms, gemini-3.5-flash 503 after
        // 104 s. transcribe-1 won, so it is the default and 3.5-transcribe (the
        // previous default, still fast) is the safety net.
        private const string GeminiDefaultModel = "gemini-transcribe-1";
        private const string GeminiFallbackModel = "gemini-3.5-transcribe";

        private static string GeminiPrompt(string language)
        {
            switch (language)
            {
                case "ar":
                    return "Transcribe Arabic speech only, exactly as spoken (Egyptian dialect is fine). " +
                           "Ignore any non-Arabic speech. Return only the Arabic transcribed text, " +
                           "with punctuation, no commentary.";
                case "en":
                    return "Transcribe English speech only, exactly as spoken. " +
                           "Ignore any non-English speech. Return only the transcribed text, " +
                           "with punctuation, no commentary.";
                default:
                    return "Transcribe Arabic and English speech only, exactly as spoken " +
                           "(Egyptian dialect is fine). Keep English words in English and Arabic words " +
                           "in Arabic - do not translate. Ignore any other language. " +
                           "Return only the transcribed text, with punctuation, no commentary.";
            }
        }

        private static async Task<string> TranscribeGeminiAsync(AppSettings s, byte[] pcm)
        {
            try
            {
                return await TranscribeGeminiOnceAsync(s, pcm);
            }
            catch (InvalidOperationException ex) when (
                ex.Message.StartsWith("Gemini API 404", StringComparison.Ordinal) &&
                s.GeminiModel != GeminiFallbackModel)
            {
                // Google retired this model -> switch once and save, so the user
                // never lands on a dead model again unless they pick one manually
                Log.Write("gemini model retired (" + s.GeminiModel + "), falling back to " + GeminiFallbackModel);
                s.GeminiModel = GeminiFallbackModel;
                s.Save();
                return await TranscribeGeminiOnceAsync(s, pcm);
            }
            catch (InvalidOperationException ex) when (
                (ex.Message.StartsWith("Gemini API 503", StringComparison.Ordinal) ||
                 ex.Message.StartsWith("Gemini API 429", StringComparison.Ordinal)) &&
                s.GeminiModel != GeminiFallbackModel)
            {
                // "high demand" / rate limit is temporary: retry with the fallback
                // model for this recording only, without changing the setting
                Log.Write("gemini busy (" + ex.Message.Substring(0, Math.Min(60, ex.Message.Length))
                    + "), retrying with " + GeminiFallbackModel);
                return await TranscribeGeminiOnceAsync(s, pcm, GeminiFallbackModel);
            }
            catch (TaskCanceledException)
            {
                throw new InvalidOperationException("Request timed out. Check the connection and try again.");
            }
        }

        private static async Task<string> TranscribeGeminiOnceAsync(AppSettings s, byte[] pcm, string forcedModel = null)
        {
            string model = forcedModel;
            if (string.IsNullOrWhiteSpace(model))
                model = string.IsNullOrWhiteSpace(s.GeminiModel) ? GeminiDefaultModel : s.GeminiModel.Trim();
            string b64 = Convert.ToBase64String(BuildWav(pcm));

            // Thinking is OFF for the fastest reply (verified against the API):
            // 2.5 models take thinkingBudget=0, 3.x/4.x/latest take
            // thinkingLevel=MINIMAL. The dedicated transcribe models reject any
            // thinking config with HTTP 400, so they get a plain config.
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
                // header instead of ?key= so the key never ends up in a URL log
                req.Headers.Add("x-goog-api-key", s.GeminiApiKey.Trim());
                req.Content = new StringContent(body, Encoding.UTF8, "application/json");

                var sw = Stopwatch.StartNew();
                using (var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead))
                {
                    string text = await resp.Content.ReadAsStringAsync();
                    sw.Stop();
                    Log.Write("timing gemini: model=" + model + " audioKB=" + (pcm.Length / 1024)
                        + " total=" + sw.ElapsedMilliseconds + "ms");
                    EnsureSuccess(resp, text, "Gemini");
                    using (var doc = JsonDocument.Parse(text))
                    {
                        if (!doc.RootElement.TryGetProperty("candidates", out var c) || c.GetArrayLength() == 0)
                            return "";
                        if (!c[0].TryGetProperty("content", out var ct) || !ct.TryGetProperty("parts", out var parts))
                            return "";
                        var sb = new StringBuilder();
                        foreach (var p in parts.EnumerateArray())
                            if (p.TryGetProperty("text", out var t)) sb.Append(t.GetString());
                        return sb.ToString().Trim();
                    }
                }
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

    public static class Paster
    {
        public static async Task PasteAsync(string text)
        {
            var d = Application.Current.Dispatcher;

            // back up the whole clipboard (text, image, files...), not only text:
            // restoring just text used to throw away a screenshot the user had copied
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
                for (int i = 0; i < 5; i++)
                {
                    try { Clipboard.SetText(text); break; }
                    catch { System.Threading.Thread.Sleep(40); }
                }
            });
            await Task.Delay(120);
            Keys.Send(0x11, false); Keys.Send(0x56, false);
            Keys.Send(0x56, true); Keys.Send(0x11, true);
            // give the target app time to read the clipboard before restoring it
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