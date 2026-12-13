using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace AEDictation
{
    public partial class App : Application
    {
        private AppSettings _s;
        private AudioService _audio;
        private HotkeyService _hk;
        private IndicatorWindow _ind;
        private Forms.NotifyIcon _tray;
        private Drawing.Icon _icon;
        private Mutex _mutex;
        private SettingsWindow _settingsWin;
        private bool _busy;
        private bool _stopping;
        private Stopwatch _recSw;

        protected override void OnStartup(StartupEventArgs e)
        {
            bool created;
            _mutex = new Mutex(true, "AEDictation_SingleInstance", out created);
            if (!created) { Shutdown(); return; }

            base.OnStartup(e);
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            DispatcherUnhandledException += (s, ex) => { Log.Write("unhandled: " + ex.Exception); ex.Handled = true; };

            _s = AppSettings.Load();
            _audio = new AudioService();
            _ind = new IndicatorWindow();
            _audio.Level += v => _ind.SetLevel(v);
            _audio.SilenceTimeout += OnSilenceTimeout;

            _hk = new HotkeyService();
            _hk.Triggered += OnTriggered;
            _hk.RegisterAll(_s.Actions);

            BuildTray();
            Log.Write("started");

            // launching with --settings opens the settings window straight away
            foreach (string arg in e.Args)
            {
                if (arg.Equals("--settings", StringComparison.OrdinalIgnoreCase) ||
                    arg.Equals("/settings", StringComparison.OrdinalIgnoreCase))
                {
                    OpenSettings();
                    break;
                }
            }
        }

        // ---------- actions ----------
        private void OnTriggered(ActionItem a)
        {
            try
            {
                switch (a.Type)
                {
                    case ActionType.Record: ToggleRecord(); break;
                    case ActionType.Calculator:
                        Process.Start(new ProcessStartInfo("calc.exe") { UseShellExecute = true });
                        break;
                    case ActionType.Open:
                        if (!string.IsNullOrWhiteSpace(a.Target))
                            Process.Start(new ProcessStartInfo(a.Target) { UseShellExecute = true });
                        break;
                    case ActionType.Media: Keys.Media(a.Target); break;
                }
            }
            catch (Exception ex)
            {
                Log.Write("action failed: " + ex.Message);
                _ind.ShowError("Failed: " + ex.Message);
            }
        }

        private void ToggleRecord()
        {
            if (_busy) return;
            if (_audio.IsRecording) StopAndTranscribe();
            else StartRecording();
        }

        // fired from the audio callback thread -> marshal to the UI thread
        private void OnSilenceTimeout()
        {
            if (Dispatcher.CheckAccess()) OnSilenceAutoStop();
            else Dispatcher.BeginInvoke(new Action(OnSilenceAutoStop));
        }

        private void OnSilenceAutoStop()
        {
            if (_busy || _stopping) return;
            if (_audio.IsRecording)
            {
                Log.Write("auto-stop: silence after speech");
                StopAndTranscribe();
            }
        }

        private void StartRecording()
        {
            if (string.IsNullOrWhiteSpace(_s.ActiveApiKey))
            {
                _ind.ShowError("Set your provider API key in Settings");
                OpenSettings();
                return;
            }
            try
            {
                _audio.DeviceId = _s.MicDevice;
                _audio.SilenceMs = _s.SilenceMs;
                _audio.Start();
                _recSw = Stopwatch.StartNew();
                _ind.ShowRecording();
            }
            catch (Exception ex)
            {
                Log.Write("mic failed: " + ex.Message);
                _ind.ShowError("Could not open microphone");
            }
        }

        private async void StopAndTranscribe()
        {
            if (_busy || _stopping) return;
            _stopping = true;
            try
            {
                byte[] pcm = _audio.Stop();
                long recordedMs = _recSw != null ? _recSw.ElapsedMilliseconds : -1;
                if (_recSw != null) _recSw.Stop();
                if (pcm.Length < AudioService.SampleRate)   // under 0.5 second
                {
                    _ind.HideNow();
                    return;
                }

                _busy = true;
                _ind.ShowProcessing();
                var swAll = Stopwatch.StartNew();
                string text = await Task.Run(() => SpeechToTextService.TranscribeAsync(_s, pcm));
                long transcribeMs = swAll.ElapsedMilliseconds;
                if (string.IsNullOrWhiteSpace(text))
                {
                    _ind.ShowError("No text detected. Try again.");
                }
                else
                {
                    var swPaste = Stopwatch.StartNew();
                    await Paster.PasteAsync(text);
                    swPaste.Stop();
                    _ind.ShowDone(text);
                    if (_s.LogTranscripts) Log.Write("text: " + text);
                    else Log.Write("text: " + text.Length + " chars (transcript not logged)");
                    Log.Write("timing total: recorded=" + recordedMs + "ms"
                        + " audioSec=" + (pcm.Length / 2 / AudioService.SampleRate)
                        + " audioKB=" + (pcm.Length / 1024)
                        + " engine=" + _s.ProviderName + " lang=" + _s.Language
                        + " transcribe=" + transcribeMs + "ms"
                        + " paste=" + swPaste.ElapsedMilliseconds + "ms");
                }
            }
            catch (Exception ex)
            {
                Log.Write("transcribe failed: " + ex.Message);
                _ind.ShowError(ex.Message);
            }
            finally
            {
                _busy = false;
                _stopping = false;
            }
        }

        // ---------- tray ----------
        private void BuildTray()
        {
            _icon = LoadAppIcon(32) ?? MakeIcon(32);
            var menu = new Forms.ContextMenuStrip { Renderer = new DarkMenuRenderer() };
            var settings = new Forms.ToolStripMenuItem("Settings...");
            settings.Click += (s, e) => OpenSettings();
            var exit = new Forms.ToolStripMenuItem("Exit");
            exit.Click += (s, e) => ExitApp();
            menu.Items.Add(settings);
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(exit);

            _tray = new Forms.NotifyIcon
            {
                Icon = _icon,
                Text = "AEDictation",
                ContextMenuStrip = menu,
                Visible = true
            };
            _tray.DoubleClick += (s, e) => OpenSettings();
        }

        private void OpenSettings()
        {
            if (_settingsWin != null) { _settingsWin.Activate(); return; }
            _settingsWin = new SettingsWindow(_s, _hk);
            _settingsWin.Closed += (s, e) =>
            {
                _settingsWin = null;
                _hk.RegisterAll(_s.Actions);
            };
            _settingsWin.Show();
            _settingsWin.Activate();
        }

        private void ExitApp()
        {
            _tray.Visible = false;
            _tray.Dispose();
            _hk.Dispose();
            _audio.Dispose();
            _icon.Dispose();
            _mutex.ReleaseMutex();
            Shutdown();
        }

        // the real app icon from Assets\app.ico, so the tray matches the
        // taskbar / Explorer / installer icon
        private static Drawing.Icon LoadAppIcon(int size)
        {
            try
            {
                var res = System.Windows.Application.GetResourceStream(
                    new Uri("pack://application:,,,/Assets/app.ico"));
                if (res == null) return null;
                using (res.Stream)
                    return new Drawing.Icon(res.Stream, new Drawing.Size(size, size));
            }
            catch (Exception ex)
            {
                Log.Write("app icon load failed: " + ex.Message);
                return null;
            }
        }

        // fallback drawn icon (only used if the embedded icon cannot load)
        private static Drawing.Icon MakeIcon(int size)
        {
            using (var bmp = new Drawing.Bitmap(size, size))
            using (var g = Drawing.Graphics.FromImage(bmp))
            {
                g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(Drawing.Color.Transparent);
                using (var bg = new Drawing.SolidBrush(Drawing.Color.FromArgb(0x1F, 0x24, 0x30)))
                    g.FillEllipse(bg, 1, 1, size - 2, size - 2);

                int bars = 5, bw = Math.Max(2, size / 12);
                int total = bars * bw + (bars - 1) * 2;
                int x0 = (size - total) / 2;
                float[] hs = { 0.35f, 0.7f, 1.0f, 0.6f, 0.3f };
                using (var br = new Drawing.SolidBrush(Drawing.Color.FromArgb(0x2E, 0xCC, 0x71)))
                {
                    for (int i = 0; i < bars; i++)
                    {
                        int h = (int)(hs[i] * (size * 0.55f));
                        g.FillRectangle(br, x0 + i * (bw + 2), (size - h) / 2, bw, h);
                    }
                }
                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (var tmp = Drawing.Icon.FromHandle(hIcon)) return (Drawing.Icon)tmp.Clone();
                }
                finally { DestroyIcon(hIcon); }
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr h);

        // dark tray menu to match the settings window
        private sealed class DarkMenuRenderer : Forms.ToolStripRenderer
        {
            protected override void OnRenderToolStripBackground(Forms.ToolStripRenderEventArgs e)
            {
                using (var b = new Drawing.SolidBrush(Drawing.Color.FromArgb(0x1F, 0x24, 0x30)))
                    e.Graphics.FillRectangle(b, e.AffectedBounds);
            }

            protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Enabled
                    ? Drawing.Color.FromArgb(0xE8, 0xEA, 0xED)
                    : Drawing.Color.FromArgb(0x5F, 0x66, 0x70);
                base.OnRenderItemText(e);
            }

            protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
            {
                using (var b = new Drawing.SolidBrush(Drawing.Color.FromArgb(0x3A, 0x41, 0x52)))
                    e.Graphics.FillRectangle(b, 0, e.Item.Height / 2, e.Item.Width, 1);
            }

            protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
            {
                if (e.Item.Selected)
                {
                    using (var b = new Drawing.SolidBrush(Drawing.Color.FromArgb(0x2A, 0x30, 0x3C)))
                        e.Graphics.FillRectangle(b, new Drawing.Rectangle(Drawing.Point.Empty, e.Item.Size));
                }
            }
        }
    }
}
