using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using WF = System.Windows.Forms;

namespace Ormyn
{
    public enum ToastKind { None, Clipboard, Volume, Brightness, Notification, Call, Battery, Timer, Track, Dnd, Device }

    public partial class IslandWindow : Window
    {
        // ---- settings ----
        const double BarW = 64;

        enum Pg { Music, Timer, Audio, System, Dock }

        static readonly Geometry PlayGeometry = Geometry.Parse("M8,5 L19,12 L8,19 Z");
        static readonly Geometry PauseGeometry = Geometry.Parse("M6,4 H10 V20 H6 Z M14,4 H18 V20 H14 Z");
        static readonly Color DefaultAccent = MediaService.DefaultAccent;
        static readonly Brush DimBrush = Frozen(Color.FromArgb(0x99, 255, 255, 255));
        static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        // Island corner radius as an animatable property (CornerRadius itself can't be animated)
        public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(
            nameof(Radius), typeof(double), typeof(IslandWindow),
            new PropertyMetadata(17.0, (d, e) =>
            {
                var window = (IslandWindow)d;
                double r = (double)e.NewValue;
                window.Island.CornerRadius = window.settings.Shape == IslandShape.Pill
                    ? new CornerRadius(r) : new CornerRadius(0, 0, r, r);
            }));
        public double Radius { get => (double)GetValue(RadiusProperty); set => SetValue(RadiusProperty, value); }

        // ---- services ----
        readonly MediaService media = new MediaService();
        readonly SystemService sys = new SystemService();
        readonly DeviceConnectionWatcher devices = new DeviceConnectionWatcher();
        readonly NotificationService notif = new NotificationService();
        readonly IslandTimer timer = new IslandTimer();
        readonly IslandSettings settings = IslandSettingsStore.Load() ?? new IslandSettings();

        // ---- state ----
        readonly SolidColorBrush accent = new SolidColorBrush(DefaultAccent);
        readonly SolidColorBrush pill = new SolidColorBrush(Colors.Black);
        Color lastPill = Colors.Black;
        Color baseAccent = DefaultAccent;
        BatteryIndicator batteryIndicator, compactBatteryIndicator;
        // ---- docked behaviour ----
        readonly GlowWindow glow = new GlowWindow();
        bool peek;
        DateTime peekUntil;
        readonly DispatcherTimer peekTimer = new DispatcherTimer();
        readonly DispatcherTimer edgeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        readonly DispatcherTimer clockTimer = new DispatcherTimer();
        int edgeHits, screenW = 1920;
        bool wasPlaying;
        string toastLaunch;

        const int IntroMs = 1100;   // visible part; the dock animation adds ~0.5 s
        // Respect the Windows "Show animations" setting: no motion when it is off.
        static bool Motion => SystemParameters.ClientAreaAnimation;
        static TimeSpan D(int ms) => Motion ? TimeSpan.FromMilliseconds(ms) : TimeSpan.Zero;
        bool introActive;
        readonly DispatcherTimer introTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(IntroMs) };
        bool hovered, pendingHover, gameMode, manualReveal, manualDnd, toastActive, firstLoad = true, eqOn;
        bool lastOnline, lowWarned, batInit, hidePopups = true;
        DialTile micTile;
        readonly System.Collections.Generic.Dictionary<string, DialTile> appTiles = new System.Collections.Generic.Dictionary<string, DialTile>();
        ToastKind curToast = ToastKind.None;
        Pg page = Pg.Music;
        string lastKey, lastBloomKey, lastTitle = "";
        double lastArea;
        WF.NotifyIcon tray;
        WF.ToolStripMenuItem dockMenu;

        // Safe accessor for CompactBatteryHost (may be null if XAML missing)
        Visibility CompactBatteryHostVisibility
        {
            get { return CompactBatteryHost?.Visibility ?? Visibility.Collapsed; }
        }

        // ---- timers (all cheap; the island does no work while a game is running) ----
        readonly DispatcherTimer tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        readonly DispatcherTimer hoverTimer = new DispatcherTimer();
        readonly DispatcherTimer toastTimer = new DispatcherTimer();
        readonly DispatcherTimer gameTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        readonly DispatcherTimer notifTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        readonly DispatcherTimer clipTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };

        // ---- win32 ----
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
        [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
        [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] static extern bool AddClipboardFormatListener(IntPtr h);
        [DllImport("user32.dll")] static extern bool RemoveClipboardFormatListener(IntPtr h);
        int RevealDurationMs => settings.RevealDurationSeconds * 1000;

        public IslandWindow()
        {
            try
            {
                InitializeComponent();
                PositionTop();
                if (Island != null) { Island.Width = 40; Island.Height = 20; Island.Opacity = 0; lastArea = 800; }
                if (FlareL != null) FlareL.Opacity = 0;
                if (FlareR != null) FlareR.Opacity = 0;
                if (E1 != null) E1.Fill = accent;
                if (E2 != null) E2.Fill = accent;
                if (E3 != null) E3.Fill = accent;
                if (E4 != null) E4.Fill = accent;
                if (ProgFill != null) ProgFill.Background = accent;
                if (Island != null) Island.Background = pill;
                if (FlareL != null) FlareL.Fill = pill;
                if (FlareR != null) FlareR.Fill = pill;
                ApplyIslandShape();
                RefreshDockPage();
                UpdateBatteryUi();
                WireEvents();
                BuildTray();
                SetPage(Pg.Music);
                UpdateCompact();
                SourceInitialized += OnSourceInit;
                Loaded += async (_, _) =>
                {
                    try { await StartAsync(); } catch (Exception ex) { Program.LogCrash("IslandWindow.Loaded", ex); }
                };
            }
            catch (Exception ex)
            {
                Program.LogCrash("IslandWindow.Constructor", ex);
            }
        }

        void PositionTop()
        {
            Left = (SystemParameters.PrimaryScreenWidth - Width) / 2;
            Top = 0;
            glow.Width = SystemParameters.PrimaryScreenWidth; glow.Left = 0; glow.Top = 0;
            try { screenW = WF.Screen.PrimaryScreen.Bounds.Width; } catch { }
        }

        void ApplyIslandShape()
        {
            double r = Radius;
            bool blend = settings.Shape == IslandShape.BlendIntoScreen;
            double topInset = blend ? 0 : 16;
            HeaderPeekTransform.Y = 0;
            ExpandedHeader.Margin = new Thickness(18, 25, 18, 0);
            Island.CornerRadius = blend ? new CornerRadius(0, 0, r, r) : new CornerRadius(r);
            Island.Margin = new Thickness(0, topInset, 0, 0);
            CompactLayer.Margin = blend ? new Thickness(9, 0, 9, 0) : new Thickness(14, 0, 14, 0);
            CompactLayer.Height = 36;
            FlareL.Margin = new Thickness(0, topInset, 0, 0);
            FlareR.Margin = new Thickness(0, topInset, 0, 0);
            // These are children of Island's clipped content grid: offset the outer island only.
            ToastLayer.Margin = new Thickness(0);
            IntroLayer.Margin = new Thickness(0);
            ExpandedLayer.Margin = new Thickness(0);
            ExpandedLayer.Width = 400;
            ExpandedLayer.Height = 180;
            FlareL.Visibility = blend ? Visibility.Visible : Visibility.Collapsed;
            FlareR.Visibility = blend ? Visibility.Visible : Visibility.Collapsed;
            if (!blend)
            {
                FlareL.BeginAnimation(OpacityProperty, null);
                FlareR.BeginAnimation(OpacityProperty, null);
                FlareL.Opacity = FlareR.Opacity = 0;
            }
        }

        void OnSourceInit(object s, EventArgs e)
        {
            var h = new WindowInteropHelper(this).Handle;
            // never take focus, hide from Alt+Tab
            SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x08000000 | 0x00000080);
            var src = HwndSource.FromHwnd(h);
            src?.AddHook(WndProc);
            AddClipboardFormatListener(h);
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            switch (msg)
            {
                case 0x031D: // WM_CLIPBOARDUPDATE
                    Dispatcher.InvokeAsync(() => { clipTimer.Stop(); clipTimer.Start(); });
                    break;
                case 0x007E: // WM_DISPLAYCHANGE
                    Dispatcher.InvokeAsync(PositionTop);
                    break;
                case 0x0084: // WM_NCHITTEST: let clicks fall through everywhere except the island itself
                    {
                        try
                        {
                            long l = (long)lParam;
                            int x = (short)(l & 0xFFFF), y = (short)((l >> 16) & 0xFFFF);
                            bool inside = false;
                            Dispatcher.Invoke(() =>
                            {
                                var p = PointFromScreen(new Point(x, y));
                                var tl = Island.TranslatePoint(new Point(0, 0), this);
                                inside = Island.Opacity > 0.05 &&
                                          p.X >= tl.X && p.X <= tl.X + Island.ActualWidth &&
                                          p.Y >= tl.Y && p.Y <= tl.Y + Island.ActualHeight;
                            }, System.Windows.Threading.DispatcherPriority.Send, new TimeSpan(0, 0, 0, 0, 100));
                            if (!inside) { handled = true; return new IntPtr(-1); }
                        }
                        catch { }
                        break;
                    }
            }
            return IntPtr.Zero;
        }

        // =====================================================================
        //  Startup / wiring
        // =====================================================================
        async Task StartAsync()
        {
            try { gameMode = sys.GameActive(); } catch { }
            if (!gameMode)
            {
                if (Motion) { introActive = true; introTimer.Start(); }
                Refresh();
            }
            try { sys.StartAudio(); sys.StartBrightness(); sys.Cpu(); sys.Net(); CheckBattery(); } catch { }
            try { await media.InitAsync(); } catch { }
            try { await notif.InitAsync(); } catch { }
            _ = devices.StartAsync();
            SyncDismiss();
            tray.Text = gameMode ? "Ormyn (game mode)" : notif.Allowed ? "Ormyn" : "Ormyn (notification access off)";
            lastTitle = media.Title ?? "";
            firstLoad = false;
            OnMedia();
            tick.Start(); gameTimer.Start(); ScheduleClockSlot();
            if (notif.Allowed) notifTimer.Start();
            SystemEvents.PowerModeChanged += PowerChanged;
            await CheckGameAsync();
        }

        void WireEvents()
        {
            media.Changed += () => Dispatcher.InvokeAsync(OnMedia);
            sys.VolumeChanged += (v, m) => Dispatcher.InvokeAsync(() => OnVolume(v, m));
            sys.BrightnessChanged += b => Dispatcher.InvokeAsync(() => OnBrightness(b));
            devices.Connected += (kind, name, glyph) => Dispatcher.InvokeAsync(() =>
                ShowToast(ToastKind.Device, glyph, kind + " connected", name,
                    Color.FromRgb(0x30, 0xD1, 0x58), 3600));
            notif.Received += (app, title, body, call, icon, aumid) => Dispatcher.InvokeAsync(() => OnNotif(app, title, body, call, icon, aumid));
            timer.Finished += msg =>
            {
                try { System.Media.SystemSounds.Asterisk.Play(); } catch { }
                Dispatcher.InvokeAsync(() => ShowToast(ToastKind.Timer, "\uE916", timer.Label, msg, Color.FromRgb(0xFF, 0xB8, 0x4D), 5000));
            };

            tick.Tick += (_, _) => OnTick();
            gameTimer.Tick += async (_, _) => { try { await CheckGameAsync(); } catch { } };
            notifTimer.Tick += async (_, _) => { try { await notif.PollAsync(); } catch { } };
            clipTimer.Tick += (_, _) => { clipTimer.Stop(); OnClipboard(); };
            introTimer.Tick += (_, _) =>
            {
                introTimer.Stop(); introActive = false; Tint(baseAccent);
                if (media.Playing) Peek(RevealDurationMs); else Refresh();
            };
            peekTimer.Tick += (_, _) => { peekTimer.Stop(); peek = false; manualReveal = false; Refresh(); };
            edgeTimer.Tick += (_, _) => EdgeTick();
            clockTimer.Tick += (_, _) => { clockTimer.Stop(); Peek(60000); ScheduleClockSlot(); };
            toastTimer.Tick += (_, _) => { toastTimer.Stop(); EndToast(); };

            // hover -> expand / collapse (small delays so crossing the island doesn't flicker it)
            Island.MouseEnter += (_, _) => StartHover(true, 140);
            Island.MouseLeave += (_, _) => StartHover(false, 450);
            hoverTimer.Tick += (_, _) =>
            {
                hoverTimer.Stop();
                if (hovered != pendingHover) { hovered = pendingHover; if (hovered) Refresh(); else Peek(RevealDurationMs); }
            };
            Island.SizeChanged += (_, _) => PlaceFlares();
            Island.PreviewMouseWheel += (_, e) =>
            {
                if (Resolve() == "expanded") SetPage((Pg)(((int)page + (e.Delta < 0 ? 1 : 4)) % 5));
                e.Handled = true;
            };

            ToastLayer.MouseLeftButtonUp += (_, _) =>
            {
                if (!string.IsNullOrEmpty(toastLaunch)) LaunchApp(toastLaunch); // like a Windows toast: open the app
                toastTimer.Stop(); EndToast();
            };

            PrevBtn.Click += (_, _) => media.Prev();
            PlayBtn.Click += (_, _) => media.PlayPause();
            NextBtn.Click += (_, _) => media.Next();
            ProgTrack.MouseLeftButtonUp += (_, e) =>
            {
                if (ProgTrack.ActualWidth > 0) media.Seek(e.GetPosition(ProgTrack).X / ProgTrack.ActualWidth);
            };

            TPlay.Click += (_, _) => { timer.Toggle(); UpdateTimerUi(); Refresh(); };
            TReset.Click += (_, _) => { timer.Reset(); UpdateTimerUi(); Refresh(); };
            TModeBtn.Click += (_, _) => { timer.NextMode(); UpdateTimerUi(); Refresh(); };
            TMinus.Click += (_, _) => { timer.Adjust(-1); UpdateTimerUi(); };
            TPlus.Click += (_, _) => { timer.Adjust(1); UpdateTimerUi(); };
        }

        void PlaceFlares()
        {
            double off = Island.ActualWidth / 2 + 5.5;
            FlareLX.X = -off; FlareRX.X = off;
        }

        // Reveal the island for a while, then it flattens back into the top edge
        void Peek(int ms)
        {
            if (gameMode && !manualReveal) return;
            var until = DateTime.UtcNow.AddMilliseconds(ms);
            if (until > peekUntil) peekUntil = until;
            peek = true;
            peekTimer.Stop();
            peekTimer.Interval = peekUntil - DateTime.UtcNow;
            peekTimer.Start();
            Refresh();
        }

        // Cursor pushed against the top-middle of the screen while docked -> bring the island back
        void EdgeTick()
        {
            if (!GetCursorPos(out POINT p)) return;
            bool inZone = p.Y <= 20 && Math.Abs(p.X - screenW / 2) <= Math.Max(240, screenW * 0.15);
            if (!inZone) { edgeHits = 0; return; }
            if (++edgeHits >= 2) { edgeHits = 0; Peek(RevealDurationMs); }
        }

        // Clock appears on the half hour and the hour, for one minute
        void ScheduleClockSlot()
        {
            var now = DateTime.Now;
            var next = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0).AddMinutes(now.Minute < 30 ? 30 : 60);
            clockTimer.Interval = next - now;
            clockTimer.Start();
        }

        // Backlight along the whole top edge: only while a song plays and the island is docked
        void UpdateGlow()
        {
            bool on = !gameMode && media.HasMedia && media.Playing && Resolve() == "docked";
            glow.Set(on, baseAccent);
        }

        static void LaunchApp(string aumid)
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + aumid) { UseShellExecute = true }); }
            catch { }
        }

        void RefreshDockPage()
        {
            if (DockItems == null) return;
            DockItems.Children.Clear();
            foreach (var app in settings.DockApps.Take(5).ToList()) DockItems.Children.Add(CreateDockTile(app));
            if (settings.DockApps.Count < 5) DockItems.Children.Add(CreateAddDockTile());
        }

        static ControlTemplate DockButtonTemplate()
        {
            var root = new FrameworkElementFactory(typeof(Border), "TileSurface");
            root.SetValue(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(0x18, 255, 255, 255)));
            root.SetValue(Border.BorderBrushProperty, new SolidColorBrush(Color.FromArgb(0x26, 255, 255, 255)));
            root.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            root.SetValue(Border.CornerRadiusProperty, new CornerRadius(12));
            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            root.AppendChild(content);
            var template = new ControlTemplate(typeof(Button)) { VisualTree = root };
            var hover = new Trigger { Property = Button.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(0x38, 255, 255, 255)), "TileSurface"));
            hover.Setters.Add(new Setter(Border.BorderBrushProperty, new SolidColorBrush(Color.FromArgb(0x58, 255, 255, 255)), "TileSurface"));
            template.Triggers.Add(hover);
            var pressed = new Trigger { Property = Button.IsPressedProperty, Value = true };
            pressed.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(0x50, 255, 255, 255)), "TileSurface"));
            template.Triggers.Add(pressed);
            return template;
        }

        static ControlTemplate DockIconButtonTemplate()
        {
            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            return new ControlTemplate(typeof(Button)) { VisualTree = content };
        }

        Button CreateDockTile(DockApp app)
        {
            var body = new StackPanel { Width = 60, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var iconHost = new Grid { Width = 40, Height = 40, HorizontalAlignment = HorizontalAlignment.Center };
            BitmapSource icon = ReadDockIcon(app.Path);
            if (icon != null)
                iconHost.Children.Add(new Image { Source = icon, Width = 38, Height = 38, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            else
                iconHost.Children.Add(new TextBlock { Text = "\uE71D", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 29,
                    Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            body.Children.Add(iconHost);
            body.Children.Add(new TextBlock { Text = app.DisplayName, FontSize = 10.5, Foreground = DimBrush,
                TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center, MaxWidth = 60,
                Margin = new Thickness(0, 3, 0, 0), HorizontalAlignment = HorizontalAlignment.Center });

            var button = new Button { Content = body, Width = 64, Height = 76, Margin = new Thickness(2), Padding = new Thickness(2),
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, ToolTip = app.DisplayName,
                Template = DockIconButtonTemplate(), FocusVisualStyle = null, Focusable = false, IsTabStop = false };
            button.Click += (_, _) => LaunchDockApp(app);
            return button;
        }

        // Dark tray menu that matches the island: near-black surface, soft white text, gold check marks.
        sealed class DarkColorTable : WF.ProfessionalColorTable
        {
            static readonly System.Drawing.Color Surface = System.Drawing.Color.FromArgb(24, 24, 27);
            static readonly System.Drawing.Color Hover = System.Drawing.Color.FromArgb(48, 48, 54);
            public override System.Drawing.Color ToolStripDropDownBackground => Surface;
            public override System.Drawing.Color MenuBorder => System.Drawing.Color.FromArgb(56, 56, 62);
            public override System.Drawing.Color MenuItemBorder => System.Drawing.Color.Transparent;
            public override System.Drawing.Color MenuItemSelected => Hover;
            public override System.Drawing.Color MenuItemSelectedGradientBegin => Hover;
            public override System.Drawing.Color MenuItemSelectedGradientEnd => Hover;
            public override System.Drawing.Color MenuItemPressedGradientBegin => Hover;
            public override System.Drawing.Color MenuItemPressedGradientEnd => Hover;
            public override System.Drawing.Color ImageMarginGradientBegin => Surface;
            public override System.Drawing.Color ImageMarginGradientMiddle => Surface;
            public override System.Drawing.Color ImageMarginGradientEnd => Surface;
            public override System.Drawing.Color SeparatorDark => System.Drawing.Color.FromArgb(48, 48, 54);
            public override System.Drawing.Color SeparatorLight => System.Drawing.Color.FromArgb(48, 48, 54);
        }

        sealed class DarkMenuRenderer : WF.ToolStripProfessionalRenderer
        {
            public DarkMenuRenderer() : base(new DarkColorTable()) { RoundedEdges = false; }

            protected override void OnRenderItemText(WF.ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item != null && e.Item.Enabled
                    ? System.Drawing.Color.FromArgb(242, 242, 245)
                    : System.Drawing.Color.FromArgb(120, 120, 126);
                base.OnRenderItemText(e);
            }

            protected override void OnRenderItemCheck(WF.ToolStripItemImageRenderEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using var pen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(0xFF, 0xC8, 0x3D), 2f)
                { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
                var r = e.ImageRectangle;
                float x = r.Left + 2, y = r.Top + r.Height / 2f;
                g.DrawLines(pen, new[]
                {
                    new System.Drawing.PointF(x, y),
                    new System.Drawing.PointF(x + r.Width * 0.32f, y + r.Height * 0.34f),
                    new System.Drawing.PointF(x + r.Width * 0.78f, y - r.Height * 0.34f)
                });
            }
        }

        Button CreateAddDockTile()
        {
            var body = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            body.Children.Add(new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(17), Background = new SolidColorBrush(Color.FromArgb(35, 255, 255, 255)),
                Child = new TextBlock { Text = "+", FontSize = 25, FontWeight = FontWeights.Light, Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, -2, 0, 0) },
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 5) });
            body.Children.Add(new TextBlock { Text = "Add app", FontSize = 10.5, Foreground = DimBrush, TextAlignment = TextAlignment.Center });
            var button = new Button { Content = body, Width = 64, Height = 76, Margin = new Thickness(2), Padding = new Thickness(2),
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, ToolTip = "Add an app to Dock",
                Template = DockButtonTemplate(), FocusVisualStyle = null, Focusable = false, IsTabStop = false };
            button.Click += (_, _) => AddDockApp();
            return button;
        }

        static BitmapSource ReadDockIcon(string path)
        {
            string source = ResolveDockIconSource(path);
            return NotificationService.FileIcon(source) ?? (source == path ? null : NotificationService.FileIcon(path));
        }

        static string ResolveDockIconSource(string path)
        {
            if (!string.Equals(System.IO.Path.GetExtension(path), ".lnk", StringComparison.OrdinalIgnoreCase)) return path;
            object shell = null, shortcut = null;
            try
            {
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return path;
                shell = Activator.CreateInstance(shellType);
                shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod | BindingFlags.Public | BindingFlags.Instance, null, shell, new object[] { path });
                if (shortcut == null) return path;
                Type shortcutType = shortcut.GetType();

                string target = shortcutType.InvokeMember("TargetPath", BindingFlags.GetProperty | BindingFlags.Public | BindingFlags.Instance, null, shortcut, null) as string;
                target = Environment.ExpandEnvironmentVariables((target ?? "").Trim().Trim('"'));
                if (System.IO.File.Exists(target)) return target;

                string iconLocation = shortcutType.InvokeMember("IconLocation", BindingFlags.GetProperty | BindingFlags.Public | BindingFlags.Instance, null, shortcut, null) as string;
                if (!string.IsNullOrWhiteSpace(iconLocation))
                {
                    int comma = iconLocation.IndexOf(',');
                    if (comma >= 0) iconLocation = iconLocation.Substring(0, comma);
                    iconLocation = Environment.ExpandEnvironmentVariables(iconLocation.Trim().Trim('"'));
                    if (System.IO.File.Exists(iconLocation)) return iconLocation;
                }
            }
            catch { }
            finally
            {
                try { if (shortcut != null && Marshal.IsComObject(shortcut)) Marshal.FinalReleaseComObject(shortcut); } catch { }
                try { if (shell != null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell); } catch { }
            }
            return path;
        }

        void AddDockApp()
        {
            try
            {
                if (settings.DockApps.Count >= 5) return;
                var picker = new OpenFileDialog
                {
                    Title = "Choose an app for Dock",
                    Filter = "Applications and shortcuts (*.exe;*.lnk)|*.exe;*.lnk|All files (*.*)|*.*",
                    CheckFileExists = true,
                    Multiselect = false
                };
                // Keep the common dialog independent of Ormyn's no-activate island HWND.
                if (picker.ShowDialog() != true) return;

                string path = picker.FileName;
                string suggested = System.IO.Path.GetFileNameWithoutExtension(path);
                if (string.Equals(System.IO.Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        string friendly = FileVersionInfo.GetVersionInfo(path).FileDescription;
                        if (!string.IsNullOrWhiteSpace(friendly)) suggested = friendly.Trim();
                    }
                    catch { }
                }
                var dialog = new AppNameDialog(suggested);
                dialog.Completed += (accepted, displayName) =>
                {
                    if (accepted) AddDockAppEntry(path, displayName);
                };
                dialog.Show();
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not add this app to Dock.\n\n" + ex.Message, "Ormyn Dock",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        void AddDockAppEntry(string path, string displayName)
        {
            try
            {
                var existing = settings.DockApps.FirstOrDefault(a => string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase));
                if (existing == null)
                {
                    if (settings.DockApps.Count >= 5)
                    {
                        MessageBox.Show("Dock is limited to five apps. Remove one from the tray before adding another.",
                            "Ormyn Dock", MessageBoxButton.OK, MessageBoxImage.Information);
                        return;
                    }
                    settings.DockApps.Add(new DockApp { Path = path, DisplayName = displayName });
                }
                else existing.DisplayName = displayName;
                IslandSettingsStore.Save(settings);
                RefreshDockPage();
                RefreshDockTrayMenu();
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not add this app to Dock.\n\n" + ex.Message, "Ormyn Dock",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        static void LaunchDockApp(DockApp app)
        {
            try
            {
                Process.Start(new ProcessStartInfo(app.Path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not open " + app.DisplayName + ".\n\n" + ex.Message, "Ormyn Dock",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        void SetVisualStyle(IslandVisualStyle style)
        {
            settings.VisualStyle = style;
            IslandSettingsStore.Save(settings);
            lastPill = Colors.Transparent;
            ApplyPill(Resolve());
            Refresh();
        }

        void SetRevealDuration(int seconds)
        {
            settings.RevealDurationSeconds = seconds;
            IslandSettingsStore.Save(settings);
            if (peek)
            {
                peekUntil = DateTime.UtcNow.AddMilliseconds(RevealDurationMs);
                peekTimer.Stop();
                peekTimer.Interval = TimeSpan.FromMilliseconds(RevealDurationMs);
                peekTimer.Start();
            }
        }

        void SetClockFormat(bool use24Hour)
        {
            settings.Use24HourClock = use24Hour;
            IslandSettingsStore.Save(settings);
            UpdateCompact();
            if (Resolve() == "expanded") UpdateExpanded();
        }

        void SetIslandShape(IslandShape shape)
        {
            settings.Shape = shape;
            IslandSettingsStore.Save(settings);
            ApplyIslandShape();
            lastKey = null;
            Refresh();
        }

        void StartHover(bool enter, int ms)
        {
            pendingHover = enter;
            hoverTimer.Stop();
            hoverTimer.Interval = TimeSpan.FromMilliseconds(ms);
            hoverTimer.Start();
        }

        // =====================================================================
        //  Tray menu
        // =====================================================================
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        static bool Autostart
        {
            get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue("Ormyn") != null; }
            set
            {
                using var k = Registry.CurrentUser.OpenSubKey(RunKey, true);
                if (k == null) return;
                k.DeleteValue("DynamicIsland", false); // old names
                k.DeleteValue("Buddy", false);
                k.DeleteValue("Natalya", false);
                if (value) k.SetValue("Ormyn", "\"" + typeof(IslandWindow).Assembly.Location + "\"");
                else k.DeleteValue("Ormyn", false);
            }
        }

        static System.Drawing.Icon LoadIcon()
        {
            try
            {
                using var s = typeof(IslandWindow).Assembly.GetManifestResourceStream("ormyn.ico");
                if (s != null) return new System.Drawing.Icon(s, new System.Drawing.Size(32, 32));
            }
            catch { }
            return System.Drawing.SystemIcons.Application;
        }

        // carry a "Start with Windows" entry over from the old names
        static void MigrateAutostart()
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(RunKey, true);
                if (k == null) return;
                if (k.GetValue("Buddy") != null || k.GetValue("DynamicIsland") != null || k.GetValue("Natalya") != null)
                {
                    k.DeleteValue("Buddy", false); k.DeleteValue("DynamicIsland", false); k.DeleteValue("Natalya", false);
                    k.SetValue("Ormyn", "\"" + Environment.ProcessPath + "\"");
                }
            }
            catch { }
        }

        void BuildTray()
        {
            MigrateAutostart();
            WF.ToolStripManager.Renderer = new DarkMenuRenderer();
            var menu = new WF.ContextMenuStrip { Renderer = new DarkMenuRenderer() };
            var dnd = new WF.ToolStripMenuItem("Do Not Disturb") { CheckOnClick = true };
            dnd.CheckedChanged += (_, _) => SetDnd(dnd.Checked);
            var auto = new WF.ToolStripMenuItem("Start with Windows") { CheckOnClick = true, Checked = Autostart };
            auto.CheckedChanged += (_, _) => Autostart = auto.Checked;
            var hide = new WF.ToolStripMenuItem("Hide Windows pop-ups") { CheckOnClick = true, Checked = true };
            hide.CheckedChanged += (_, _) =>
            {
                hidePopups = hide.Checked; SyncDismiss();
                notifTimer.Interval = TimeSpan.FromMilliseconds(hidePopups ? 1500 : 2500);
            };
            var revealIsland = new WF.ToolStripMenuItem("Reveal island for 30 seconds");
            revealIsland.Click += (_, _) => { manualReveal = true; Peek(30000); };
            var island = new WF.ToolStripMenuItem("Island settings");
            var reveal = new WF.ToolStripMenuItem("Reveal duration");
            var durationItems = new System.Collections.Generic.List<WF.ToolStripMenuItem>();
            foreach (int seconds in new[] { 3, 5, 6, 8, 10, 15 })
            {
                var choice = new WF.ToolStripMenuItem(seconds + " seconds") { Checked = settings.RevealDurationSeconds == seconds };
                choice.Click += (_, _) =>
                {
                    SetRevealDuration(seconds);
                    foreach (var item in durationItems) item.Checked = item == choice;
                };
                durationItems.Add(choice);
                reveal.DropDownItems.Add(choice);
            }
            var material = new WF.ToolStripMenuItem("Appearance");
            var styleItems = new[]
            {
                new WF.ToolStripMenuItem("Opaque") { Checked = settings.VisualStyle == IslandVisualStyle.Opaque },
                new WF.ToolStripMenuItem("Blur") { Checked = settings.VisualStyle == IslandVisualStyle.Blur },
                new WF.ToolStripMenuItem("Liquid glass") { Checked = settings.VisualStyle == IslandVisualStyle.LiquidGlass }
            };
            styleItems[0].Click += (_, _) => SetVisualStyle(IslandVisualStyle.Opaque);
            styleItems[1].Click += (_, _) => SetVisualStyle(IslandVisualStyle.Blur);
            styleItems[2].Click += (_, _) => SetVisualStyle(IslandVisualStyle.LiquidGlass);
            foreach (var item in styleItems) material.DropDownItems.Add(item);
            material.DropDownItemClicked += (_, e) =>
            {
                foreach (var item in styleItems) item.Checked = item == e.ClickedItem;
            };
            island.DropDownItems.Add(reveal);
            island.DropDownItems.Add(material);
            var clockFormat = new WF.ToolStripMenuItem("Clock format");
            var clock24 = new WF.ToolStripMenuItem("24-hour") { Checked = settings.Use24HourClock };
            var clock12 = new WF.ToolStripMenuItem("12-hour") { Checked = !settings.Use24HourClock };
            clock24.Click += (_, _) =>
            {
                SetClockFormat(true);
                clock24.Checked = true;
                clock12.Checked = false;
            };
            clock12.Click += (_, _) =>
            {
                SetClockFormat(false);
                clock24.Checked = false;
                clock12.Checked = true;
            };
            clockFormat.DropDownItems.Add(clock24);
            clockFormat.DropDownItems.Add(clock12);
            island.DropDownItems.Add(clockFormat);
            var batteryIndicator = new WF.ToolStripMenuItem("Show battery indicator")
            {
                CheckOnClick = true,
                Checked = settings.ShowBatteryIndicator
            };
            batteryIndicator.CheckedChanged += (_, _) =>
            {
                settings.ShowBatteryIndicator = batteryIndicator.Checked;
                IslandSettingsStore.Save(settings);
                UpdateBatteryUi();
                Refresh();
            };
            island.DropDownItems.Add(batteryIndicator);
            var islandShape = new WF.ToolStripMenuItem("Island shape");
            var pillShape = new WF.ToolStripMenuItem("Pill") { Checked = settings.Shape == IslandShape.Pill };
            var blendShape = new WF.ToolStripMenuItem("Blend into screen") { Checked = settings.Shape == IslandShape.BlendIntoScreen };
            pillShape.Click += (_, _) =>
            {
                SetIslandShape(IslandShape.Pill);
                pillShape.Checked = true;
                blendShape.Checked = false;
            };
            blendShape.Click += (_, _) =>
            {
                SetIslandShape(IslandShape.BlendIntoScreen);
                pillShape.Checked = false;
                blendShape.Checked = true;
            };
            islandShape.DropDownItems.Add(pillShape);
            islandShape.DropDownItems.Add(blendShape);
            island.DropDownItems.Add(islandShape);
            dockMenu = new WF.ToolStripMenuItem("Dock apps");
            RefreshDockTrayMenu();
            var games = new WF.ToolStripMenuItem("Edit games list");
            games.Click += (_, _) => Process.Start(new ProcessStartInfo("notepad.exe", "\"" + sys.GamesFile + "\"") { UseShellExecute = true });
            var restart = new WF.ToolStripMenuItem("Restart");
            restart.Click += (_, _) => RestartApp();
            var quit = new WF.ToolStripMenuItem("Quit");
            quit.Click += (_, _) => Quit();
            menu.Items.AddRange(new WF.ToolStripItem[] { dnd, auto, hide, revealIsland, dockMenu, island, games, new WF.ToolStripSeparator(), restart, quit });

            tray = new WF.NotifyIcon
            {
                Icon = LoadIcon(),
                Text = "Ormyn",
                Visible = true,
                ContextMenuStrip = menu
            };
        }

        void RefreshDockTrayMenu()
        {
            if (dockMenu == null) return;
            dockMenu.DropDownItems.Clear();
            if (settings.DockApps.Count == 0)
            {
                dockMenu.DropDownItems.Add(new WF.ToolStripMenuItem("No apps added") { Enabled = false });
                return;
            }
            foreach (var app in settings.DockApps.ToList())
            {
                var remove = new WF.ToolStripMenuItem("Remove " + app.DisplayName);
                remove.Click += (_, _) =>
                {
                    settings.DockApps.Remove(app);
                    IslandSettingsStore.Save(settings);
                    RefreshDockPage();
                    RefreshDockTrayMenu();
                };
                dockMenu.DropDownItems.Add(remove);
            }
        }

        void Quit()
        {
            try
            {
                // Stop all timers first
                foreach (var t in new DispatcherTimer[] { tick, gameTimer, notifTimer, clipTimer, introTimer, peekTimer, edgeTimer, clockTimer, hoverTimer, toastTimer })
                {
                    try { t.Stop(); } catch { }
                }

                // Unsubscribe events
                media.Changed -= () => Dispatcher.InvokeAsync(OnMedia);
                sys.VolumeChanged -= (v, m) => Dispatcher.InvokeAsync(() => OnVolume(v, m));
                sys.BrightnessChanged -= b => Dispatcher.InvokeAsync(() => OnBrightness(b));
                devices.Connected -= (kind, name, glyph) => Dispatcher.InvokeAsync(() =>
                    ShowToast(ToastKind.Device, glyph, kind + " connected", name,
                        Color.FromRgb(0x30, 0xD1, 0x58), 3600));
                notif.Received -= (app, title, body, call, icon, aumid) => Dispatcher.InvokeAsync(() => OnNotif(app, title, body, call, icon, aumid));
                timer.Finished -= msg =>
                {
                    try { System.Media.SystemSounds.Asterisk.Play(); } catch { }
                    Dispatcher.InvokeAsync(() => ShowToast(ToastKind.Timer, "\uE916", timer.Label, msg, Color.FromRgb(0xFF, 0xB8, 0x4D), 5000));
                };
                tick.Tick -= (_, _) => OnTick();
                gameTimer.Tick -= async (_, _) => { try { await CheckGameAsync(); } catch { } };
                notifTimer.Tick -= async (_, _) => { try { await notif.PollAsync(); } catch { } };
                clipTimer.Tick -= (_, _) => { clipTimer.Stop(); OnClipboard(); };
                introTimer.Tick -= (_, _) =>
                {
                    introTimer.Stop(); introActive = false; Tint(baseAccent);
                    if (media.Playing) Peek(RevealDurationMs); else Refresh();
                };
                peekTimer.Tick -= (_, _) => { peekTimer.Stop(); peek = false; manualReveal = false; Refresh(); };
                edgeTimer.Tick -= (_, _) => EdgeTick();
                clockTimer.Tick -= (_, _) => { clockTimer.Stop(); Peek(60000); ScheduleClockSlot(); };

                // Remove HwndSource hook
                var h = new WindowInteropHelper(this).Handle;
                var src = HwndSource.FromHwnd(h);
                src?.RemoveHook(WndProc);

                // Remove clipboard listener
                try { RemoveClipboardFormatListener(h); } catch { }

                // Unsubscribe power events
                SystemEvents.PowerModeChanged -= PowerChanged;

                // Dispose services individually
                try { media.Dispose(); } catch { }
                try { sys.Dispose(); } catch { }
                try { notif.Dispose(); } catch { }
                try { devices.Dispose(); } catch { }

                // Dispose tray
                if (tray != null)
                {
                    try { tray.Visible = false; } catch { }
                    try { tray.Dispose(); } catch { }
                    tray = null;
                }

                // Close glow window
                try { glow.Close(); } catch { }
            }
            catch { }

            Application.Current.Shutdown();
        }

        void RestartApp()
        {
            try
            {
                string executable = typeof(IslandWindow).Assembly.Location;
                if (string.IsNullOrWhiteSpace(executable))
                    executable = Process.GetCurrentProcess().MainModule?.FileName;
                if (string.IsNullOrWhiteSpace(executable))
                    throw new InvalidOperationException("Could not locate the Ormyn executable.");

                var started = Process.Start(new ProcessStartInfo(executable)
                {
                    UseShellExecute = true,
                    WorkingDirectory = AppContext.BaseDirectory
                });
                // Give the new process a moment to start before shutting down
                if (started != null)
                {
                    try { started.WaitForInputIdle(2000); } catch { }
                }
                Quit();
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not restart Ormyn.\n\n" + ex.Message, "Ormyn",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // only dismiss Windows' pop-up when the island is actually going to show the notification
        void SyncDismiss() => notif.DismissOriginals = hidePopups && !manualDnd;

        void SetDnd(bool on)
        {
            manualDnd = on; SyncDismiss();
            ShowToast(ToastKind.Dnd, "\uE708", on ? "Do Not Disturb on" : "Do Not Disturb off",
                      on ? "Alerts are silenced" : "", Color.FromRgb(0xFF, 0xC8, 0x3D), 1800);
        }

        // =====================================================================
        //  State machine + animation
        // =====================================================================
        string Resolve()
        {
            if (gameMode && !manualReveal) return "hidden";
            if (introActive) return "intro";
            if (toastActive && (!hovered || curToast == ToastKind.Call || curToast == ToastKind.Notification)) return "toast";
            if (hovered) return "expanded";
            return peek ? "compact" : "docked";
        }

        void Refresh()
        {
            string st = Resolve();
            bool hm = media.HasMedia, tr = timer.Running;
            UpdateCompact();

            string key = st == "compact" ? $"c{hm}{media.Playing}{tr}{CompactBatteryHostVisibility}{settings.Use24HourClock}{settings.Shape}"
                       : st == "toast" ? "toast" + curToast
                       : st;
            if (key == lastKey) return;
            lastKey = key;

            double w, h;
            switch (st)
            {
                case "hidden": w = 40; h = 20; break;
                case "toast":
                    bool call = curToast == ToastKind.Call;
                    bool appNotification = curToast == ToastKind.Notification;
                    bool pillToast = settings.Shape == IslandShape.Pill;
                    w = (call ? 320 : appNotification ? 300 : 330) + (pillToast ? 28 : 0);
                    h = (call ? 62 : appNotification ? 60 : 56) + (pillToast ? 12 : 0);
                    ToastLayer.Width = w; ToastLayer.Height = h;
                    break;
                case "docked": w = 300; h = 0; break;   // flattens into the top edge
                case "intro":
                    bool pillIntro = settings.Shape == IslandShape.Pill;
                    w = pillIntro ? 140 : 124; h = pillIntro ? 60 : 52;
                    IntroLayer.Width = w; IntroLayer.Height = h;
                    break;
                case "expanded":
                    w = 400; h = 180;
                    ExpandedLayer.Width = 400; ExpandedLayer.Height = 180;
                    break;
                default:
                    bool pillCompact = settings.Shape == IslandShape.Pill;
                    double idleBatteryRoom = !hm && CompactBatteryHostVisibility == Visibility.Visible
                        ? (tr ? (settings.Use24HourClock ? 36 : 60) : (settings.Use24HourClock ? 20 : 36))
                        : 0;
                    w = (hm ? 204 : 88) + (tr ? 66 : 0) + (pillCompact ? 28 : 0) + idleBatteryRoom;
                    h = 36;
                    break;
            }
            AnimateIsland(w, h, st);
            Fade(CompactLayer, st == "compact");
            Fade(ToastLayer, st == "toast");
            Fade(IntroLayer, st == "intro");
            if (st == "intro") PlayIntro();
            Fade(ExpandedLayer, st == "expanded");
            Island.IsHitTestVisible = st != "hidden" && st != "docked";
            if (st == "expanded") UpdateExpanded();
            ApplyBloom(st);
            ApplyPill(st);
            UpdateEq(st);
            UpdateGlow();
            edgeTimer.IsEnabled = st == "docked";
        }

        void AnimateIsland(double w, double h, string st)
        {
            bool grow = w * h > lastArea;
            lastArea = w * h;

            // Critically smooth motion: quick ease-out when growing, ease-in-out when shrinking. No overshoot.
            // WPF animates from the current value, so a new state can interrupt mid-flight without a jump.
            bool calm = st == "intro";
            IEasingFunction ease = calm ? (IEasingFunction)new QuinticEase { EasingMode = EasingMode.EaseOut }
                : grow ? (IEasingFunction)new QuarticEase { EasingMode = EasingMode.EaseOut }
                : new CubicEase { EasingMode = EasingMode.EaseInOut };
            var dur = D(calm ? 560 : grow ? 520 : st == "docked" ? 480 : 380);

            Island.BeginAnimation(WidthProperty, new DoubleAnimation(w, dur) { EasingFunction = ease });
            Island.BeginAnimation(HeightProperty, new DoubleAnimation(h, dur) { EasingFunction = ease });
            double corner = Math.Min(h / 2, settings.Shape == IslandShape.Pill ? 46 : 36);
            BeginAnimation(RadiusProperty, new DoubleAnimation(corner, D(380))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            var fade = new DoubleAnimation(st == "hidden" || st == "docked" ? 0 : 1, D(250));
            Island.BeginAnimation(OpacityProperty, fade);
            bool showFlares = settings.Shape == IslandShape.BlendIntoScreen;
            FlareL.Visibility = showFlares ? Visibility.Visible : Visibility.Collapsed;
            FlareR.Visibility = showFlares ? Visibility.Visible : Visibility.Collapsed;
            if (showFlares)
            {
                var flareFade = new DoubleAnimation(st == "hidden" || st == "docked" ? 0 : 1, D(250));
                FlareL.BeginAnimation(OpacityProperty, flareFade);
                FlareR.BeginAnimation(OpacityProperty, flareFade);
            }
            else
            {
                FlareL.BeginAnimation(OpacityProperty, null);
                FlareR.BeginAnimation(OpacityProperty, null);
                FlareL.Opacity = FlareR.Opacity = 0;
            }
        }

        // Cross-fade: incoming layer fades in slightly after the island starts moving
        void Fade(FrameworkElement e, bool show)
        {
            e.Tag = show;
            e.IsHitTestVisible = show;
            if (show)
            {
                e.Visibility = Visibility.Visible;
                e.BeginAnimation(OpacityProperty, new DoubleAnimation(1, D(220)) { BeginTime = D(110) });
            }
            else
            {
                var a = new DoubleAnimation(0, D(120));
                a.Completed += (_, _) => { if (e.Tag is bool b && !b) e.Visibility = Visibility.Collapsed; };
                e.BeginAnimation(OpacityProperty, a);
            }
        }

        // =====================================================================
        //  Bloom (coloured glow, tinted by album art / event colour)
        // =====================================================================
        void Tint(Color c) =>
            Bloom.BeginAnimation(DropShadowEffect.ColorProperty, new ColorAnimation(c, D(450)));

        void TintForState(string st)
        {
            if (toastActive) return;
            Tint(st == "expanded" && !media.HasMedia ? Colors.White : baseAccent);
        }

        void ApplyBloom(string st)
        {
            if (st == "intro") { PlayIntroBloom(); lastBloomKey = "intro"; return; }
            double o = 0; bool breathe = false;
            switch (st)
            {
                case "toast": o = 0.8; break;
                case "expanded": o = media.HasMedia ? 0.55 : 0.2; break;
                case "compact": o = media.HasMedia ? 0.42 : 0; breathe = media.HasMedia && media.Playing; break;
            }
            string key = st + o + breathe;
            if (key == lastBloomKey) return;
            lastBloomKey = key;
            TintForState(st);

            DoubleAnimation a = breathe
                ? new DoubleAnimation(o * 0.4, o, TimeSpan.FromSeconds(2.2))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                }
                : new DoubleAnimation(o, D(350));
            Timeline.SetDesiredFrameRate(a, 24); // keep the idle glow cheap
            Bloom.BeginAnimation(DropShadowEffect.OpacityProperty, a);
            Bloom.BeginAnimation(DropShadowEffect.BlurRadiusProperty,
                new DoubleAnimation(st == "toast" ? 46 : 34, D(400)));
        }

        // ---- startup animation (~1.5 s): the pill grows out of the top edge, the eyes open from closed slits,
        //      one soft gold bloom, then it docks. No text, no blink, no colour cycling, no overshoot. ----
        static KeyTime T(int ms) => KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms));

        void PlayIntro()
        {
            var total = TimeSpan.FromMilliseconds(IntroMs);

            // closed slits -> open
            var open = new DoubleAnimationUsingKeyFrames { Duration = total };
            open.KeyFrames.Add(new LinearDoubleKeyFrame(0.06, T(0)));
            open.KeyFrames.Add(new LinearDoubleKeyFrame(0.06, T(430)));
            open.KeyFrames.Add(new EasingDoubleKeyFrame(1, T(760), new QuarticEase { EasingMode = EasingMode.EaseOut }));
            EyesScale.BeginAnimation(ScaleTransform.ScaleYProperty, open);

            // the closed slits glow faintly first, then brighten as they open
            var glowIn = new DoubleAnimationUsingKeyFrames { Duration = total };
            glowIn.KeyFrames.Add(new LinearDoubleKeyFrame(0, T(0)));
            glowIn.KeyFrames.Add(new LinearDoubleKeyFrame(0, T(220)));
            glowIn.KeyFrames.Add(new LinearDoubleKeyFrame(0.45, T(380)));
            glowIn.KeyFrames.Add(new LinearDoubleKeyFrame(0.45, T(430)));
            glowIn.KeyFrames.Add(new EasingDoubleKeyFrame(1, T(700), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
            IntroEyes.BeginAnimation(OpacityProperty, glowIn);
        }

        void PlayIntroBloom()
        {
            var total = TimeSpan.FromMilliseconds(IntroMs);
            Bloom.BeginAnimation(DropShadowEffect.ColorProperty, new ColorAnimation(Color.FromRgb(0xFF, 0xC8, 0x3D), TimeSpan.FromMilliseconds(120)));

            var op = new DoubleAnimationUsingKeyFrames { Duration = total };
            op.KeyFrames.Add(new LinearDoubleKeyFrame(0, T(0)));
            op.KeyFrames.Add(new LinearDoubleKeyFrame(0, T(250)));
            op.KeyFrames.Add(new EasingDoubleKeyFrame(0.5, T(740), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
            op.KeyFrames.Add(new EasingDoubleKeyFrame(0, T(IntroMs), new QuadraticEase { EasingMode = EasingMode.EaseInOut }));
            Bloom.BeginAnimation(DropShadowEffect.OpacityProperty, op);
            Bloom.BeginAnimation(DropShadowEffect.BlurRadiusProperty, new DoubleAnimation(34, TimeSpan.FromMilliseconds(500)));
        }

        // Render material effects inside the rounded island surface; do not blur the transparent host window.
        void ApplyPill(string st)
        {
            bool tinted = media.HasMedia && media.Playing && (st == "compact" || st == "expanded");
            byte alpha = settings.VisualStyle == IslandVisualStyle.Opaque ? (byte)255 :
                settings.VisualStyle == IslandVisualStyle.Blur ? (byte)226 : (byte)166;
            double tintFactor = settings.VisualStyle == IslandVisualStyle.LiquidGlass ? 0.42 : 0.5;
            Color target = tinted
                ? Color.FromArgb(alpha, (byte)(baseAccent.R * tintFactor), (byte)(baseAccent.G * tintFactor), (byte)(baseAccent.B * tintFactor))
                : settings.VisualStyle == IslandVisualStyle.LiquidGlass
                    ? Color.FromArgb(alpha, 20, 22, 27)
                    : settings.VisualStyle == IslandVisualStyle.Blur
                        ? Color.FromArgb(alpha, 25, 27, 32)
                        : Color.FromArgb(alpha, 0, 0, 0);
            double sheen = settings.VisualStyle == IslandVisualStyle.LiquidGlass ? 0.70 :
                settings.VisualStyle == IslandVisualStyle.Blur ? 0.20 : 0;
            Island.BorderBrush = Brushes.Transparent;
            Island.BorderThickness = new Thickness(0);
            Sheen.BeginAnimation(OpacityProperty, new DoubleAnimation(sheen, D(500)));
            if (target == lastPill) return;
            lastPill = target;
            pill.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(target, D(500)));
        }

        void UpdateEq(string st)
        {
            bool want = st == "compact" && media.HasMedia && media.Playing;
            if (want == eqOn) return;
            eqOn = want;
            var bars = new[] { S1, S2, S3, S4 };
            int[] ms = { 420, 560, 360, 500 };
            for (int i = 0; i < bars.Length; i++)
            {
                if (want && !Motion)
                {
                    bars[i].ScaleY = 0.85;
                }
                else if (want)
                {
                    var a = new DoubleAnimation(0.25, 1, TimeSpan.FromMilliseconds(ms[i]))
                    {
                        AutoReverse = true,
                        RepeatBehavior = RepeatBehavior.Forever,
                        EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                    };
                    Timeline.SetDesiredFrameRate(a, 24);
                    bars[i].BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, a);
                }
                else
                {
                    bars[i].BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, null);
                    bars[i].ScaleY = 0.4;
                }
            }
        }

        // =====================================================================
        //  Content updates
        // =====================================================================
        string Clock() => DateTime.Now.ToString(settings.Use24HourClock ? "HH:mm" : "h:mm tt");

        static string Fmt(TimeSpan t)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";
        }

        static string Rate(double b)
        {
            if (b >= 1 << 20) return $"{b / (1 << 20):0.0} MB/s";
            if (b >= 1 << 10) return $"{b / (1 << 10):0} KB/s";
            return $"{b:0} B/s";
        }

        void UpdateCompact()
        {
            bool hm = media.HasMedia, tr = timer.Running;
            UpdateBatteryUi();
            bool batteryGlyphVisible = CompactBatteryHostVisibility == Visibility.Visible;
            bool idleWithBattery = !hm && batteryGlyphVisible;
            Grid.SetColumn(CClockHost, hm || idleWithBattery ? 1 : 0);
            Grid.SetColumnSpan(CClockHost, hm || idleWithBattery ? 1 : 3);
            var side = new GridLength(hm ? 28 : 0);
            if (CCol0.Width != side) CCol0.Width = side;
            var right = new GridLength(hm && media.Playing ? 52 : 30);
            if (CCol2.Width != right) CCol2.Width = right;
            CArt.Visibility = hm ? Visibility.Visible : Visibility.Collapsed;
            Eq.Visibility = hm && media.Playing ? Visibility.Visible : Visibility.Collapsed;
            string t = tr ? Clock() + "  ·  " + Fmt(timer.Display) : Clock();
            if (CText.Text != t) CText.Text = t;
        }

        void UpdateBatteryUi()
        {
            try
            {
                if (!settings.ShowBatteryIndicator)
                {
                    BatteryHost.Visibility = Visibility.Collapsed;
                    BatteryText.Visibility = Visibility.Collapsed;
                    if (CompactBatteryHost != null) CompactBatteryHost.Visibility = Visibility.Collapsed;
                    return;
                }

                var (pct, charging, has) = sys.Battery();
                bool available = has && pct >= 0 && pct <= 100;
                BatteryHost.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
                BatteryText.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
                if (CompactBatteryHost != null) CompactBatteryHost.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
                if (!available) return;

                if (batteryIndicator == null)
                {
                    batteryIndicator = new BatteryIndicator(27, 15);
                    BatteryHost.Children.Add(batteryIndicator);
                }
                if (compactBatteryIndicator == null)
                {
                    compactBatteryIndicator = new BatteryIndicator(24, 13);
                    CompactBatteryHost.Children.Add(compactBatteryIndicator);
                }
                batteryIndicator.SetPercent(pct);
                compactBatteryIndicator.SetPercent(pct);
                BatteryText.Text = pct + "%";
                BatteryText.ToolTip = charging ? "Charging" : "Battery";
                if (CompactBatteryHost != null) CompactBatteryHost.ToolTip = pct + "%" + (charging ? " · Charging" : "");
            }
            catch
            {
                BatteryHost.Visibility = Visibility.Collapsed;
                BatteryText.Visibility = Visibility.Collapsed;
                if (CompactBatteryHost != null) CompactBatteryHost.Visibility = Visibility.Collapsed;
            }
        }

        void SetPage(Pg p)
        {
            page = p;
            var pages = new UIElement[] { MusicPage, TimerPage, AudioPage, StatsPage, DockPage };
            for (int i = 0; i < pages.Length; i++)
            {
                bool on = i == (int)p;
                if (on && pages[i].Visibility != Visibility.Visible)
                {
                    pages[i].Visibility = Visibility.Visible;
                    pages[i].BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
                }
                else if (!on) pages[i].Visibility = Visibility.Collapsed;
            }
            UpdateSectionDots();
            UpdateExpanded();
        }

        void UpdateSectionDots()
        {
            var dots = new Ellipse[] { SectionDotMusic, SectionDotTimer, SectionDotAudio, SectionDotSystem, SectionDotDock };
            var scales = new ScaleTransform[] { SectionDotScaleMusic, SectionDotScaleTimer, SectionDotScaleAudio, SectionDotScaleSystem, SectionDotScaleDock };
            for (int i = 0; i < dots.Length; i++)
            {
                bool active = i == (int)page;
                dots[i].Fill = active ? Brushes.White : Frozen(Color.FromRgb(118, 123, 132));
                dots[i].Opacity = active ? 1.0 : 0.78;
                dots[i].Effect = active ? new DropShadowEffect
                {
                    Color = Colors.White,
                    BlurRadius = 10,
                    ShadowDepth = 0,
                    Opacity = 0.9
                } : null;
                double size = active ? 1.5 : 1.0;
                var animation = new DoubleAnimation(size, TimeSpan.FromMilliseconds(170))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                scales[i].BeginAnimation(ScaleTransform.ScaleXProperty, animation);
                scales[i].BeginAnimation(ScaleTransform.ScaleYProperty, animation);
            }
        }

        void UpdateExpanded()
        {
            UpdateBatteryUi();
            HeadClock.Text = DateTime.Now.ToString(settings.Use24HourClock ? "ddd d MMM  ·  HH:mm" : "ddd d MMM  ·  h:mm tt");
            switch (page)
            {
                case Pg.Music: UpdateProgress(); break;
                case Pg.Timer: UpdateTimerUi(); break;
                case Pg.Audio: UpdateAudio(); break;
                case Pg.System: UpdateStats(); break;
                case Pg.Dock: break;
            }
        }

        void UpdateProgress()
        {
            bool has = media.HasMedia && media.Duration.TotalSeconds > 1;
            ProgBox.Visibility = has ? Visibility.Visible : Visibility.Hidden;
            if (!has) return;
            var pos = media.CurrentPosition;
            double f = Math.Clamp(pos.TotalSeconds / media.Duration.TotalSeconds, 0, 1);
            ProgFill.Width = f * ProgTrack.ActualWidth;
            PosText.Text = Fmt(pos);
            DurText.Text = Fmt(media.Duration);
        }

        void UpdateTimerUi()
        {
            TimerMode.Text = timer.Label;
            TimerText.Text = Fmt(timer.Display);
            TimerPlayGlyph.Data = timer.Running ? PauseGeometry : PlayGeometry;
            var v = timer.Mode == TMode.Timer && !timer.Running ? Visibility.Visible : Visibility.Hidden;
            TMinus.Visibility = v; TPlus.Visibility = v;
        }

        void UpdateAudio()
        {
            if (micTile == null)
            {
                micTile = new DialTile("Microphone", "\uE720", null);
                micTile.MuteToggled += m => sys.SetMicMute(m);
                micTile.VolumeSet += v => sys.SetMicVol((float)v);
                MicHost.Children.Add(micTile);
            }
            var mic = sys.GetMic();
            micTile.IsEnabled = mic.ok;
            micTile.Opacity = mic.ok ? 1 : 0.4;
            if (mic.ok) micTile.Sync(mic.muted, mic.vol);

            var shown = sys.GetApps().Take(3).ToList();
            foreach (var gone in appTiles.Keys.Except(shown.Select(a => a.Key)).ToList())
            {
                AppsPanel.Children.Remove(appTiles[gone]);
                appTiles.Remove(gone);
            }
            foreach (var a in shown)
            {
                if (!appTiles.TryGetValue(a.Key, out var tile))
                {
                    string key = a.Key;
                    tile = new DialTile(a.Name, "\uE767", a.Icon) { Margin = new Thickness(0, 0, 4, 0) };
                    tile.MuteToggled += m => sys.SetAppMute(key, m);
                    tile.VolumeSet += v => sys.SetAppVol(key, (float)v);
                    appTiles[key] = tile;
                    AppsPanel.Children.Add(tile);
                }
                tile.Sync(a.Muted, a.Volume);
            }
            NoApps.Visibility = appTiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void UpdateStats()
        {
            CpuV.Text = $"{sys.Cpu():0}%";
            RamV.Text = $"{sys.Ram()}%";
            var (down, up) = sys.Net();
            NetV.Text = "↓ " + Rate(down);
            NetS.Text = "↑ " + Rate(up);
            var (pct, chg, has) = sys.Battery();
            BatV.Text = has ? pct + "%" : "AC";
            BatS.Text = has ? (chg ? "Charging" : "Battery") : "Plugged in";
        }

        void OnTick()
        {
            timer.Tick();
            if (gameMode) return;
            string st = Resolve();
            if (st == "docked") return;
            if (st == "expanded") UpdateExpanded();
            Refresh();
        }

        // =====================================================================
        //  Events -> toasts
        // =====================================================================
        void OnMedia()
        {
            if (ArtBrush != null && CArtBrush != null)
            {
                ArtBrush.ImageSource = media.Art;
                CArtBrush.ImageSource = media.Art;
            }
            if (SongTitle != null) SongTitle.Text = media.HasMedia ? media.Title : "Nothing playing";
            if (SongArtist != null) SongArtist.Text = media.HasMedia ? media.Artist : "Play something in Spotify or YouTube Music";
            if (MediaPlayGlyph != null) MediaPlayGlyph.Data = media.Playing ? PauseGeometry : PlayGeometry;

            baseAccent = media.HasMedia && media.Art != null ? media.Accent : DefaultAccent;
            accent.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(baseAccent, TimeSpan.FromMilliseconds(500)));
            TintForState(Resolve());
            ApplyPill(Resolve());

            bool newTrack = media.HasMedia && media.Title != lastTitle;
            lastTitle = media.Title ?? "";
            bool started = media.Playing && !wasPlaying;
            wasPlaying = media.Playing;
            if (started || (newTrack && media.Playing)) Peek(RevealDurationMs);   // show briefly, then dock with backlight
            if (newTrack && media.Playing && !firstLoad)
                ShowToast(ToastKind.Track, "\uE8D6", media.Title, media.Artist, baseAccent, 2600);

            Refresh();
            UpdateGlow();
            if (Resolve() == "expanded") UpdateExpanded();
        }

        static Color MainIconColor(BitmapSource icon)
        {
            try
            {
                var pixelsSource = new FormatConvertedBitmap(icon, PixelFormats.Bgra32, null, 0);
                int width = pixelsSource.PixelWidth, height = pixelsSource.PixelHeight;
                if (width <= 0 || height <= 0) return Color.FromRgb(255, 159, 10);
                int stride = width * 4;
                var pixels = new byte[stride * height];
                pixelsSource.CopyPixels(pixels, stride, 0);
                var counts = new int[4096];
                var red = new int[4096]; var green = new int[4096]; var blue = new int[4096];
                int total = 0, totalR = 0, totalG = 0, totalB = 0, best = -1, bestCount = 0;
                int sx = Math.Max(1, width / 48), sy = Math.Max(1, height / 48);
                for (int y = 0; y < height; y += sy)
                for (int x = 0; x < width; x += sx)
                {
                    int p = y * stride + x * 4;
                    int b = pixels[p], g = pixels[p + 1], r = pixels[p + 2], a = pixels[p + 3];
                    if (a < 96) continue;
                    total++; totalR += r; totalG += g; totalB += b;
                    int high = Math.Max(r, Math.Max(g, b)), low = Math.Min(r, Math.Min(g, b));
                    if (high - low < 28 || high < 42 || low > 248) continue;
                    int bucket = ((r >> 4) << 8) | ((g >> 4) << 4) | (b >> 4);
                    counts[bucket]++; red[bucket] += r; green[bucket] += g; blue[bucket] += b;
                    if (counts[bucket] > bestCount) { best = bucket; bestCount = counts[bucket]; }
                }
                if (best >= 0 && bestCount > 0)
                    return Color.FromRgb((byte)(red[best] / bestCount), (byte)(green[best] / bestCount), (byte)(blue[best] / bestCount));
                if (total > 0) return Color.FromRgb((byte)(totalR / total), (byte)(totalG / total), (byte)(totalB / total));
            }
            catch { }
            return Color.FromRgb(255, 159, 10);
        }

        void ShowToast(ToastKind k, string glyph, string title, string sub, Color c, int ms, double bar = -1, BitmapSource icon = null, string launch = null)
        {
            if (gameMode) return;
            if (manualDnd && k != ToastKind.Dnd && k != ToastKind.Timer) return;
            if (icon != null && (k == ToastKind.Notification || k == ToastKind.Call)) c = MainIconColor(icon);

            curToast = k; toastActive = true;
            toastLaunch = launch;
            ToastLayer.Cursor = string.IsNullOrEmpty(launch) ? Cursors.Arrow : Cursors.Hand;
            TGlyph.Text = glyph;
            TTitle.Text = title ?? "";
            TSub.Text = sub ?? "";
            TSub.Visibility = string.IsNullOrEmpty(sub) ? Visibility.Collapsed : Visibility.Visible;
            bool hasIcon = icon != null;
            TIconImg.Source = icon;
            TIconImg.Visibility = hasIcon ? Visibility.Visible : Visibility.Collapsed;
            TGlyph.Visibility = hasIcon ? Visibility.Collapsed : Visibility.Visible;
            TIcon.Width = TIcon.Height = hasIcon ? 36 : 34;
            TIcon.CornerRadius = new CornerRadius(hasIcon ? 10 : 17);
            TIcon.Background = hasIcon ? Brushes.Transparent : new SolidColorBrush(c);
            TBarBox.Visibility = bar >= 0 ? Visibility.Visible : Visibility.Collapsed;
            if (bar >= 0)
                TBarFill.BeginAnimation(WidthProperty, new DoubleAnimation(BarW * Math.Clamp(bar, 0, 1), TimeSpan.FromMilliseconds(140)));
            Tint(c);

            toastTimer.Stop();
            toastTimer.Interval = TimeSpan.FromMilliseconds(ms);
            toastTimer.Start();
            Refresh();
        }

        void EndToast()
        {
            toastActive = false; curToast = ToastKind.None;
            TintForState(Resolve());
            Refresh();
        }

        void OnVolume(float v, bool muted)
        {
            string g = muted || v <= 0 ? "\uE74F" : v < 0.34f ? "\uE993" : v < 0.67f ? "\uE994" : "\uE995";
            ShowToast(ToastKind.Volume, g, muted ? "Muted" : "Volume", $"{(int)Math.Round(v * 100)}%",
                      Color.FromRgb(0x5A, 0xC8, 0xFA), 1500, muted ? 0 : v);
        }

        void OnBrightness(int b) =>
            ShowToast(ToastKind.Brightness, "\uE706", "Brightness", $"{b}%", Color.FromRgb(0xFF, 0xD6, 0x0A), 1500, b / 100.0);

        void OnNotif(string app, string title, string body, bool call, BitmapSource icon, string aumid)
        {
            string appName = string.IsNullOrWhiteSpace(app) ? "App" : app.Trim();
            string message = string.Join(" · ", new[] { title, body }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()));
            if (call)
            {
                bool missed = (title + " " + body).ToLowerInvariant().Contains("missed");
                string callMessage = (missed ? "Missed call" : "Call") + (string.IsNullOrWhiteSpace(message) ? "" : " · " + message);
                ShowToast(ToastKind.Call, "\uE717", appName, callMessage,
                          missed ? Color.FromRgb(0xFF, 0x45, 0x3A) : Color.FromRgb(0x30, 0xD1, 0x58), missed ? 5000 : 9000, icon: icon, launch: aumid);
            }
            else
            {
                ShowToast(ToastKind.Notification, "\uE7E7", appName,
                          string.IsNullOrWhiteSpace(message) ? "New notification" : message,
                          Color.FromRgb(0xFF, 0x9F, 0x0A), 4000, icon: icon, launch: aumid);
            }
        }

        void OnClipboard()
        {
            try
            {
                string sub;
                bool secret = Clipboard.ContainsData("ExcludeClipboardContentFromMonitorProcessing"); // password managers
                if (Clipboard.ContainsText())
                {
                    string t = secret ? "" : Clipboard.GetText().Trim().Replace("\r", " ").Replace("\n", " ");
                    sub = t.Length > 40 ? t.Substring(0, 40) + "…" : t;
                }
                else if (Clipboard.ContainsFileDropList())
                {
                    int n = Clipboard.GetFileDropList().Count;
                    sub = n == 1 ? "1 file" : n + " files";
                }
                else if (Clipboard.ContainsImage()) sub = "Image";
                else return;
                ShowToast(ToastKind.Clipboard, "\uE8C8", "Copied to clipboard", sub, Color.FromRgb(0x34, 0xD3, 0x99), 1800);
            }
            catch { }
        }

        // ---- battery ----
        void PowerChanged(object s, PowerModeChangedEventArgs e) => Dispatcher.InvokeAsync(CheckBattery);

        void CheckBattery()
        {
            try
            {
                var (pct, online, has) = sys.Battery();
                if (!has) return;
                if (!batInit) { batInit = true; lastOnline = online; return; }
                if (online != lastOnline)
                {
                    lastOnline = online;
                    ShowToast(ToastKind.Battery, online ? "\uE83E" : "\uE83F", online ? "Charging" : "Unplugged",
                              pct + "% battery", online ? Color.FromRgb(0x30, 0xD1, 0x58) : Color.FromRgb(0xFF, 0xB8, 0x4D), 2500, pct / 100.0);
                }
                if (!online && pct <= 20 && !lowWarned)
                {
                    lowWarned = true;
                    ShowToast(ToastKind.Battery, "\uE850", "Low battery", pct + "% remaining", Color.FromRgb(0xFF, 0x45, 0x3A), 6000, pct / 100.0);
                }
                if (online || pct > 25) lowWarned = false;
            }
            catch { }
        }

        // ---- game mode: island hides, alerts are dropped, polling stops ----
        async Task CheckGameAsync()
        {
            try { CheckBattery(); } catch { }
            bool g = false;
            try { g = sys.GameActive(); } catch { g = false; }
            if (g == gameMode) return;
            gameMode = g;
            if (tray != null) tray.Text = g ? "Ormyn (game mode)" : "Ormyn";
            if (g)
            {
                toastActive = false; hovered = false;
                notifTimer.Stop();
                Refresh();
            }
            else
            {
                if (notif.Allowed) { await notif.ResyncAsync(); notifTimer.Start(); } // skip what arrived during the game
                Refresh();
            }
        }
    }
}
