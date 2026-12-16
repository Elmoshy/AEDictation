using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace AEDictation
{
    public partial class IndicatorWindow : Window
    {
        private const int BARS = 18;
        private readonly Rectangle[] _bars = new Rectangle[BARS];
        private readonly float[] _hist = new float[BARS];
        private readonly double[] _disp = new double[BARS];
        private readonly DispatcherTimer _t;
        private static readonly SolidColorBrush Green = Make(0x34, 0xD5, 0x7A);
        private static readonly SolidColorBrush GreenDim = Make(0x2E, 0xCC, 0x71);
        private static readonly SolidColorBrush Red = Make(0xFF, 0x5A, 0x5C);
        private static readonly Color GreenGlow = Color.FromRgb(0x2E, 0xCC, 0x71);
        private static readonly Color RedGlow = Color.FromRgb(0xFF, 0x5A, 0x5C);
        private static readonly Color NeutralGlow = Color.FromRgb(0x00, 0x00, 0x00);
        private float _peak;
        private DateTime _start;
        private int _gen, _tick;
        private UIElement _activePanel;

        private static SolidColorBrush Make(byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }

        public IndicatorWindow()
        {
            InitializeComponent();
            _activePanel = RecPanel;
            double waveWidth = 126.0;
            double barW = 3.5;
            double gap = (waveWidth - BARS * barW) / (BARS - 1);
            for (int i = 0; i < BARS; i++)
            {
                var r = new Rectangle
                {
                    Width = barW,
                    Height = 3,
                    RadiusX = 1.75,
                    RadiusY = 1.75,
                    Fill = new LinearGradientBrush(Color.FromRgb(0x7A, 0xF0, 0xAE), Color.FromRgb(0x2E, 0xCC, 0x71), 90)
                };
                Canvas.SetLeft(r, i * (barW + gap));
                Canvas.SetTop(r, 13.5);
                Wave.Children.Add(r);
                _bars[i] = r;
            }
            _t = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
            _t.Tick += OnTick;

            var dotPulse = new DoubleAnimation(1.0, 0.25, TimeSpan.FromMilliseconds(700))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            Dot.BeginAnimation(OpacityProperty, dotPulse);
            DotGlow.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 0.08, TimeSpan.FromMilliseconds(700))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            });
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var h = new WindowInteropHelper(this).Handle;
            int ex = GetWindowLong(h, -20);
            // NOACTIVATE | TOOLWINDOW | TRANSPARENT (click-through) so focus never leaves the user's app
            SetWindowLong(h, -20, ex | 0x08000000 | 0x80 | 0x20);
        }

        public void SetLevel(float v) { if (v > _peak) _peak = v; }

        // ---------- states ----------
        public void ShowRecording()
        {
            _gen++;
            _tick = 0;
            Array.Clear(_hist, 0, BARS);
            Array.Clear(_disp, 0, BARS);
            _start = DateTime.Now;
            Timer.Text = "0:00";
            SetPillGlow(GreenGlow, 0.22);
            Panel(RecPanel);
            Spin.BeginAnimation(RotateTransform.AngleProperty, null);
            Appear(280);
            _t.Start();
        }

        public void ShowProcessing()
        {
            _gen++;
            _t.Stop();
            SetPillGlow(GreenGlow, 0.16);
            Panel(BusyPanel);
            Appear(210);
            Spin.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(900))
                {
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = null
                });
        }

        public void ShowDone(string text)
        {
            SetPillGlow(GreenGlow, 0.18);
            Result("\uE73E", Green, "#2438C96A", text, 1400);
        }

        public void ShowError(string msg)
        {
            SetPillGlow(RedGlow, 0.20);
            Result("\uE783", Red, "#30FF5A5C", msg, 2400);

            var k = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(420) };
            k.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(0))));
            k.KeyFrames.Add(new EasingDoubleKeyFrame(-7, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(60))) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            k.KeyFrames.Add(new EasingDoubleKeyFrame(7, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(130))) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
            k.KeyFrames.Add(new EasingDoubleKeyFrame(-4, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(210))) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
            k.KeyFrames.Add(new EasingDoubleKeyFrame(4, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(290))) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
            k.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(420))) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            Shift.BeginAnimation(TranslateTransform.XProperty, k);
        }

        public void HideNow()
        {
            HideAnimated(++_gen);
        }

        private void Result(string icon, Brush color, string badgeColor, string text, int hideAfter)
        {
            _gen++;
            _t.Stop();
            Spin.BeginAnimation(RotateTransform.AngleProperty, null);
            if (text == null) text = "";
            text = text.Replace("\r", " ").Replace("\n", " ");
            if (text.Length > 34) text = text.Substring(0, 34) + "...";
            ResultIcon.Text = icon;
            ResultIcon.Foreground = color;
            ResultBadge.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(badgeColor));
            ResultText.Text = text;
            Panel(ResultPanel);
            double target = Math.Max(170, Math.Min(320, 110 + text.Length * 6.5));
            Appear(target);
            // subtle confirmation pop
            PillScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.985, 1.0, TimeSpan.FromMilliseconds(260))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            PillScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.985, 1.0, TimeSpan.FromMilliseconds(260))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            HideLater(hideAfter);
        }

        // ---------- helpers ----------
        private void Panel(UIElement p)
        {
            if (ReferenceEquals(_activePanel, p))
            {
                p.Visibility = Visibility.Visible;
                p.BeginAnimation(OpacityProperty, null);
                p.Opacity = 1;
                return;
            }

            var old = _activePanel;
            _activePanel = p;

            if (old != null)
            {
                var fadeOut = new DoubleAnimation(old.Opacity, 0, TimeSpan.FromMilliseconds(120))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                fadeOut.Completed += (_, __) =>
                {
                    if (!ReferenceEquals(_activePanel, old))
                        old.Visibility = Visibility.Collapsed;
                };
                old.BeginAnimation(OpacityProperty, fadeOut);
            }

            p.Visibility = Visibility.Visible;
            p.Opacity = 0;
            p.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
        }

        private void Appear(double width)
        {
            bool firstShow = !IsVisible;
            if (firstShow)
            {
                var wa = SystemParameters.WorkArea;
                Left = wa.Left + (wa.Width - Width) / 2;
                Top = wa.Bottom - Height;
                Opacity = 0;
                Pill.Width = 52;
                PillScale.ScaleX = 0.96;
                PillScale.ScaleY = 0.96;
                Show();
                Shift.BeginAnimation(TranslateTransform.YProperty, Anim(24, 0, 380));
            }

            BeginAnimation(OpacityProperty, Anim(Opacity, 1, 180));

            var widthAnim = new DoubleAnimation { To = width, Duration = TimeSpan.FromMilliseconds(420) };
            widthAnim.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut };
            Pill.BeginAnimation(WidthProperty, widthAnim);

            PillScale.BeginAnimation(ScaleTransform.ScaleXProperty, Anim(PillScale.ScaleX, 1.0, 260));
            PillScale.BeginAnimation(ScaleTransform.ScaleYProperty, Anim(PillScale.ScaleY, 1.0, 260));
        }

        private static DoubleAnimation Anim(double from, double to, int ms)
        {
            return new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
        }

        private void SetPillGlow(Color color, double opacity)
        {
            if (PillShadow == null) return;
            PillShadow.Color = color;
            PillShadow.BeginAnimation(DropShadowEffect.OpacityProperty, new DoubleAnimation
            {
                To = opacity,
                Duration = TimeSpan.FromMilliseconds(220),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
            PillShadow.BlurRadius = 28;
        }

        private async void HideLater(int ms)
        {
            int g = _gen;
            await Task.Delay(ms);
            if (g == _gen) HideAnimated(g);
        }

        private async void HideAnimated(int g)
        {
            _t.Stop();
            BeginAnimation(OpacityProperty, Anim(Opacity, 0, 180));
            Shift.BeginAnimation(TranslateTransform.YProperty, Anim(0, 14, 200));
            PillScale.BeginAnimation(ScaleTransform.ScaleXProperty, Anim(PillScale.ScaleX, 0.98, 180));
            PillScale.BeginAnimation(ScaleTransform.ScaleYProperty, Anim(PillScale.ScaleY, 0.98, 180));
            await Task.Delay(220);
            if (g == _gen)
            {
                Spin.BeginAnimation(RotateTransform.AngleProperty, null);
                SetPillGlow(NeutralGlow, 0.45);
                Hide();
            }
        }

        private void OnTick(object sender, EventArgs e)
        {
            if (RecPanel.Visibility != Visibility.Visible) return;

            float v = _peak;
            _peak *= 0.5f;
            if ((_tick++ & 1) == 0)
            {
                Array.Copy(_hist, 1, _hist, 0, BARS - 1);
                _hist[BARS - 1] = v;
            }
            for (int i = 0; i < BARS; i++)
            {
                _disp[i] += (_hist[i] - _disp[i]) * 0.38;
                double level = Math.Min(1.0, _disp[i]);
                double h = 3 + level * 24;
                _bars[i].Height = h;
                Canvas.SetTop(_bars[i], (30 - h) / 2);
                // subtle brightness by level
                byte g = (byte)(180 + (int)(60 * level));
                byte r = (byte)(70 + (int)(70 * (1 - level)));
                ((LinearGradientBrush)_bars[i].Fill).GradientStops[0].Color = Color.FromRgb(r, (byte)Math.Min(255, g + 20), (byte)(140 + (int)(40 * level)));
                ((LinearGradientBrush)_bars[i].Fill).GradientStops[1].Color = Color.FromRgb(0x2E, 0xCC, 0x71);
            }
            var el = DateTime.Now - _start;
            Timer.Text = (int)el.TotalMinutes + ":" + el.Seconds.ToString("00");
        }

        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    }
}
