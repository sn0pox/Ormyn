using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Ormyn
{
    /// <summary>
    /// Full-width, click-through strip along the very top of the screen: the "backlight"
    /// that stays on while a song plays and the island is docked. Static gradient, no per-frame work.
    /// </summary>
    public sealed class GlowWindow : Window
    {
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);

        readonly SolidColorBrush brush = new SolidColorBrush(Colors.Transparent);
        readonly Rectangle rect = new Rectangle();
        bool wanted;

        public GlowWindow()
        {
            WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
            ShowInTaskbar = false; Topmost = true; ShowActivated = false; ResizeMode = ResizeMode.NoResize;
            IsHitTestVisible = false;
            Left = 0; Top = 0; Width = SystemParameters.PrimaryScreenWidth; Height = 90;

            rect.Fill = brush; rect.Opacity = 0;
            // bright at the screen edge, fading out downwards
            rect.OpacityMask = new LinearGradientBrush(new GradientStopCollection
            {
                new GradientStop(Color.FromArgb(0xD0, 0, 0, 0), 0.00),
                new GradientStop(Color.FromArgb(0x80, 0, 0, 0), 0.22),
                new GradientStop(Color.FromArgb(0x30, 0, 0, 0), 0.55),
                new GradientStop(Color.FromArgb(0x00, 0, 0, 0), 1.00)
            }, 90);
            Content = rect;

            SourceInitialized += (_, _) =>
            {
                var h = new WindowInteropHelper(this).Handle;
                // click-through (0x20), never focused (0x08000000), hidden from Alt+Tab (0x80)
                SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x20 | 0x08000000 | 0x80);
            };
        }

        public void Set(bool on, Color c)
        {
            if (on)
            {
                if (!IsVisible)
                {
                    brush.BeginAnimation(SolidColorBrush.ColorProperty, null);
                    brush.Color = c;
                    Show();
                }
                else brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(c, TimeSpan.FromMilliseconds(700)));

                if (!wanted)
                    rect.BeginAnimation(OpacityProperty, new DoubleAnimation(0.4, TimeSpan.FromMilliseconds(900))
                    { EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut } });
            }
            else if (wanted)
            {
                var a = new DoubleAnimation(0, TimeSpan.FromMilliseconds(600));
                a.Completed += (_, _) => { if (!wanted) Hide(); };
                rect.BeginAnimation(OpacityProperty, a);
            }
            wanted = on;
        }
    }
}
