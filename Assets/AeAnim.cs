using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace AEDictation.Anim
{
    public enum Ease { Linear, OutCubic, InOutCubic, OutBack, OutExpo, OutQuint }

    public static class Ae
    {
        public static double Eval(Ease e, double t) => e switch
        {
            Ease.Linear     => t,
            Ease.OutCubic   => 1 - Math.Pow(1 - t, 3),
            Ease.InOutCubic => t < 0.5 ? 4*t*t*t : 1 - Math.Pow(-2*t + 2, 3) / 2,
            Ease.OutBack    => 1 + 2.70158 * Math.Pow(t - 1, 3) + 1.70158 * Math.Pow(t - 1, 2),
            Ease.OutExpo    => t >= 1 ? 1 : 1 - Math.Pow(2, -10 * t),
            Ease.OutQuint   => 1 - Math.Pow(1 - t, 5),
            _ => t
        };

        public static IEasingFunction ToWpf(Ease e) => e switch
        {
            Ease.OutCubic   => new CubicEase  { EasingMode = EasingMode.EaseOut },
            Ease.InOutCubic => new CubicEase  { EasingMode = EasingMode.EaseInOut },
            Ease.OutBack    => new BackEase   { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 },
            Ease.OutExpo    => new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 6 },
            Ease.OutQuint   => new QuinticEase { EasingMode = EasingMode.EaseOut },
            _               => null
        };

        public static void To(IAnimatable el, DependencyProperty prop, double to,
                              double ms = 250, Ease ease = Ease.OutCubic, double delayMs = 0)
        {
            if (el == null) return;
            var anim = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms))
            {
                EasingFunction = ToWpf(ease),
                BeginTime = TimeSpan.FromMilliseconds(delayMs),
                FillBehavior = FillBehavior.HoldEnd
            };
            el.BeginAnimation(prop, anim);
        }

        public static void Stagger(IEnumerable<IAnimatable> els, DependencyProperty prop,
                                   double to, double stepMs = 40, double ms = 250, Ease ease = Ease.OutCubic)
        {
            int i = 0;
            foreach (var el in els) To(el, prop, to, ms, ease, delayMs: i++ * stepMs);
        }
    }
}
