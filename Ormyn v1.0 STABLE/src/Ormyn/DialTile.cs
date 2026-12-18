using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Ormyn
{
    /// <summary>
    /// Round button with a 3-step cycle: press 1 = mute, press 2 = unmute,
    /// press 3 = a circular volume dial grows out of the button. Press again = mute (cycle repeats).
    /// </summary>
    public sealed class DialTile : Grid
    {
        const double Box = 76, R = 33, C = 38, Start = 135, Sweep = 270;

        public event Action<bool> MuteToggled;   // true = muted
        public event Action<double> VolumeSet;   // 0..1

        int stage;                // 0 = live (initial), 1 = muted, 2 = live, 3 = dial open
        double value;             // 0..1
        bool dragging, ringShown;

        readonly Grid ring = new Grid();
        readonly Path track = new Path();
        readonly Path fill = new Path();
        readonly Ellipse thumb = new Ellipse();
        readonly ScaleTransform scale = new ScaleTransform(0.58, 0.58);
        readonly Border button = new Border();
        readonly Line slash = new Line();
        readonly SolidColorBrush btnBrush = new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3C));

        public DialTile(string labelText, string glyph, ImageSource icon)
        {
            Width = Box; Height = 100;
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(Box) });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // ---- dial ring (hidden until the 3rd press) ----
            ring.Width = Box; ring.Height = Box; ring.Background = Brushes.Transparent;
            ring.RenderTransformOrigin = new Point(0.5, 0.5); ring.RenderTransform = scale;
            ring.Opacity = 0; ring.IsHitTestVisible = false; ring.Visibility = System.Windows.Visibility.Collapsed;

            track.Stroke = new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255));
            track.StrokeThickness = 5; track.StrokeStartLineCap = PenLineCap.Round; track.StrokeEndLineCap = PenLineCap.Round;
            track.Data = Arc(Sweep);
            fill.Stroke = Brushes.White;
            fill.StrokeThickness = 5; fill.StrokeStartLineCap = PenLineCap.Round; fill.StrokeEndLineCap = PenLineCap.Round;
            thumb.Width = 11; thumb.Height = 11; thumb.Fill = Brushes.White; thumb.IsHitTestVisible = false;
            thumb.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            thumb.VerticalAlignment = System.Windows.VerticalAlignment.Top;
            ring.Children.Add(track); ring.Children.Add(fill); ring.Children.Add(thumb);

            // ---- button ----
            button.Width = 44; button.Height = 44; button.CornerRadius = new CornerRadius(22);
            button.Background = btnBrush; button.Cursor = Cursors.Hand;
            var inner = new Grid();
            if (icon != null)
            {
                var img = new Image { Source = icon, Width = 26, Height = 26, Stretch = Stretch.Uniform };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                inner.Children.Add(img);
            }
            else
            {
                inner.Children.Add(new TextBlock
                {
                    Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 18, Foreground = Brushes.White,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = System.Windows.VerticalAlignment.Center
                });
            }
            slash.X1 = 11; slash.Y1 = 11; slash.X2 = 33; slash.Y2 = 33;
            slash.Stroke = Brushes.White; slash.StrokeThickness = 2.4;
            slash.StrokeStartLineCap = PenLineCap.Round; slash.StrokeEndLineCap = PenLineCap.Round;
            slash.IsHitTestVisible = false; slash.Visibility = System.Windows.Visibility.Collapsed;
            inner.Children.Add(slash);
            button.Child = inner;

            var label = new TextBlock
            {
                Text = labelText, FontSize = 10, Foreground = new SolidColorBrush(Color.FromArgb(0x99, 255, 255, 255)),
                TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 70, Margin = new Thickness(0, 2, 0, 0),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center
            };
            SetRow(label, 1);

            Children.Add(ring); Children.Add(button); Children.Add(label);

            // ---- interaction ----
            button.MouseLeftButtonUp += (_, e) => { Press(); e.Handled = true; };
            ring.MouseLeftButtonDown += (_, e) => { dragging = true; ring.CaptureMouse(); FromPoint(e.GetPosition(ring)); e.Handled = true; };
            ring.MouseMove += (_, e) => { if (dragging) FromPoint(e.GetPosition(ring)); };
            ring.MouseLeftButtonUp += (_, e) => { dragging = false; ring.ReleaseMouseCapture(); e.Handled = true; };
            MouseWheel += (_, e) =>
            {
                if (stage != 3) return;
                Commit(value + (e.Delta > 0 ? 0.05 : -0.05));
                e.Handled = true; // don't flip the island's tab
            };

            Apply();
            UpdateArc();
        }

        void Press()
        {
            bool wasMuted = stage == 1;
            stage = stage == 0 ? 1 : stage == 1 ? 2 : stage == 2 ? 3 : 1;
            Apply();
            bool nowMuted = stage == 1;
            if (nowMuted != wasMuted) MuteToggled?.Invoke(nowMuted);
        }

        /// <summary>Follow the real system state (hardware mute keys, volume changed elsewhere).</summary>
        public void Sync(bool muted, double vol)
        {
            if (dragging) return;
            if (Math.Abs(vol - value) > 0.004) { value = Math.Clamp(vol, 0, 1); UpdateArc(); }
            if (muted && stage != 1) { stage = 1; Apply(); }
            else if (!muted && stage == 1) { stage = 2; Apply(); }
        }

        void Apply()
        {
            bool muted = stage == 1;
            var target = muted ? Color.FromRgb(0xFF, 0x45, 0x3A) : Color.FromRgb(0x3A, 0x3A, 0x3C);
            btnBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(target, TimeSpan.FromMilliseconds(180)));
            slash.Visibility = muted ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            ShowRing(stage == 3);
        }

        void ShowRing(bool show)
        {
            if (show == ringShown) return;
            ringShown = show;
            ring.IsHitTestVisible = show;
            if (show)
            {
                ring.Visibility = System.Windows.Visibility.Visible;
                var s = new DoubleAnimation(1, TimeSpan.FromMilliseconds(380))
                { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 } };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, s);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, s);
                ring.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(200)));
            }
            else
            {
                var s = new DoubleAnimation(0.58, TimeSpan.FromMilliseconds(180))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, s);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, s);
                var o = new DoubleAnimation(0, TimeSpan.FromMilliseconds(160));
                o.Completed += (_, _) => { if (!ringShown) ring.Visibility = System.Windows.Visibility.Collapsed; };
                ring.BeginAnimation(OpacityProperty, o);
            }
        }

        // ---- dial geometry: 270 degree arc, gap at the bottom ----
        static Point Pt(double deg)
        {
            double r = deg * Math.PI / 180;
            return new Point(C + R * Math.Cos(r), C + R * Math.Sin(r));
        }

        static Geometry Arc(double sweep)
        {
            var f = new PathFigure { StartPoint = Pt(Start), IsClosed = false };
            f.Segments.Add(new ArcSegment(Pt(Start + sweep), new Size(R, R), 0, sweep > 180, SweepDirection.Clockwise, true));
            var g = new PathGeometry();
            g.Figures.Add(f);
            return g;
        }

        void UpdateArc()
        {
            double sw = Sweep * value;
            fill.Data = sw < 0.8 ? Geometry.Empty : Arc(sw);
            var p = Pt(Start + sw);
            thumb.Margin = new Thickness(p.X - 5.5, p.Y - 5.5, 0, 0);
        }

        void FromPoint(Point p)
        {
            double a = Math.Atan2(p.Y - C, p.X - C) * 180 / Math.PI;
            double rel = ((a + 360) % 360 - Start + 360) % 360;
            double v = rel <= Sweep ? rel / Sweep : (rel > Sweep + (360 - Sweep) / 2 ? 0 : 1);
            Commit(v);
        }

        void Commit(double v)
        {
            value = Math.Clamp(v, 0, 1);
            UpdateArc();
            VolumeSet?.Invoke(value);
        }
    }
}
