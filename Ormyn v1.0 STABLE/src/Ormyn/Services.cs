using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using Windows.Media.Control;
using Windows.Storage.Streams;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;
using WF = System.Windows.Forms;

namespace Ormyn
{
    // ------------------------------------------------------------------
    //  Media: reads the Windows system media session (Spotify, YouTube
    //  Music in any browser, desktop players...) - no login required.
    // ------------------------------------------------------------------
    public sealed class MediaService
    {
        public static readonly Color DefaultAccent = Color.FromRgb(0xFF, 0xC8, 0x3D);

        GlobalSystemMediaTransportControlsSessionManager mgr;
        GlobalSystemMediaTransportControlsSession cur;
        readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        string lastArtKey = "", artFor = "";
        int artTries;

        public event Action Changed;
        public string Title = "", Artist = "";
        public bool Playing, HasMedia;
        public BitmapImage Art;
        public Color Accent = DefaultAccent;
        public TimeSpan Duration, BasePos;
        public DateTimeOffset BaseStamp;

        public TimeSpan CurrentPosition
        {
            get
            {
                var p = BasePos;
                if (Playing) p += DateTimeOffset.UtcNow - BaseStamp;
                if (p > Duration) p = Duration;
                return p < TimeSpan.Zero ? TimeSpan.Zero : p;
            }
        }

        // ---- source filter: Spotify + YouTube Music only --------------------------------
        static bool IsMusicApp(string id) =>
            id.Contains("spotify") || id.Contains("youtubemusic") || id.Contains("youtube music") ||
            id.Contains("cinhimbnkkaeohfgghhklpknlkffjgod"); // YouTube Music installed as a Chrome app

        static readonly string[] Browsers = { "chrome", "msedge", "edge", "firefox", "308046b0af4a39cb", "brave", "opera", "vivaldi" };
        static bool IsBrowser(string id)
        {
            foreach (var b in Browsers) if (id.Contains(b)) return true;
            return false;
        }

        List<GlobalSystemMediaTransportControlsSession> all = new List<GlobalSystemMediaTransportControlsSession>();
        string lastSig = "";

        public async Task InitAsync()
        {
            mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            mgr.SessionsChanged += (s, e) => Rehook();
            mgr.CurrentSessionChanged += (s, e) => Rehook();
            Rehook();
        }

        void Rehook()
        {
            foreach (var s in all)
            {
                s.MediaPropertiesChanged -= OnProps;
                s.PlaybackInfoChanged -= OnPlay;
                s.TimelinePropertiesChanged -= OnTimeline;
            }
            all = mgr.GetSessions().ToList();
            foreach (var s in all)
            {
                s.MediaPropertiesChanged += OnProps;
                s.PlaybackInfoChanged += OnPlay;
                s.TimelinePropertiesChanged += OnTimeline;
            }
            _ = RefreshAsync(true);
        }

        void OnProps(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs a) { _ = RefreshAsync(true); }
        void OnPlay(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs a) { _ = RefreshAsync(true); }
        void OnTimeline(GlobalSystemMediaTransportControlsSession s, TimelinePropertiesChangedEventArgs a)
        {
            if (cur != null && s.SourceAppUserModelId == cur.SourceAppUserModelId) _ = RefreshAsync(false);
        }

        // Choose the session to show: a playing Spotify/YouTube Music one, else the most recent paused one.
        // Browser tabs only count when they report an album (YouTube Music does, ordinary videos don't).
        async Task<(GlobalSystemMediaTransportControlsSession, GlobalSystemMediaTransportControlsSessionMediaProperties)> PickAsync()
        {
            GlobalSystemMediaTransportControlsSession bestS = null;
            GlobalSystemMediaTransportControlsSessionMediaProperties bestP = null;
            bool bestPlaying = false;
            string curId = mgr.GetCurrentSession()?.SourceAppUserModelId;
            foreach (var s in all)
            {
                string id = (s.SourceAppUserModelId ?? "").ToLowerInvariant();
                bool known = IsMusicApp(id);
                if (!known && !IsBrowser(id)) continue;
                GlobalSystemMediaTransportControlsSessionMediaProperties p;
                try { p = await s.TryGetMediaPropertiesAsync(); } catch { continue; }
                if (!known && string.IsNullOrWhiteSpace(p.AlbumTitle)) continue;
                bool playing = s.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                bool better = bestS == null || (playing && !bestPlaying) || (playing == bestPlaying && s.SourceAppUserModelId == curId);
                if (better) { bestS = s; bestP = p; bestPlaying = playing; }
            }
            return (bestS, bestP);
        }

        async Task RefreshAsync(bool notify)
        {
            await gate.WaitAsync();
            try
            {
                var (s, p) = await PickAsync();
                cur = s;
                if (s == null)
                {
                    HasMedia = Playing = false; Title = Artist = ""; Art = null; lastArtKey = ""; artFor = "";
                }
                else
                {
                    Title = p.Title ?? ""; Artist = p.Artist ?? "";
                    string key = Title + "|" + Artist + "|" + p.AlbumTitle;
                    if (key != lastArtKey)
                    {
                        lastArtKey = key;
                        artTries = 0;
                        Art = null;
                        Accent = DefaultAccent;
                        artFor = "";
                    }
                    if (artFor != key)
                    {
                        if (artTries < 6)
                        {
                            artTries++;
                            var (img, col) = await LoadArt(p.Thumbnail);
                            if (img != null) { Art = img; Accent = col; artFor = key; }
                            else _ = Task.Delay(1000).ContinueWith(t => RefreshAsync(true)); // Spotify often sends the cover late
                        }
                        else { Art = null; Accent = DefaultAccent; }
                    }
                    Playing = s.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                    var tl = s.GetTimelineProperties();
                    Duration = tl.EndTime - tl.StartTime;
                    BasePos = tl.Position - tl.StartTime;
                    BaseStamp = tl.LastUpdatedTime;
                    HasMedia = !string.IsNullOrEmpty(Title);
                }
            }
            catch { }
            finally { gate.Release(); }

            // only wake the UI when something visible actually changed
            string sig = (cur?.SourceAppUserModelId ?? "") + "|" + Title + "|" + Artist + "|" + Playing + "|" + HasMedia + "|" + (Art != null);
            bool changed = sig != lastSig;
            lastSig = sig;
            if (notify && changed) Changed?.Invoke();
        }

        static async Task<(BitmapImage, Color)> LoadArt(IRandomAccessStreamReference r)
        {
            try
            {
                if (r == null) return (null, DefaultAccent);
                using var rs = await r.OpenReadAsync();
                var ms = new MemoryStream();
                using (var s = rs.AsStreamForRead()) await s.CopyToAsync(ms);
                var art = Decode(ms, 160);
                var small = Decode(ms, 24);
                return (art, Dominant(small));
            }
            catch { return (null, DefaultAccent); }
        }

        static BitmapImage Decode(MemoryStream ms, int width)
        {
            ms.Position = 0;
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.DecodePixelWidth = width;
            b.StreamSource = ms;
            b.EndInit();
            b.Freeze();
            return b;
        }

        // Saturation-weighted average colour, brightened so the bloom reads on black.
        static Color Dominant(BitmapSource bmp)
        {
            var f = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
            int w = f.PixelWidth, h = f.PixelHeight, stride = w * 4;
            var px = new byte[stride * h];
            f.CopyPixels(px, stride, 0);
            double r = 0, g = 0, b = 0, ws = 0;
            for (int i = 0; i + 3 < px.Length; i += 4)
            {
                double B = px[i], G = px[i + 1], R = px[i + 2];
                double mx = Math.Max(R, Math.Max(G, B)), mn = Math.Min(R, Math.Min(G, B));
                double sat = (mx - mn) / (mx + 1);
                double wt = 0.02 + sat * sat * (mx / 255.0);
                r += R * wt; g += G * wt; b += B * wt; ws += wt;
            }
            if (ws <= 0) return DefaultAccent;
            r /= ws; g /= ws; b /= ws;
            double m = Math.Max(r, Math.Max(g, b));
            if (m < 8) return DefaultAccent;
            double k = 235 / m;
            return Color.FromRgb((byte)Math.Min(255, r * k), (byte)Math.Min(255, g * k), (byte)Math.Min(255, b * k));
        }

        public void PlayPause()
        {
            GlobalSystemMediaTransportControlsSession s;
            lock (gate) { s = cur; }
            if (s != null) _ = s.TryTogglePlayPauseAsync();
        }
        public void Next()
        {
            GlobalSystemMediaTransportControlsSession s;
            lock (gate) { s = cur; }
            if (s != null) _ = s.TrySkipNextAsync();
        }
        public void Prev()
        {
            GlobalSystemMediaTransportControlsSession s;
            lock (gate) { s = cur; }
            if (s != null) _ = s.TrySkipPreviousAsync();
        }
        public void Seek(double frac)
        {
            GlobalSystemMediaTransportControlsSession s;
            TimeSpan dur;
            lock (gate) { s = cur; dur = Duration; }
            if (s == null || dur <= TimeSpan.Zero) return;
            frac = Math.Clamp(frac, 0, 1);
            _ = s.TryChangePlaybackPositionAsync((long)(dur.Ticks * frac));
            lock (gate)
            {
                BasePos = TimeSpan.FromTicks((long)(dur.Ticks * frac));
                BaseStamp = DateTimeOffset.UtcNow;
            }
        }

        public void Dispose()
        {
            try
            {
                mgr = null;
            }
            catch { }
        }
    }

    public sealed class AppAudio
    {
        public string Key, Name;
        public BitmapSource Icon;
        public float Volume;
        public bool Muted;
    }

    // ------------------------------------------------------------------
    //  System: volume, brightness, battery, CPU/RAM/network, game detection
    // ------------------------------------------------------------------
    public sealed class SystemService : IDisposable
    {
        // ---- audio (event driven, follows default output device) ----
        MMDeviceEnumerator enumerator;
        MMDevice device;
        DevNotify notify;
        DateTime ignoreUntil;
        float lastVol = -1; bool lastMute;
        readonly object audioLock = new object();
        public event Action<float, bool> VolumeChanged;
        public event Action<int> BrightnessChanged;
        bool disposed;

        public void StartAudio()
        {
            try
            {
                enumerator = new MMDeviceEnumerator();
                notify = new DevNotify(AttachAudio);
                enumerator.RegisterEndpointNotificationCallback(notify);
                AttachAudio();
            }
            catch { }
        }

        void AttachAudio()
        {
            lock (audioLock)
            {
                try
                {
                    if (device != null) { device.AudioEndpointVolume.OnVolumeNotification -= OnVol; device.Dispose(); }
                    device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    ignoreUntil = DateTime.UtcNow.AddMilliseconds(800);
                    lastVol = device.AudioEndpointVolume.MasterVolumeLevelScalar;
                    lastMute = device.AudioEndpointVolume.Mute;
                    device.AudioEndpointVolume.OnVolumeNotification += OnVol;
                }
                catch { }
            }
        }

        void OnVol(AudioVolumeNotificationData d)
        {
            if (DateTime.UtcNow < ignoreUntil) return;
            if (Math.Abs(d.MasterVolume - lastVol) < 0.001f && d.Muted == lastMute) return;
            lastVol = d.MasterVolume; lastMute = d.Muted;
            VolumeChanged?.Invoke(d.MasterVolume, d.Muted);
        }

        sealed class DevNotify : IMMNotificationClient
        {
            readonly Action onDefault;
            public DevNotify(Action a) { onDefault = a; }
            public void OnDefaultDeviceChanged(DataFlow flow, Role role, string id)
            {
                if (flow == DataFlow.Render && role == Role.Multimedia)
                    Task.Run(async () => { await Task.Delay(300); onDefault(); });
            }
            public void OnDeviceAdded(string id) { }
            public void OnDeviceRemoved(string id) { }
            public void OnDeviceStateChanged(string id, DeviceState state) { }
            public void OnPropertyValueChanged(string id, PropertyKey key) { }
        }

        // ---- microphone + per-app audio sessions (Audio tab) ----
        MMDevice Dev(DataFlow flow, Role role)
        {
            try { return enumerator?.GetDefaultAudioEndpoint(flow, role); } catch { return null; }
        }

        public (bool ok, bool muted, float vol) GetMic()
        {
            using var d = Dev(DataFlow.Capture, Role.Communications) ?? Dev(DataFlow.Capture, Role.Multimedia);
            if (d == null) return (false, false, 0);
            try { var e = d.AudioEndpointVolume; return (true, e.Mute, e.MasterVolumeLevelScalar); }
            catch { return (false, false, 0); }
        }

        public void SetMicMute(bool mute)
        {
            using var d = Dev(DataFlow.Capture, Role.Communications) ?? Dev(DataFlow.Capture, Role.Multimedia);
            try { if (d != null) d.AudioEndpointVolume.Mute = mute; } catch { }
        }

        public void SetMicVol(float v)
        {
            using var d = Dev(DataFlow.Capture, Role.Communications) ?? Dev(DataFlow.Capture, Role.Multimedia);
            try { if (d != null) d.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(v, 0f, 1f); } catch { }
        }

        readonly Dictionary<int, AppAudio> procCache = new Dictionary<int, AppAudio>();

        AppAudio ProcInfo(int pid)
        {
            if (procCache.TryGetValue(pid, out var cached)) return cached;
            try
            {
                using var p = Process.GetProcessById(pid);
                string key = p.ProcessName.ToLowerInvariant(), name = p.ProcessName;
                BitmapSource icon = null;
                try
                {
                    string path = p.MainModule?.FileName;
                    if (path != null)
                    {
                        var fd = FileVersionInfo.GetVersionInfo(path).FileDescription;
                        if (!string.IsNullOrWhiteSpace(fd)) name = fd;
                        using var ic = System.Drawing.Icon.ExtractAssociatedIcon(path);
                        if (ic != null)
                        {
                            icon = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                                ic.Handle, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(32, 32));
                            icon.Freeze();
                        }
                    }
                }
                catch { }
                var info = new AppAudio { Key = key, Name = name, Icon = icon };
                if (procCache.Count >= 32) procCache.Clear();
                procCache[pid] = info;
                return info;
            }
            catch { return null; }
        }

        void EachSession(Action<AudioSessionControl, int> act)
        {
            using var d = Dev(DataFlow.Render, Role.Multimedia);
            if (d == null) return;
            try
            {
                var sm = d.AudioSessionManager;
                sm.RefreshSessions();
                var ss = sm.Sessions;
                for (int i = 0; i < ss.Count; i++)
                {
                    var s = ss[i];
                    try { act(s, (int)s.GetProcessID); } catch { } finally { s.Dispose(); }
                }
            }
            catch { }
        }

        /// <summary>Apps that currently have an open (active) audio stream, grouped by program.</summary>
        public List<AppAudio> GetApps()
        {
            var map = new Dictionary<string, AppAudio>();
            EachSession((s, pid) =>
            {
                if (s.IsSystemSoundsSession || s.State != AudioSessionState.AudioSessionStateActive) return;
                var info = ProcInfo(pid);
                if (info == null) return;
                var vol = s.SimpleAudioVolume;
                if (!map.TryGetValue(info.Key, out var a))
                {
                    a = new AppAudio { Key = info.Key, Name = info.Name, Icon = info.Icon, Volume = 0, Muted = true };
                    map[info.Key] = a;
                }
                a.Volume = Math.Max(a.Volume, vol.Volume);
                a.Muted = a.Muted && vol.Mute;
            });
            return map.Values.OrderBy(a => a.Name).ToList();
        }

        public void SetAppMute(string key, bool mute)
        {
            EachSession((s, pid) => { if (ProcInfo(pid)?.Key == key) s.SimpleAudioVolume.Mute = mute; });
        }

        public void SetAppVol(string key, float v)
        {
            v = Math.Clamp(v, 0f, 1f);
            EachSession((s, pid) => { if (ProcInfo(pid)?.Key == key) s.SimpleAudioVolume.Volume = v; });
        }

        // ---- brightness (laptop panels, via WMI event) ----
        ManagementEventWatcher watcher;
        public void StartBrightness()
        {
            try
            {
                var w = new ManagementEventWatcher(new ManagementScope(@"root\wmi"),
                    new WqlEventQuery("SELECT * FROM WmiMonitorBrightnessEvent"));
                w.EventArrived += (s, e) =>
                {
                    try { BrightnessChanged?.Invoke(Convert.ToInt32(e.NewEvent["Brightness"])); } catch { }
                };
                w.Start();
                watcher = w;
            }
            catch { }
        }

        // ---- battery ----
        public (int pct, bool charging, bool has) Battery()
        {
            var p = WF.SystemInformation.PowerStatus;
            bool has = (p.BatteryChargeStatus & WF.BatteryChargeStatus.NoSystemBattery) == 0;
            return ((int)Math.Round(p.BatteryLifePercent * 100), p.PowerLineStatus == WF.PowerLineStatus.Online, has);
        }

        // ---- CPU / RAM / network (only polled while the System tab is open) ----
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [StructLayout(LayoutKind.Sequential)]
        struct MEMSTATUS
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMSTATUS m);

        long pi, pk, pu;
        public double Cpu()
        {
            if (!GetSystemTimes(out long i, out long k, out long u)) return 0;
            long di = i - pi, dk = k - pk, du = u - pu;
            pi = i; pk = k; pu = u;
            long tot = dk + du;
            return tot <= 0 ? 0 : (tot - di) * 100.0 / tot;
        }

        public int Ram()
        {
            var m = new MEMSTATUS { dwLength = (uint)Marshal.SizeOf<MEMSTATUS>() };
            GlobalMemoryStatusEx(ref m);
            return (int)m.dwMemoryLoad;
        }

        long lastRx, lastTx; DateTime lastNet;
        public (double down, double up) Net()
        {
            long rx = 0, tx = 0;
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up) continue;
                if (n.NetworkInterfaceType == NetworkInterfaceType.Loopback || n.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                try { var s = n.GetIPv4Statistics(); rx += s.BytesReceived; tx += s.BytesSent; } catch { }
            }
            var now = DateTime.UtcNow;
            double dt = (now - lastNet).TotalSeconds;
            (double, double) r = (lastNet == default || dt <= 0) ? (0, 0) : (Math.Max(0, (rx - lastRx) / dt), Math.Max(0, (tx - lastTx) / dt));
            lastRx = rx; lastTx = tx; lastNet = now;
            return r;
        }

        // ---- game detection (drives automatic Do Not Disturb) ----
        [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

        static readonly HashSet<string> NotGames = new HashSet<string>
        {
            "explorer","shellexperiencehost","searchhost","applicationframehost","dynamicisland","buddy","natalya","ormyn","chrome","msedge","firefox",
            "brave","opera","vivaldi","vlc","mpv","potplayermini64","wmplayer","powerpnt","code","devenv","spotify"
        };
        readonly HashSet<string> userGames = new HashSet<string>();
        DateTime gamesStamp;
        public readonly string GamesFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ormyn", "games.txt");

        void LoadGames()
        {
            try
            {
                if (!File.Exists(GamesFile))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(GamesFile));
                    string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                    string oldFile = new[] { "Buddy", "DynamicIsland", "Natalya" }.Select(n => Path.Combine(appData, n, "games.txt")).FirstOrDefault(File.Exists);
                    if (oldFile != null) File.Copy(oldFile, GamesFile); // keep the games list from an older version
                    else
                    File.WriteAllText(GamesFile, "# One process name per line (no .exe) that should always trigger Do Not Disturb.\n# valorant\n# eldenring\n");
                }
                var t = File.GetLastWriteTimeUtc(GamesFile);
                if (t == gamesStamp) return;
                gamesStamp = t;
                userGames.Clear();
                foreach (var line in File.ReadAllLines(GamesFile))
                {
                    var s = line.Trim().ToLowerInvariant();
                    if (s.Length == 0 || s[0] == '#') continue;
                    if (s.EndsWith(".exe")) s = s.Substring(0, s.Length - 4);
                    userGames.Add(s);
                }
            }
            catch { }
        }

        public bool GameActive()
        {
            try
            {
                LoadGames();
                // Exclusive fullscreen Direct3D, or presentation mode
                if (SHQueryUserNotificationState(out int st) == 0 && (st == 3 || st == 4)) return true;

                var h = GetForegroundWindow();
                if (h == IntPtr.Zero) return false;
                GetWindowThreadProcessId(h, out uint pid);
                string name;
                using (var p = Process.GetProcessById((int)pid)) name = p.ProcessName.ToLowerInvariant();
                if (userGames.Contains(name)) return true;
                if (NotGames.Contains(name)) return false;

                // Borderless-fullscreen games: window covers the whole monitor and has no title bar
                if (!GetWindowRect(h, out RECT r)) return false;
                var scr = WF.Screen.FromHandle(h).Bounds;
                bool full = r.Left <= scr.Left && r.Top <= scr.Top && r.Right >= scr.Right && r.Bottom >= scr.Bottom;
                if (!full) return false;
                return (GetWindowLong(h, -16) & 0x00C00000) == 0; // WS_CAPTION
            }
            catch { return false; }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try
            {
                if (device != null)
                {
                    try { device.AudioEndpointVolume.OnVolumeNotification -= OnVol; } catch { }
                    try { device.Dispose(); } catch { }
                    device = null;
                }
                if (enumerator != null && notify != null)
                {
                    try { enumerator.UnregisterEndpointNotificationCallback(notify); } catch { }
                }
                if (watcher != null)
                {
                    try { watcher.Stop(); watcher.Dispose(); } catch { }
                    watcher = null;
                }
                if (enumerator != null)
                {
                    try { enumerator.Dispose(); } catch { }
                    enumerator = null;
                }
            }
            catch { }
        }
    }

    // Listens for Windows Plug-and-Play arrival/removal events; it does not poll while idle.
    public sealed class DeviceConnectionWatcher : IDisposable
    {
        sealed class DeviceEntry
        {
            public string Id, Name, Class;
        }

        readonly object sync = new object();
        Dictionary<string, DeviceEntry> present = new Dictionary<string, DeviceEntry>(StringComparer.OrdinalIgnoreCase);
        ManagementEventWatcher watcher;
        int scanPending;
        volatile bool disposed;

        public event Action<string, string, string> Connected; // kind, display name, glyph

        public Task StartAsync()
        {
            return Task.Run(() =>
            {
                try
                {
                    present = ReadPresentDevices();
                    if (disposed) return;
                    var w = new ManagementEventWatcher(new ManagementScope(@"root\CIMV2"),
                        new WqlEventQuery("SELECT * FROM Win32_DeviceChangeEvent WHERE EventType = 2 OR EventType = 3"));
                    w.EventArrived += OnDeviceChange;
                    if (disposed) { w.Dispose(); return; }
                    lock (sync) { watcher = w; }
                    w.Start();
                }
                catch { Dispose(); }
            });
        }

        void OnDeviceChange(object sender, EventArrivedEventArgs e)
        {
            if (disposed || Interlocked.Exchange(ref scanPending, 1) != 0) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(650).ConfigureAwait(false); // coalesce the several PnP events for one physical device
                    var next = ReadPresentDevices();
                    List<DeviceEntry> added;
                    lock (sync)
                    {
                        added = next.Where(pair => !present.ContainsKey(pair.Key)).Select(pair => pair.Value).ToList();
                        present = next;
                    }
                    if (disposed) return;
                    var bluetooth = added.FirstOrDefault(IsBluetooth);
                    if (bluetooth != null)
                    {
                        string name = CleanDeviceName(bluetooth.Name, "Bluetooth device");
                        string lower = name.ToLowerInvariant();
                        bool controller = new[] { "controller", "gamepad", "game pad", "xbox", "dualsense", "dualshock", "joy-con", "pro controller" }.Any(lower.Contains);
                        bool headphones = new[] { "headphone", "headset", "earbud", "airpod", "buds", "wh-", "wf-", "soundcore", "quietcomfort" }.Any(lower.Contains);
                        Connected?.Invoke(controller ? "Controller" : headphones ? "Headphones" : "Bluetooth device",
                            name, controller ? "\uE7FC" : headphones ? "\uE7F6" : "\uE702");
                    }
                    else
                    {
                        var usb = added.FirstOrDefault(IsUsb);
                        if (usb != null) Connected?.Invoke("USB device", CleanDeviceName(usb.Name, "USB device"), "\uE88E");
                    }
                }
                catch { }
                finally { Interlocked.Exchange(ref scanPending, 0); }
            });
        }

        static bool IsBluetooth(KeyValuePair<string, DeviceEntry> item) => IsBluetooth(item.Value);
        static bool IsBluetooth(DeviceEntry d) =>
            d.Id.StartsWith("BTH", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(d.Class, "Bluetooth", StringComparison.OrdinalIgnoreCase);

        static bool IsUsb(DeviceEntry d) =>
            (d.Id.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase) ||
             d.Id.StartsWith("USBSTOR\\", StringComparison.OrdinalIgnoreCase)) && !IsBluetooth(d);

        static string CleanDeviceName(string name, string fallback)
        {
            if (string.IsNullOrWhiteSpace(name)) return fallback;
            name = name.Trim();
            return name.Length > 64 ? name.Substring(0, 64) : name;
        }

        static Dictionary<string, DeviceEntry> ReadPresentDevices()
        {
            var devices = new Dictionary<string, DeviceEntry>(StringComparer.OrdinalIgnoreCase);
            using var searcher = new ManagementObjectSearcher("SELECT Name, PNPDeviceID, PNPClass, Present FROM Win32_PnPEntity");
            using var results = searcher.Get();
            foreach (ManagementObject item in results)
            {
                using (item)
                {
                    try
                    {
                        if (item["Present"] is bool isPresent && !isPresent) continue;
                        string id = item["PNPDeviceID"]?.ToString();
                        if (string.IsNullOrWhiteSpace(id)) continue;
                        devices[id] = new DeviceEntry
                        {
                            Id = id,
                            Name = item["Name"]?.ToString() ?? "",
                            Class = item["PNPClass"]?.ToString() ?? ""
                        };
                    }
                    catch { }
                }
            }
            return devices;
        }

        public void Dispose()
        {
            disposed = true;
            try
            {
                ManagementEventWatcher w;
                lock (sync) { w = watcher; watcher = null; }
                if (w != null) { w.EventArrived -= OnDeviceChange; w.Stop(); w.Dispose(); }
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------
    //  Notifications & calls: polls the Windows notification list
    //  (needs Settings > Privacy & security > Notifications access).
    // ------------------------------------------------------------------
    public sealed class NotificationService
    {
        UserNotificationListener listener;
        readonly HashSet<uint> seen = new HashSet<uint>();
        public bool Allowed;
        public event Action<string, string, string, bool, BitmapSource, string> Received; // app, title, body, isCall, appIcon, appId
        public bool DismissOriginals = true; // remove Windows' own pop-up so only the island shows
        readonly Dictionary<string, BitmapSource> icons = new Dictionary<string, BitmapSource>();

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ShellFileInfo
        {
            public IntPtr Icon;
            public int IconIndex;
            public uint Attributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHParseDisplayName(string name, IntPtr bindContext, out IntPtr itemIdList, uint attributes, out uint attributesOut);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SHGetFileInfo(IntPtr path, uint attributes, ref ShellFileInfo info, uint size, uint flags);
        [DllImport("shell32.dll", EntryPoint = "SHGetFileInfoW", CharSet = CharSet.Unicode)]
        static extern IntPtr SHGetFileInfoPath(string path, uint attributes, ref ShellFileInfo info, uint size, uint flags);
        [DllImport("user32.dll", EntryPoint = "DestroyIcon")]
        static extern bool DestroyIcon(IntPtr icon);

        static BitmapSource ShellAppIcon(string appUserModelId)
        {
            IntPtr itemIdList = IntPtr.Zero;
            IntPtr icon = IntPtr.Zero;
            try
            {
                if (string.IsNullOrWhiteSpace(appUserModelId)) return null;
                if (SHParseDisplayName("shell:AppsFolder\\" + appUserModelId, IntPtr.Zero, out itemIdList, 0, out _) != 0 || itemIdList == IntPtr.Zero)
                    return null;
                var info = new ShellFileInfo();
                const uint ShgfiIcon = 0x00000100, ShgfiPidl = 0x00000008;
                SHGetFileInfo(itemIdList, 0, ref info, (uint)Marshal.SizeOf<ShellFileInfo>(), ShgfiIcon | ShgfiPidl);
                icon = info.Icon;
                if (icon == IntPtr.Zero) return null;
                var image = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty,
                    BitmapSizeOptions.FromWidthAndHeight(64, 64));
                image.Freeze();
                return image;
            }
            catch { return null; }
            finally
            {
                if (icon != IntPtr.Zero) { try { DestroyIcon(icon); } catch { } }
                if (itemIdList != IntPtr.Zero) { try { Marshal.FreeCoTaskMem(itemIdList); } catch { } }
            }
        }

        public static BitmapSource FileIcon(string path)
        {
            IntPtr icon = IntPtr.Zero;
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
                var info = new ShellFileInfo();
                SHGetFileInfoPath(path, 0, ref info, (uint)Marshal.SizeOf<ShellFileInfo>(), 0x00000100);
                icon = info.Icon;
                if (icon == IntPtr.Zero) return null;
                var image = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty,
                    BitmapSizeOptions.FromWidthAndHeight(48, 48));
                image.Freeze();
                return image;
            }
            catch { return null; }
            finally
            {
                if (icon != IntPtr.Zero) { try { DestroyIcon(icon); } catch { } }
            }
        }

        static BitmapSource AppBadge(string appName)
        {
            string name = string.IsNullOrWhiteSpace(appName) ? "App" : appName.Trim();
            char first = name.FirstOrDefault(char.IsLetterOrDigit);
            string initial = first == '\0' ? "?" : char.ToUpperInvariant(first).ToString();
            int hash = name.GetHashCode();
            var background = new SolidColorBrush(Color.FromRgb((byte)(60 + (hash & 0x3F)),
                (byte)(74 + ((hash >> 6) & 0x3F)), (byte)(96 + ((hash >> 12) & 0x3F))));
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRoundedRectangle(background, null, new Rect(0, 0, 64, 64), 15, 15);
                var text = new FormattedText(initial, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI Semibold"), 34, Brushes.White, 1.0);
                dc.DrawText(text, new Point((64 - text.Width) / 2, (64 - text.Height) / 2));
            }
            var bitmap = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return bitmap;
        }

        // App logos usually have transparent padding; crop to the visible part so the logo fills the badge.
        static BitmapSource TrimTransparent(BitmapSource src)
        {
            var f = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            int w = f.PixelWidth, h = f.PixelHeight, stride = w * 4;
            var px = new byte[stride * h];
            f.CopyPixels(px, stride, 0);
            int minX = w, minY = h, maxX = -1, maxY = -1;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    if (px[y * stride + x * 4 + 3] > 24)
                    {
                        if (x < minX) minX = x; if (x > maxX) maxX = x;
                        if (y < minY) minY = y; if (y > maxY) maxY = y;
                    }
            if (maxX < 0) return src;
            int side = Math.Max(maxX - minX + 1, maxY - minY + 1);
            int cx = (minX + maxX + 1) / 2, cy = (minY + maxY + 1) / 2;
            int x0 = Math.Clamp(cx - side / 2, 0, Math.Max(0, w - side));
            int y0 = Math.Clamp(cy - side / 2, 0, Math.Max(0, h - side));
            int sw = Math.Min(side, w - x0), sh = Math.Min(side, h - y0);
            var c = new CroppedBitmap(f, new System.Windows.Int32Rect(x0, y0, sw, sh));
            c.Freeze();
            return c;
        }

        async Task<BitmapSource> IconAsync(UserNotification n)
        {
            string id = "", appName = "App";
            try { id = n.AppInfo?.AppUserModelId ?? ""; } catch { }
            try { appName = n.AppInfo?.DisplayInfo?.DisplayName ?? "App"; } catch { }
            if (icons.TryGetValue(id, out var cached)) return cached;

            BitmapSource logo = null;
            try
            {
                var r = n.AppInfo.DisplayInfo.GetLogo(new Windows.Foundation.Size(128, 128));
                if (r != null)
                {
                    using var rs = await r.OpenReadAsync();
                    var ms = new MemoryStream();
                    using (var s = rs.AsStreamForRead()) await s.CopyToAsync(ms);
                    ms.Position = 0;
                    var b = new BitmapImage();
                    b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.DecodePixelWidth = 64; b.StreamSource = ms; b.EndInit(); b.Freeze();
                    logo = TrimTransparent(b);
                }
            }
            catch { }

            logo ??= AppBadge(appName);
            if (!string.IsNullOrEmpty(id))
            {
                if (icons.Count >= 24) icons.Clear();
                icons[id] = logo;
            }
            return logo;
        }

        static readonly string[] CallWords =
            { "incoming call", "is calling", "calling you", "video call", "voice call", "missed call" };

        public async Task InitAsync()
        {
            try
            {
                listener = UserNotificationListener.Current;
                var st = await listener.RequestAccessAsync();
                Allowed = st == UserNotificationListenerAccessStatus.Allowed;
                if (Allowed) await ResyncAsync();
            }
            catch { Allowed = false; }
        }

        // Mark everything currently in Action Center as already seen
        public async Task ResyncAsync()
        {
            try
            {
                seen.Clear();
                foreach (var n in await listener.GetNotificationsAsync(NotificationKinds.Toast)) seen.Add(n.Id);
            }
            catch { }
        }

        public async Task PollAsync()
        {
            if (!Allowed) return;
            try
            {
                var list = await listener.GetNotificationsAsync(NotificationKinds.Toast);
                var current = new HashSet<uint>();
                foreach (var n in list)
                {
                    current.Add(n.Id);
                    if (!seen.Add(n.Id)) continue;

                    string app = "", title = "", body = "";
                    try { app = n.AppInfo?.DisplayInfo?.DisplayName ?? ""; } catch { }
                    try
                    {
                        var b = n.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric);
                        if (b != null)
                        {
                            var t = b.GetTextElements();
                            if (t.Count > 0) title = t[0].Text;
                            if (t.Count > 1) body = string.Join(" ", t.Skip(1).Select(x => x.Text));
                        }
                    }
                    catch { }

                    string all = (title + " " + body).ToLowerInvariant();
                    bool call = CallWords.Any(w => all.Contains(w));
                    // dismiss Windows' own banner first (fast), then fetch the app icon
                    if (DismissOriginals) { try { listener.RemoveNotification(n.Id); } catch { } }
                    var icon = await IconAsync(n);
                    string aumid = "";
                    try { aumid = n.AppInfo?.AppUserModelId ?? ""; } catch { }
                    Received?.Invoke(app, title, body, call, icon, aumid);
                }
                seen.RemoveWhere(id => !current.Contains(id));
            }
            catch { }
        }

        public void Dispose()
        {
            try
            {
                listener = null;
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------
    //  Timer / stopwatch / pomodoro
    // ------------------------------------------------------------------
    public enum TMode { Pomodoro, Timer, Stopwatch }

    public sealed class IslandTimer
    {
        const int FocusMin = 25, BreakMin = 5;
        public TMode Mode = TMode.Pomodoro;
        public bool Running, OnBreak;
        public int TimerMinutes = 10;
        TimeSpan baseVal = TimeSpan.FromMinutes(FocusMin);
        DateTime startedAt;
        public event Action<string> Finished;

        public TimeSpan Display
        {
            get
            {
                if (!Running) return baseVal;
                var d = DateTime.UtcNow - startedAt;
                if (Mode == TMode.Stopwatch) return baseVal + d;
                var r = baseVal - d;
                return r < TimeSpan.Zero ? TimeSpan.Zero : r;
            }
        }

        public string Label => Mode == TMode.Pomodoro ? (OnBreak ? "Pomodoro · Break" : "Pomodoro · Focus")
                             : Mode == TMode.Timer ? "Timer" : "Stopwatch";

        public void Toggle()
        {
            if (Running) { baseVal = Display; Running = false; return; }
            if (Mode != TMode.Stopwatch && baseVal <= TimeSpan.Zero) Reset();
            startedAt = DateTime.UtcNow; Running = true;
        }

        public void Reset()
        {
            Running = false;
            baseVal = Mode == TMode.Stopwatch ? TimeSpan.Zero
                    : Mode == TMode.Timer ? TimeSpan.FromMinutes(TimerMinutes)
                    : TimeSpan.FromMinutes(OnBreak ? BreakMin : FocusMin);
        }

        public void NextMode() { Mode = (TMode)(((int)Mode + 1) % 3); OnBreak = false; Reset(); }

        public void Adjust(int minutes)
        {
            if (Mode != TMode.Timer || Running) return;
            TimerMinutes = Math.Clamp(TimerMinutes + minutes, 1, 180);
            Reset();
        }

        public void Tick()
        {
            if (!Running || Mode == TMode.Stopwatch || Display > TimeSpan.Zero) return;
            if (Mode == TMode.Pomodoro)
            {
                OnBreak = !OnBreak; Reset(); Toggle();
                Finished?.Invoke(OnBreak ? "Focus done · take 5 minutes" : "Break over · back to focus");
            }
            else
            {
                Reset();
                Finished?.Invoke("Time is up");
            }
        }
    }
}
