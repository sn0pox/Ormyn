using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Ormyn
{
    public sealed class BatteryIndicator : Grid
    {
        readonly Border[] segments = new Border[4];
        readonly Border outline;
        readonly Border terminal;

        public BatteryIndicator(double width, double height)
        {
            Width = width;
            Height = height;
            VerticalAlignment = VerticalAlignment.Center;
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });

            var interior = new Grid { Margin = new Thickness(2, 2, 2, 2) };
            for (int i = 0; i < 4; i++)
            {
                interior.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                segments[i] = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(48, 255, 255, 255)),
                    CornerRadius = new CornerRadius(0.5),
                    Margin = new Thickness(i == 3 ? 0 : 0, 0, i == 3 ? 0 : 1, 0)
                };
                Grid.SetColumn(segments[i], i);
                interior.Children.Add(segments[i]);
            }

            outline = new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromArgb(205, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(2),
                Child = interior,
                Margin = new Thickness(0, 0, 0, 0)
            };
            Children.Add(outline);

            terminal = new Border
            {
                Width = 3,
                Height = System.Math.Max(5, height * 0.42),
                Background = outline.BorderBrush,
                CornerRadius = new CornerRadius(0, 1, 1, 0),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(-1, 0, 0, 0)
            };
            Grid.SetColumn(terminal, 1);
            Children.Add(terminal);
        }

        public void SetPercent(int percent)
        {
            percent = System.Math.Clamp(percent, 0, 100);
            int lit = System.Math.Max(1, (percent + 24) / 25);
            var active = percent <= 25
                ? new SolidColorBrush(Color.FromRgb(255, 91, 91))
                : Brushes.White;
            outline.BorderBrush = percent <= 25
                ? new SolidColorBrush(Color.FromArgb(220, 255, 150, 150))
                : new SolidColorBrush(Color.FromArgb(205, 255, 255, 255));
            terminal.Background = outline.BorderBrush;
            for (int i = 0; i < segments.Length; i++)
            {
                segments[i].Background = i < lit ? active : new SolidColorBrush(Color.FromArgb(48, 255, 255, 255));
            }
        }
    }
}
