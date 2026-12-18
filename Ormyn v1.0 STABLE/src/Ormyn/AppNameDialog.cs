using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ormyn
{
    public sealed class AppNameDialog : Window
    {
        readonly TextBox nameBox;
        bool finishing;

        public string DisplayName => nameBox.Text.Trim();
        public event Action<bool, string> Completed;

        public AppNameDialog(string suggestedName)
        {
            Title = "Add app to Dock";
            Width = 560;
            Height = 250;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.ToolWindow;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = true;
            ShowActivated = true;
            Topmost = true;
            Background = new SolidColorBrush(Color.FromRgb(25, 25, 27));
            Foreground = Brushes.White;
            FontFamily = new FontFamily("Segoe UI");

            var root = new Grid { Margin = new Thickness(24, 20, 24, 18) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var heading = new TextBlock
            {
                Text = "Choose a display name",
                FontSize = 21,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 12)
            };
            root.Children.Add(heading);

            var hint = new TextBlock
            {
                Text = "This name appears under the app in your Dock. You can edit it before adding.",
                Foreground = new SolidColorBrush(Color.FromRgb(185, 185, 190)),
                FontSize = 14,
                Margin = new Thickness(0, 0, 0, 14)
            };
            Grid.SetRow(hint, 1);
            root.Children.Add(hint);

            nameBox = new TextBox
            {
                Text = suggestedName ?? "",
                Height = 44,
                FontSize = 17,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(12, 5, 12, 5),
                Background = new SolidColorBrush(Color.FromRgb(34, 34, 38)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(72, 72, 78)),
                BorderThickness = new Thickness(1),
                CaretBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xC8, 0x3D)),
                SelectionBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xC8, 0x3D)),
                Margin = new Thickness(0, 0, 0, 16)
            };
            Grid.SetRow(nameBox, 2);
            root.Children.Add(nameBox);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            var cancel = new Button
            {
                Content = "Cancel", MinWidth = 96, Height = 38, Cursor = Cursors.Hand,
                Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 10, 0),
                Foreground = Brushes.White, Background = new SolidColorBrush(Color.FromRgb(43, 43, 47)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(70, 70, 76)), BorderThickness = new Thickness(1),
                Template = PillButtonTemplate(Color.FromRgb(58, 58, 64), Color.FromRgb(72, 72, 79), 10)
            };
            var add = new Button
            {
                Content = "Add", MinWidth = 96, Height = 38, Cursor = Cursors.Hand,
                Padding = new Thickness(14, 6, 14, 6),
                Foreground = new SolidColorBrush(Color.FromRgb(16, 14, 8)),
                Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xC8, 0x3D)),
                BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(0),
                FontWeight = FontWeights.SemiBold,
                Template = PillButtonTemplate(Color.FromRgb(0xFF, 0xD4, 0x5C), Color.FromRgb(0xE8, 0xB4, 0x33), 10)
            };
            cancel.Click += (_, _) => Finish(false);
            add.Click += (_, _) => Finish(true);
            buttons.Children.Add(cancel);
            buttons.Children.Add(add);
            Grid.SetRow(buttons, 3);
            root.Children.Add(buttons);

            Content = root;
            Loaded += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
            {
                nameBox.Focus();
                nameBox.SelectAll();
            }), DispatcherPriority.Input);
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    Finish(false);
                }
            };
        }

        // Flat rounded button that matches the island look; hover and press tint the surface.
        static ControlTemplate PillButtonTemplate(Color hover, Color pressed, double radius)
        {
            var border = new FrameworkElementFactory(typeof(Border), "Surface");
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Button.BorderBrushProperty));
            border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Button.BorderThicknessProperty));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
            border.SetValue(UIElement.RenderTransformOriginProperty, new Point(0.5, 0.5));
            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(content);
            var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
            var over = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            over.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(hover), "Surface"));
            template.Triggers.Add(over);
            var down = new Trigger { Property = Button.IsPressedProperty, Value = true };
            down.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(pressed), "Surface"));
            down.Setters.Add(new Setter(UIElement.RenderTransformProperty, new ScaleTransform(0.96, 0.96), "Surface"));
            template.Triggers.Add(down);
            return template;
        }

        void Finish(bool accepted)
        {
            if (finishing) return;
            if (accepted && string.IsNullOrWhiteSpace(nameBox.Text))
            {
                nameBox.Focus();
                return;
            }
            finishing = true;
            string value = DisplayName;
            Close();
            Completed?.Invoke(accepted, value);
        }
    }
}
