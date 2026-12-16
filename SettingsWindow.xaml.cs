using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace AEDictation
{
    public partial class SettingsWindow : Window
    {
        private readonly AppSettings _s;
        private readonly HotkeyService _hk;
        private readonly ObservableCollection<ActionItem> _items;
        private ActionItem _capturing;
        private bool _loading;
        private string _loadedProvider;

        public SettingsWindow(AppSettings s, HotkeyService hk)
        {
            InitializeComponent();
            Opacity = 0;
            Loaded += (_, __) => BeginAnimation(OpacityProperty,
                new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
                { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } });
            SourceInitialized += (_, __) => ApplyDarkTitleBar();
            _s = s;
            _hk = hk;
            _items = new ObservableCollection<ActionItem>(s.Actions);
            List.ItemsSource = _items;

            _loading = true;
            ProviderBox.SelectedValue = s.Provider;
            _loadedProvider = s.Provider;
            ApiBox.Text = s.ActiveApiKey;
            ModelBox.Text = s.GeminiModel ?? "gemini-transcribe-1";
            LanguageBox.SelectedValue = s.Language ?? "ar-en";
            StartupChk.IsChecked = Startup.IsEnabled();

            SilenceBox.SelectedValue = s.SilenceMs.ToString();
            if (SilenceBox.SelectedIndex < 0) SilenceBox.SelectedValue = "1200";

            MicBox.Items.Add(new ComboBoxItem { Content = "System default", Tag = "-1" });
            foreach (var d in AudioRecorder.GetDevices())
                MicBox.Items.Add(new ComboBoxItem { Content = d.Name, Tag = d.Index.ToString() });
            MicBox.SelectedValue = s.MicDevice.ToString();
            if (MicBox.SelectedIndex < 0) MicBox.SelectedIndex = 0;

            LogChk.IsChecked = s.LogTranscripts;
            _loading = false;

            UpdateProviderHelp();
            ShowPage("engine");
            _hk.RegisterAll(_s.Actions);
        }

        // ---------- navigation ----------
        private void OnNav(object sender, RoutedEventArgs e)
        {
            ShowPage((string)((FrameworkElement)sender).Tag ?? "engine");
        }

        private void ShowPage(string page)
        {
            if (EnginePage == null) return;
            var target = page == "actions" ? (UIElement)ActionsPage : page == "about" ? (UIElement)AboutPage : EnginePage;
            SetPage(EnginePage, target == EnginePage);
            SetPage(ActionsPage, target == ActionsPage);
            SetPage(AboutPage, target == AboutPage);
            Highlight(NavEngine, page == "engine");
            Highlight(NavActions, page == "actions");
            Highlight(NavAbout, page == "about");
            MainScroll.ScrollToTop();
        }

        private static void SetPage(UIElement page, bool show)
        {
            if (page == null) return;
            if (show)
            {
                if (page.Visibility == Visibility.Visible && page.Opacity > 0.99) return;
                page.Visibility = Visibility.Visible;
                page.Opacity = 0;
                page.RenderTransform = new System.Windows.Media.TranslateTransform(0, 10);
                page.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
                { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } });
                ((System.Windows.Media.TranslateTransform)page.RenderTransform).BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,
                    new System.Windows.Media.Animation.DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(260))
                    { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } });
            }
            else
            {
                page.Visibility = Visibility.Collapsed;
                page.Opacity = 0;
            }
        }

        private static void Highlight(Button nav, bool active)
        {
            if (nav == null) return;
            nav.Background = active
                ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x24, 0x2E, 0xCC, 0x71))
                : System.Windows.Media.Brushes.Transparent;
            nav.Foreground = active
                ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x5B, 0xE0, 0x92))
                : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xB9, 0xC0, 0xCC));
        }

        private void OnProviderChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || ProviderBox == null || ApiBox == null) return;
            SaveKeyFor(_loadedProvider, ApiBox.Text);
            _loadedProvider = ProviderBox.SelectedValue as string ?? "groq";
            ApiBox.Text = KeyFor(_loadedProvider);
            UpdateProviderHelp();
        }

        private string KeyFor(string provider)
        {
            if (provider == "gemini") return _s.GeminiApiKey;
            return provider == "deepgram" ? _s.DeepgramApiKey : _s.GroqApiKey;
        }

        private void SaveKeyFor(string provider, string value)
        {
            if (provider == "gemini") _s.GeminiApiKey = value?.Trim() ?? "";
            else if (provider == "deepgram") _s.DeepgramApiKey = value?.Trim() ?? "";
            else _s.GroqApiKey = value?.Trim() ?? "";
        }

        private void UpdateProviderHelp()
        {
            if (ProviderHelp == null || GetKeyButton == null) return;
            string p = _loadedProvider ?? "gemini";
            if (GeminiModelPanel != null)
                GeminiModelPanel.Visibility = p == "gemini" ? Visibility.Visible : Visibility.Collapsed;

            if (p == "gemini")
            {
                ProviderHelp.Text = "Google Gemini | Arabic, English, or mixed Arabic + English. Free key from Google AI Studio.";
                GetKeyButton.Tag = "https://aistudio.google.com/apikey";
            }
            else if (p == "deepgram")
            {
                ProviderHelp.Text = "Deepgram Nova-3 | Egyptian Arabic (ar-EG), English, or mixed Arabic + English";
                GetKeyButton.Tag = "https://console.deepgram.com/";
            }
            else
            {
                ProviderHelp.Text = "Groq Whisper Large v3 Turbo | Fast multilingual transcription";
                GetKeyButton.Tag = "https://console.groq.com/keys";
            }
        }

        private void OnAdd(object sender, RoutedEventArgs e)
        {
            var a = new ActionItem { Name = "New action", Type = ActionType.Open };
            // newest first, so the card appears right under the button instead of
            // at the far bottom of the list (looked like nothing happened)
            _items.Insert(0, a);
            _s.Actions.Insert(0, a);
            _hk.RegisterAll(_s.Actions);
            ShowPage("actions");
        }

        private void OnDelete(object sender, RoutedEventArgs e)
        {
            var a = (ActionItem)((FrameworkElement)sender).Tag;
            _items.Remove(a);
            _s.Actions.Remove(a);
            _hk.RegisterAll(_s.Actions);
        }

        private void OnOpenSettingsFolder(object sender, RoutedEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo(AppSettings.Dir) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Write("open settings folder failed: " + ex.Message); }
        }

        private void OnOpenLog(object sender, RoutedEventArgs e)
        {
            try
            {
                string log = System.IO.Path.Combine(AppSettings.Dir, "dictate.log");
                if (!System.IO.File.Exists(log)) System.IO.File.WriteAllText(log, "");
                Process.Start(new ProcessStartInfo(log) { UseShellExecute = true });
            }
            catch (Exception ex) { Log.Write("open log failed: " + ex.Message); }
        }

        private void OnBrowse(object sender, RoutedEventArgs e)
        {
            var a = (ActionItem)((FrameworkElement)sender).Tag;
            var d = new Microsoft.Win32.OpenFileDialog { Title = "Choose a file or application" };
            if (d.ShowDialog() == true) a.Target = d.FileName;
        }

        private void OnCapture(object sender, RoutedEventArgs e)
        {
            if (_capturing != null) EndCapture();
            _hk.UnregisterAll();
            _capturing = (ActionItem)((FrameworkElement)sender).Tag;
            _capturing.IsCapturing = true;
            Focus();
        }

        private void EndCapture()
        {
            if (_capturing != null) _capturing.IsCapturing = false;
            _capturing = null;
            _hk.RegisterAll(_s.Actions);
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (_capturing == null) { base.OnPreviewKeyDown(e); return; }
            e.Handled = true;

            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.ImeProcessed) key = e.ImeProcessedKey;
            if (key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftAlt || key == Key.RightAlt ||
                key == Key.LeftShift || key == Key.RightShift || key == Key.LWin || key == Key.RWin ||
                key == Key.None) return;
            if (key == Key.Escape) { EndCapture(); return; }

            int mods = 0;
            var m = Keyboard.Modifiers;
            if ((m & ModifierKeys.Alt) != 0) mods |= 1;
            if ((m & ModifierKeys.Control) != 0) mods |= 2;
            if ((m & ModifierKeys.Shift) != 0) mods |= 4;
            if ((m & ModifierKeys.Windows) != 0) mods |= 8;

            _capturing.Vk = KeyInterop.VirtualKeyFromKey(key);
            _capturing.Mods = mods;
            EndCapture();
        }

        private void OnGetKey(object sender, RoutedEventArgs e)
        {
            string url = ((FrameworkElement)sender).Tag as string;
            if (string.IsNullOrWhiteSpace(url)) return;
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Write("open API key page failed: " + ex.Message); }
        }

        private void OnDone(object sender, RoutedEventArgs e) { Close(); }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (_capturing != null) EndCapture();
            _s.Provider = ProviderBox.SelectedValue as string ?? "gemini";
            SaveKeyFor(_s.Provider, ApiBox.Text);
            _s.GeminiModel = string.IsNullOrWhiteSpace(ModelBox.Text) ? "gemini-transcribe-1" : ModelBox.Text.Trim();
            _s.Language = LanguageBox.SelectedValue as string ?? "ar-en";
            _s.StartWithWindows = StartupChk.IsChecked == true;
            Startup.Set(_s.StartWithWindows);

            int silence;
            if (!int.TryParse(SilenceBox.SelectedValue as string, out silence)) silence = 1200;
            _s.SilenceMs = silence;

            int mic;
            if (!int.TryParse(MicBox.SelectedValue as string, out mic)) mic = -1;
            _s.MicDevice = mic;

            _s.LogTranscripts = LogChk.IsChecked == true;

            _s.Save();
            base.OnClosing(e);
        }

        private void ApplyDarkTitleBar()
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                int enabled = 1;
                DwmSetWindowAttribute(hwnd, 20, ref enabled, sizeof(int));
                DwmSetWindowAttribute(hwnd, 19, ref enabled, sizeof(int));
            }
            catch { }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int valueSize);
    }
}