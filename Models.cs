using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;

namespace AEDictation
{
    public enum ActionType { Record, Calculator, Open, Media }

    public class ActionItem : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        private void N(params string[] names)
        {
            foreach (var n in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
        }

        private ActionType _type;
        private string _name = "", _target = "", _status = "", _kind = "";
        private int _vk, _mods;
        private bool _cap;

        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get => _name; set { _name = value; N(nameof(Name)); } }

        [JsonConverter(typeof(JsonStringEnumConverter))]
        public ActionType Type
        {
            get => _type;
            set
            {
                _type = value;
                if (_type == ActionType.Media && string.IsNullOrEmpty(_target)) _target = "PlayPause";
                N(nameof(Type), nameof(TypeIndex), nameof(IsOpen), nameof(IsMedia), nameof(NoTarget), nameof(Hint), nameof(Target));
            }
        }

        public string Target { get => _target; set { _target = value; N(nameof(Target)); } }
        public int Vk { get => _vk; set { _vk = value; N(nameof(Vk), nameof(ShortcutText)); } }
        public int Mods { get => _mods; set { _mods = value; N(nameof(Mods), nameof(ShortcutText)); } }

        [JsonIgnore] public int TypeIndex { get => (int)_type; set { if (value >= 0 && value <= 3) Type = (ActionType)value; } }
        [JsonIgnore] public bool IsOpen => _type == ActionType.Open;
        [JsonIgnore] public bool IsMedia => _type == ActionType.Media;
        [JsonIgnore] public bool NoTarget => !(IsOpen || IsMedia);
        [JsonIgnore] public string Hint => _type switch
        {
            ActionType.Record => "Press once to start dictation and again to stop. Silence also stops recording.",
            ActionType.Calculator => "Opens Windows Calculator.",
            ActionType.Open => "Opens the selected file, app, or URL.",
            _ => "Sends a media key such as play, next track, or volume."
        };
        [JsonIgnore] public bool IsCapturing { get => _cap; set { _cap = value; N(nameof(IsCapturing), nameof(ShortcutText)); } }
        [JsonIgnore] public string ShortcutText => _cap ? "Press shortcut now..." : KeyNames.Describe(_vk, _mods);
        [JsonIgnore] public string Status { get => _status; set { _status = value; N(nameof(Status)); } }
        [JsonIgnore] public string StatusKind { get => _kind; set { _kind = value; N(nameof(StatusKind)); } }
    }

    public static class KeyNames
    {
        public static string Describe(int vk, int mods)
        {
            var p = new List<string>();
            if ((mods & 2) != 0) p.Add("Ctrl");
            if ((mods & 1) != 0) p.Add("Alt");
            if ((mods & 4) != 0) p.Add("Shift");
            if ((mods & 8) != 0) p.Add("Win");
            p.Add(vk == 0 ? "(not set)" : Name(vk));
            return string.Join(" + ", p);
        }

        private static string Name(int vk)
        {
            switch (vk)
            {
                case 0xB7: return "Calculator";
                case 0xB6: return "Launch App 1";
                case 0xB4: return "Mail";
                case 0xAC: return "Browser Home";
                case 0xB3: return "Play/Pause";
                case 0xB0: return "Next Track";
                case 0xB1: return "Prev Track";
                case 0xB2: return "Stop";
                case 0xAD: return "Mute";
                case 0xAE: return "Volume Down";
                case 0xAF: return "Volume Up";
                default:
                    var k = KeyInterop.KeyFromVirtualKey(vk);
                    return k == Key.None ? "0x" + vk.ToString("X") : k.ToString();
            }
        }
    }

    public class AppSettings
    {
        [JsonPropertyName("provider")] public string Provider { get; set; } = "";
        [JsonPropertyName("gemini_api_key")] public string GeminiApiKey { get; set; } = "";
        [JsonPropertyName("gemini_model")] public string GeminiModel { get; set; } = "gemini-3.5-transcribe";
        [JsonPropertyName("groq_api_key")] public string GroqApiKey { get; set; } = "";
        [JsonPropertyName("deepgram_api_key")] public string DeepgramApiKey { get; set; } = "";
        [JsonPropertyName("language")] public string Language { get; set; } = "";

        // Read settings written by the older single-provider builds without
        // reusing a Gemini key with another provider.
        [JsonPropertyName("api_key")] public string LegacyGeminiKey { get; set; } = "";
        [JsonPropertyName("model")] public string LegacyGeminiModel { get; set; } = "";
        [JsonPropertyName("gemini_language")] public string LegacyGeminiLanguage { get; set; } = "";

        [JsonPropertyName("start_with_windows")] public bool StartWithWindows { get; set; }
        [JsonPropertyName("hotkey_vk")] public int LegacyVk { get; set; } = 0xB7;
        [JsonPropertyName("actions")] public List<ActionItem> Actions { get; set; }

        [JsonIgnore] public string ActiveApiKey =>
            Provider == "gemini" ? GeminiApiKey
            : Provider == "deepgram" ? DeepgramApiKey
            : GroqApiKey;

        [JsonIgnore] public string ProviderName =>
            Provider == "gemini" ? "Google Gemini"
            : Provider == "deepgram" ? "Deepgram Nova-3"
            : "Groq Whisper";

        public static string Dir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AEDictation");
        public static string FilePath => Path.Combine(Dir, "settings.json");

        private static readonly JsonSerializerOptions Opt = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        public static AppSettings Load()
        {
            AppSettings s = null;
            try
            {
                if (File.Exists(FilePath))
                    s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Opt);
            }
            catch (Exception e) { Log.Write("settings load failed: " + e.Message); }

            if (s == null) s = new AppSettings();

            // Older builds stored the Gemini key/model at the root level.
            if (string.IsNullOrWhiteSpace(s.GeminiApiKey) && !string.IsNullOrWhiteSpace(s.LegacyGeminiKey))
                s.GeminiApiKey = s.LegacyGeminiKey.Trim();
            if (string.IsNullOrWhiteSpace(s.GeminiModel))
                s.GeminiModel = string.IsNullOrWhiteSpace(s.LegacyGeminiModel)
                    ? "gemini-3.5-transcribe" : s.LegacyGeminiModel.Trim();
            // Google retired these for new keys (the API answers 404)
            if (s.GeminiModel == "gemini-2.0-flash-lite" || s.GeminiModel == "gemini-2.0-flash"
                || s.GeminiModel == "gemini-2.5-flash-lite")
                s.GeminiModel = "gemini-3.5-transcribe";
            // the old default was the 2.5 flash; it answered 1.4s once but
            // 8-9s on repeat while the transcribe model stayed at 1.4s
            if (s.GeminiModel == "gemini-2.5-flash")
                s.GeminiModel = "gemini-3.5-transcribe";

            if (!string.IsNullOrWhiteSpace(s.Provider))
                s.Provider = s.Provider.Trim().ToLowerInvariant();
            if (s.Provider != "groq" && s.Provider != "deepgram" && s.Provider != "gemini")
                s.Provider = "gemini";

            if (string.IsNullOrWhiteSpace(s.Language))
                s.Language = s.LegacyGeminiLanguage == "ar" ? "ar" : "ar-en";
            if (s.Language != "ar" && s.Language != "en" && s.Language != "ar-en")
                s.Language = "ar-en";

            if (s.Actions == null || s.Actions.Count == 0)
            {
                s.Actions = new List<ActionItem>
                {
                    new ActionItem { Name = "Voice dictation", Type = ActionType.Record,
                                     Vk = s.LegacyVk == 0 ? 0xB7 : (s.LegacyVk & 0xFFFF), Mods = 0 }
                };
            }

            // migrated: clear the legacy slots so the old key is not written twice
            s.LegacyGeminiKey = "";
            s.LegacyGeminiModel = "";
            s.LegacyGeminiLanguage = "";
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Opt));
            }
            catch (Exception e) { Log.Write("settings save failed: " + e.Message); }
        }
    }
}