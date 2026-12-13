using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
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
        private static readonly SolidColorBrush Green = Make(0x2E, 0xCC, 0x71);
        private static readonly SolidColorBrush Red = Make(0xFF, 0x4D, 0x4F);
        private float _peak;
        private DateTime _start;
        private int _gen, _tick;

        private static SolidColorBrush Make(byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }

        public IndicatorWindow()
        {
            InitializeComponent();
            double gap = (112.0 - BARS * 3) / (BARS - 1);
            for (int i = 0; i < BARS; i++)
            {
                var r = new Rectangle { Width = 3, Height = 3, RadiusX = 1.5, RadiusY = 1.5, Fill = Green };
                Canvas.SetLeft(r, i * (3 + gap));
                Canvas.SetTop(r, 12.5);
                Wave.Children.Add(r);
                _bars[i] = r;
            }
            _t = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
            _t.Tick += OnTick;
            Dot.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.25, TimeSpan.FromMilliseconds(650))
            { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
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
            Panel(RecPanel);
            Spin.BeginAnimation(RotateTransform.AngleProperty, null);
            Appear(240);
            _t.Start();
        }

        public void ShowProcessing()
        {
            _gen++;
            Panel(BusyPanel);
            Appear(150);
            Spin.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(900)) { RepeatBehavior = RepeatBehavior.Forever });
        }

        public void ShowDone(string text)
        {
            Result("OK", Green, text, 1400);
        }

        public void ShowError(string msg)
        {
            Result("!", Red, msg, 2400);
            var k = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(400) };
            double[] xs = { 0, -8, 8, -5, 5, 0 };
            int[] ts = { 0, 70, 150, 230, 310, 390 };
            for (int i = 0; i < xs.Length; i++)
                k.KeyFrames.Add(new LinearDoubleKeyFrame(xs[i], KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ts[i]))));
            Shift.BeginAnimation(TranslateTransform.XProperty, k);
        }

        public void HideNow()
        {
            HideAnimated(++_gen);
        }

        private void Result(string icon, Brush color, string text, int hideAfter)
        {
            _gen++;
            _t.Stop();
            Spin.BeginAnimation(RotateTransform.AngleProperty, null);
            if (text == null) text = "";
            text = text.Replace("\r", " ").Replace("\n", " ");
            if (text.Length > 30) text = text.Substring(0, 30) + "...";
            ResultIcon.Text = icon;
            ResultIcon.Foreground = color;
            ResultText.Text = text;
            Panel(ResultPanel);
            Appear(Math.Max(120, Math.Min(280, 90 + text.Length * 7)));
            HideLater(hideAfter);
        }

        // ---------- helpers ----------
        private void Panel(UIElement p)
        {
            RecPanel.Visibility = p == RecPanel ? Visibility.Visible : Visibility.Collapsed;
            BusyPanel.Visibility = p == BusyPanel ? Visibility.Visible : Visibility.Collapsed;
            ResultPanel.Visibility = p == ResultPanel ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Appear(double width)
        {
            if (!IsVisible)
            {
                var wa = SystemParameters.WorkArea;
                Left = wa.Left + (wa.Width - Width) / 2;
                Top = wa.Bottom - Height;
                Opacity = 0;
                Pill.Width = 44;
                Show();
                Shift.BeginAnimation(TranslateTransform.YProperty, Anim(30, 0, 450));
            }
            BeginAnimation(OpacityProperty, Anim(Opacity, 1, 220));
            Pill.BeginAnimation(WidthProperty,
                new DoubleAnimation(width, TimeSpan.FromMilliseconds(420))
                { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 } });
        }

        private static DoubleAnimation Anim(double from, double to, int ms)
        {
            return new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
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
            BeginAnimation(OpacityProperty, Anim(Opacity, 0, 200));
            Shift.BeginAnimation(TranslateTransform.YProperty, Anim(0, 18, 200));
            await Task.Delay(240);
            if (g == _gen)
            {
                Spin.BeginAnimation(RotateTransform.AngleProperty, null);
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
                _disp[i] += (_hist[i] - _disp[i]) * 0.4;
                double h = 3 + Math.Min(1.0, _disp[i]) * 24;
                _bars[i].Height = h;
                Canvas.SetTop(_bars[i], (28 - h) / 2);
            }
            var el = DateTime.Now - _start;
            Timer.Text = (int)el.TotalMinutes + ":" + el.Seconds.ToString("00");
        }

        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    }
}
