using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Web.Script.Serialization;

namespace AntDisplay
{
    public class DisplayConfig
    {
        public string Id = "display-1";
        public string Name = "Display 1";
        public string Driver = "WchWinUsb";
        public string DevicePath = "";
        public string ProfileId = "turzx-28sq-wch";

        public int PanelWidth = 320;
        public int PanelHeight = 320;
        public string WireFormat = "Bgr24";
        public int WriteBlockSize = 4096;
        public int InterBlockDelayMs = 0;
        public bool SendPreFrameReset = false;
        public bool SendPostFrameReset = false;
        public bool SendPre0x70 = false;
        public bool ReadAckAfterFrame = true;
        public bool ResetOnAck60 = true;
        public bool VerticalFlip = false;
        public int JpegQuality = 90;

        public byte Brightness = 180;
        public int TargetFps = 10;
        public int AutoRefreshMinutes = 30;
        public bool Enabled = true;

        public string Mode = "SystemDashboard";
        public int RotationDegrees = 0;
        public string ScaleMode = "FillCrop";
        public bool ShowCursor = true;

        public int CaptureX = 100;
        public int CaptureY = 100;
        public int CaptureW = 480;
        public int CaptureH = 480;
        public int MonitorIndex = 0;

        public string CustomMessage = "ADDONCASESCREENS\nACS\n{TIME}\nGPU {GPU_TEMP} | CPU {CPU}";
        public float CustomFontSize = 22f;
        public string ImagePath = "";

        public string HudStyle = "CyberSlant";
        public string HudBgPath = "";
        public int HudOpacityPercent = 78;
        public bool CosmicBg = true;
        public bool TextShadow = true;
        public string SlotPrimary = "GpuTemp";
        public string Slot1 = "CpuTemp";
        public string Slot2 = "CpuLoad";
        public string Slot3 = "GpuLoad";
        public string Slot4 = "DiskUsedPercent";
        public int AccentArgb = Color.FromArgb(0, 212, 255).ToArgb();
        public int TextArgb = Color.White.ToArgb();
    }

    public class AppState
    {
        public string UiTheme = "Blue";
        public int SelectedDisplayIndex = 0;
        public bool FirstRunDone = false;
        public string GpuSource = "Auto";
        public string PreferredGpu = "";
        public List<DisplayConfig> Displays = new List<DisplayConfig>();
    }

    public class DisplayInstance : IDisposable
    {
        public readonly object SyncLock = new object();
        public DisplayConfig Cfg;
        public RenderConfig RenderCfg = new RenderConfig();
        public FrameSyncOptions SyncOpts = new FrameSyncOptions();
        public IDisplayTransport Transport;
        public readonly DisplayRenderer Renderer = new DisplayRenderer();

        public volatile bool Streaming = false;
        public volatile bool RefreshRequested = false;
        public DateTime LastRefreshUtc = DateTime.UtcNow;
        public double SmoothFps = 0;
        public long LastFrameMs = 0;

        private readonly Func<TelemetrySnapshot> _getStats;
        private readonly Func<DeviceProfile> _getProfile;
        private Thread _worker;
        private volatile bool _running = false;
        private readonly object _previewLock = new object();
        private Bitmap _latestPreview;

        public event Action<DisplayInstance> StateUpdated;

        public DisplayInstance(DisplayConfig cfg, Func<TelemetrySnapshot> getStats, Func<DeviceProfile> getProfile)
        {
            Cfg = cfg ?? new DisplayConfig();
            _getStats = getStats;
            _getProfile = getProfile;
            ApplyConfigToRuntime();
            Transport = TransportFactory.Create(ProfileStore.ParseDriverKind(Cfg.Driver));
        }

        public void ApplyConfigToRuntime()
        {
            lock (SyncLock)
            {
                RenderCfg.Mode = ParseEnum(Cfg.Mode, DisplayMode.SystemDashboard);
                RenderCfg.RotationDegrees = Cfg.RotationDegrees;
                RenderCfg.ScaleMode = ParseEnum(Cfg.ScaleMode, MirrorScaleMode.FillCrop);
                RenderCfg.ShowCursor = Cfg.ShowCursor;
                RenderCfg.CaptureRegion = new Rectangle(Cfg.CaptureX, Cfg.CaptureY, Cfg.CaptureW, Cfg.CaptureH);
                RenderCfg.MonitorIndex = Cfg.MonitorIndex;
                RenderCfg.CustomMessage = Cfg.CustomMessage ?? "";
                RenderCfg.CustomFontSize = Cfg.CustomFontSize;
                RenderCfg.ImagePath = Cfg.ImagePath ?? "";

                RenderCfg.DashboardStyle = ParseEnum(Cfg.HudStyle, AntDisplay.HudStyle.CyberSlant);
                RenderCfg.DashboardBgPath = Cfg.HudBgPath ?? "";
                RenderCfg.HudOpacityPercent = Math.Max(0, Math.Min(100, Cfg.HudOpacityPercent));
                RenderCfg.DashboardUseCosmicFallback = Cfg.CosmicBg;
                RenderCfg.HudTextShadow = Cfg.TextShadow;
                RenderCfg.SlotPrimary = ParseEnum(Cfg.SlotPrimary, HudMetric.GpuTemp);
                RenderCfg.Slot1 = ParseEnum(Cfg.Slot1, HudMetric.CpuTemp);
                RenderCfg.Slot2 = ParseEnum(Cfg.Slot2, HudMetric.CpuLoad);
                RenderCfg.Slot3 = ParseEnum(Cfg.Slot3, HudMetric.GpuLoad);
                RenderCfg.Slot4 = ParseEnum(Cfg.Slot4, HudMetric.DiskUsedPercent);
                RenderCfg.AccentColor = Color.FromArgb(Cfg.AccentArgb);
                RenderCfg.TextColor = Color.FromArgb(Cfg.TextArgb);

                SyncOpts.PanelWidth = Math.Max(64, Cfg.PanelWidth);
                SyncOpts.PanelHeight = Math.Max(64, Cfg.PanelHeight);
                SyncOpts.WireFormat = ParseEnum(Cfg.WireFormat, PixelWireFormat.Bgr24);
                SyncOpts.WriteBlockSize = Math.Max(512, Cfg.WriteBlockSize);
                SyncOpts.InterBlockDelayMs = Math.Max(0, Cfg.InterBlockDelayMs);
                SyncOpts.SendPreFrameReset = Cfg.SendPreFrameReset;
                SyncOpts.SendPostFrameReset = Cfg.SendPostFrameReset;
                SyncOpts.SendPre0x70 = Cfg.SendPre0x70;
                SyncOpts.ReadAckAfterFrame = Cfg.ReadAckAfterFrame;
                SyncOpts.ResetOnAck60 = Cfg.ResetOnAck60;
                SyncOpts.VerticalFlip = Cfg.VerticalFlip;
                SyncOpts.JpegQuality = Math.Max(20, Math.Min(100, Cfg.JpegQuality));
            }
        }

        public void CaptureRuntimeToConfig()
        {
            lock (SyncLock)
            {
                Cfg.Mode = RenderCfg.Mode.ToString();
                Cfg.RotationDegrees = RenderCfg.RotationDegrees;
                Cfg.ScaleMode = RenderCfg.ScaleMode.ToString();
                Cfg.ShowCursor = RenderCfg.ShowCursor;
                Cfg.CaptureX = RenderCfg.CaptureRegion.X;
                Cfg.CaptureY = RenderCfg.CaptureRegion.Y;
                Cfg.CaptureW = RenderCfg.CaptureRegion.Width;
                Cfg.CaptureH = RenderCfg.CaptureRegion.Height;
                Cfg.MonitorIndex = RenderCfg.MonitorIndex;
                Cfg.CustomMessage = RenderCfg.CustomMessage ?? "";
                Cfg.CustomFontSize = RenderCfg.CustomFontSize;
                Cfg.ImagePath = RenderCfg.ImagePath ?? "";

                Cfg.HudStyle = RenderCfg.DashboardStyle.ToString();
                Cfg.HudBgPath = RenderCfg.DashboardBgPath ?? "";
                Cfg.HudOpacityPercent = RenderCfg.HudOpacityPercent;
                Cfg.CosmicBg = RenderCfg.DashboardUseCosmicFallback;
                Cfg.TextShadow = RenderCfg.HudTextShadow;
                Cfg.SlotPrimary = RenderCfg.SlotPrimary.ToString();
                Cfg.Slot1 = RenderCfg.Slot1.ToString();
                Cfg.Slot2 = RenderCfg.Slot2.ToString();
                Cfg.Slot3 = RenderCfg.Slot3.ToString();
                Cfg.Slot4 = RenderCfg.Slot4.ToString();
                Cfg.AccentArgb = RenderCfg.AccentColor.ToArgb();
                Cfg.TextArgb = RenderCfg.TextColor.ToArgb();

                Cfg.PanelWidth = SyncOpts.PanelWidth;
                Cfg.PanelHeight = SyncOpts.PanelHeight;
                Cfg.WireFormat = SyncOpts.WireFormat.ToString();
                Cfg.WriteBlockSize = SyncOpts.WriteBlockSize;
                Cfg.InterBlockDelayMs = SyncOpts.InterBlockDelayMs;
                Cfg.SendPreFrameReset = SyncOpts.SendPreFrameReset;
                Cfg.SendPostFrameReset = SyncOpts.SendPostFrameReset;
                Cfg.SendPre0x70 = SyncOpts.SendPre0x70;
                Cfg.ReadAckAfterFrame = SyncOpts.ReadAckAfterFrame;
                Cfg.ResetOnAck60 = SyncOpts.ResetOnAck60;
                Cfg.VerticalFlip = SyncOpts.VerticalFlip;
                Cfg.JpegQuality = SyncOpts.JpegQuality;
            }
        }

        public void SwitchDriver(DriverKind newKind, string devicePath)
        {
            Streaming = false;
            lock (SyncLock)
            {
                if (Transport != null) { Transport.Disconnect(); Transport.Dispose(); }
                Cfg.Driver = newKind.ToString();
                if (devicePath != null) Cfg.DevicePath = devicePath;
                Transport = TransportFactory.Create(newKind);
            }
        }

        public bool TryConnect()
        {
            DeviceProfile prof = _getProfile != null ? _getProfile() : null;
            bool ok = Transport.Connect(string.IsNullOrEmpty(Cfg.DevicePath) ? null : Cfg.DevicePath, prof);
            if (ok)
            {
                if (string.IsNullOrEmpty(Cfg.DevicePath) && !string.IsNullOrEmpty(Transport.DevicePath))
                    Cfg.DevicePath = Transport.DevicePath;
                Transport.SetBrightness(Cfg.Brightness);
                LastRefreshUtc = DateTime.UtcNow;
                Streaming = true;
            }
            return ok;
        }

        public void SendSingleFrameAndPause()
        {
            Streaming = false;
            if (!Transport.IsConnected)
            {
                DeviceProfile prof = _getProfile != null ? _getProfile() : null;
                if (!Transport.Connect(string.IsNullOrEmpty(Cfg.DevicePath) ? null : Cfg.DevicePath, prof))
                    return;
                Transport.SetBrightness(Cfg.Brightness);
            }
            RenderConfig cfgCopy;
            FrameSyncOptions syncCopy;
            Snapshot(out cfgCopy, out syncCopy);
            TelemetrySnapshot snap = _getStats();
            var sw = Stopwatch.StartNew();
            using (Bitmap frame = Renderer.Render(cfgCopy, snap, syncCopy.PanelWidth, syncCopy.PanelHeight))
            {
                bool ok = Transport.SendBitmap(frame, syncCopy);
                sw.Stop();
                LastFrameMs = sw.ElapsedMilliseconds;
                if (!ok) Transport.Disconnect();
                StorePreview(frame);
            }
            if (StateUpdated != null) StateUpdated(this);
        }

        public void Snapshot(out RenderConfig cfgCopy, out FrameSyncOptions syncCopy)
        {
            lock (SyncLock)
            {
                cfgCopy = new RenderConfig
                {
                    Mode = RenderCfg.Mode,
                    RotationDegrees = RenderCfg.RotationDegrees,
                    AccentColor = RenderCfg.AccentColor,
                    BackgroundColor = RenderCfg.BackgroundColor,
                    TextColor = RenderCfg.TextColor,
                    DashboardStyle = RenderCfg.DashboardStyle,
                    DashboardBgPath = RenderCfg.DashboardBgPath,
                    DashboardUseCosmicFallback = RenderCfg.DashboardUseCosmicFallback,
                    HudOpacityPercent = RenderCfg.HudOpacityPercent,
                    HudTextShadow = RenderCfg.HudTextShadow,
                    SlotPrimary = RenderCfg.SlotPrimary,
                    Slot1 = RenderCfg.Slot1,
                    Slot2 = RenderCfg.Slot2,
                    Slot3 = RenderCfg.Slot3,
                    Slot4 = RenderCfg.Slot4,
                    CustomMessage = RenderCfg.CustomMessage,
                    CustomFontSize = RenderCfg.CustomFontSize,
                    CaptureRegion = RenderCfg.CaptureRegion,
                    MonitorIndex = RenderCfg.MonitorIndex,
                    WindowHandle = RenderCfg.WindowHandle,
                    ScaleMode = RenderCfg.ScaleMode,
                    ShowCursor = RenderCfg.ShowCursor,
                    ImagePath = RenderCfg.ImagePath
                };
                syncCopy = new FrameSyncOptions
                {
                    WireFormat = SyncOpts.WireFormat,
                    PanelWidth = SyncOpts.PanelWidth,
                    PanelHeight = SyncOpts.PanelHeight,
                    WriteBlockSize = SyncOpts.WriteBlockSize,
                    InterBlockDelayMs = SyncOpts.InterBlockDelayMs,
                    SendPreFrameReset = SyncOpts.SendPreFrameReset,
                    SendPostFrameReset = SyncOpts.SendPostFrameReset,
                    SendPre0x70 = SyncOpts.SendPre0x70,
                    ReadAckAfterFrame = SyncOpts.ReadAckAfterFrame,
                    ResetOnAck60 = SyncOpts.ResetOnAck60,
                    VerticalFlip = SyncOpts.VerticalFlip,
                    JpegQuality = SyncOpts.JpegQuality
                };
            }
        }

        public Bitmap TakePreviewClone()
        {
            lock (_previewLock)
            {
                return _latestPreview != null ? (Bitmap)_latestPreview.Clone() : null;
            }
        }

        private void StorePreview(Bitmap frame)
        {
            lock (_previewLock)
            {
                if (_latestPreview != null) _latestPreview.Dispose();
                _latestPreview = (Bitmap)frame.Clone();
            }
        }

        public void StartWorker()
        {
            if (_running) return;
            _running = true;
            _worker = new Thread(WorkerLoop) { IsBackground = true };
            _worker.Start();
        }

        private void WorkerLoop()
        {
            var sw = Stopwatch.StartNew();
            while (_running)
            {
                long frameStart = sw.ElapsedMilliseconds;
                try
                {
                    if (RefreshRequested || (Streaming && Cfg.AutoRefreshMinutes > 0 && (DateTime.UtcNow - LastRefreshUtc).TotalMinutes >= Cfg.AutoRefreshMinutes))
                    {
                        RefreshRequested = false;
                        LastRefreshUtc = DateTime.UtcNow;
                        Transport.Disconnect();
                        Thread.Sleep(350);
                        DeviceProfile prof = _getProfile != null ? _getProfile() : null;
                        if (Transport.Connect(string.IsNullOrEmpty(Cfg.DevicePath) ? null : Cfg.DevicePath, prof))
                            Transport.SetBrightness(Cfg.Brightness);
                    }

                    RenderConfig cfgCopy;
                    FrameSyncOptions syncCopy;
                    Snapshot(out cfgCopy, out syncCopy);
                    TelemetrySnapshot snap = _getStats();

                    using (Bitmap frame = Renderer.Render(cfgCopy, snap, syncCopy.PanelWidth, syncCopy.PanelHeight))
                    {
                        if (Streaming && Transport.IsConnected)
                        {
                            bool ok = Transport.SendBitmap(frame, syncCopy);
                            if (!ok) Transport.Disconnect();
                        }
                        StorePreview(frame);
                    }

                    long elapsed = Math.Max(1, sw.ElapsedMilliseconds - frameStart);
                    LastFrameMs = elapsed;
                    int targetPeriod = Math.Max(33, 1000 / Math.Max(1, Cfg.TargetFps));
                    double instFps = 1000.0 / Math.Max(elapsed, targetPeriod);
                    SmoothFps = SmoothFps == 0 ? instFps : (SmoothFps * 0.8 + instFps * 0.2);

                    if (StateUpdated != null) StateUpdated(this);

                    int sleepMs = Math.Max(0, targetPeriod - (int)elapsed);
                    if (sleepMs > 0) Thread.Sleep(sleepMs);
                }
                catch
                {
                    Thread.Sleep(250);
                }
            }
        }

        private static T ParseEnum<T>(string val, T fallback) where T : struct
        {
            T parsed;
            return Enum.TryParse(val ?? "", true, out parsed) ? parsed : fallback;
        }

        public void Dispose()
        {
            _running = false;
            if (_worker != null && _worker.IsAlive) _worker.Join(1000);
            if (Transport != null) { Transport.Dispose(); Transport = null; }
            Renderer.Dispose();
            lock (_previewLock) { if (_latestPreview != null) { _latestPreview.Dispose(); _latestPreview = null; } }
        }
    }

    public class MultiDisplayManager : IDisposable
    {
        public readonly string BaseDir;
        public readonly string StatePath;
        public readonly List<DeviceProfile> Profiles;
        public AppState State = new AppState();
        public readonly List<DisplayInstance> Instances = new List<DisplayInstance>();

        private readonly object _statLock = new object();
        private TelemetrySnapshot _latestStats;
        private DateTime _lastStatUtc = DateTime.MinValue;
        private readonly SystemStats _stats;

        public MultiDisplayManager(string baseDir, SystemStats stats)
        {
            BaseDir = baseDir ?? Environment.CurrentDirectory;
            StatePath = Path.Combine(BaseDir, "displays.json");
            _stats = stats;
            _latestStats = _stats.Sample();
            Profiles = ProfileStore.LoadProfiles(BaseDir);
            LoadOrInitializeFirstRun();
            ApplyTelemetrySettings();
        }

        public void ApplyTelemetrySettings()
        {
            if (_stats == null) return;
            _stats.Configure(SystemStats.ParseGpuSource(State != null ? State.GpuSource : "Auto"), State != null ? State.PreferredGpu : "");
            lock (_statLock) { _lastStatUtc = DateTime.MinValue; }
        }

        public TelemetrySnapshot GetSharedTelemetry()
        {
            lock (_statLock)
            {
                if ((DateTime.UtcNow - _lastStatUtc).TotalMilliseconds >= 800)
                {
                    _latestStats = _stats.Sample();
                    _lastStatUtc = DateTime.UtcNow;
                }
                return _latestStats;
            }
        }

        public DeviceProfile FindProfile(string id)
        {
            foreach (var p in Profiles)
            {
                if (string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) return p;
            }
            return Profiles.Count > 0 ? Profiles[0] : new DeviceProfile();
        }

        private void LoadOrInitializeFirstRun()
        {
            if (File.Exists(StatePath))
            {
                try
                {
                    var js = new JavaScriptSerializer();
                    var loaded = js.Deserialize<AppState>(File.ReadAllText(StatePath));
                    if (loaded != null && loaded.Displays != null && loaded.Displays.Count > 0 && loaded.FirstRunDone)
                    {
                        State = loaded;
                        RebuildInstances();
                        return;
                    }
                }
                catch { }
            }

            // First Run: probe connected displays across WinUSB, Serial, and HID to detect native resolution & driver once
            var discovered = DeviceDiscovery.ScanConnectedDisplays(Profiles, true);
            State = new AppState { FirstRunDone = true, UiTheme = "Blue", SelectedDisplayIndex = 0 };

            if (discovered.Count > 0)
            {
                for (int i = 0; i < discovered.Count; i++)
                {
                    var d = discovered[i];
                    var cfg = BuildConfigFromDiscovery(d, i + 1);
                    if (i == 0) MigrateLegacyIniInto(cfg);
                    State.Displays.Add(cfg);
                }
            }
            else
            {
                var def = new DisplayConfig { Id = "display-1", Name = "Display 1 (Default WCH)" };
                MigrateLegacyIniInto(def);
                State.Displays.Add(def);
            }

            SaveState();
            RebuildInstances();
        }

        private static DisplayConfig BuildConfigFromDiscovery(DiscoveredDevice d, int index)
        {
            var prof = d.MatchedProfile ?? new DeviceProfile();
            return new DisplayConfig
            {
                Id = "display-" + index,
                Name = string.Format("Display {0}: {1}", index, d.DisplayName),
                Driver = d.Driver.ToString(),
                DevicePath = d.DevicePathOrPort ?? "",
                ProfileId = prof.Id,
                PanelWidth = d.DetectedWidth > 0 ? d.DetectedWidth : prof.Width,
                PanelHeight = d.DetectedHeight > 0 ? d.DetectedHeight : prof.Height,
                WireFormat = prof.WireFormat ?? "Bgr24",
                WriteBlockSize = Math.Max(512, prof.ChunkSize > 512 ? prof.ChunkSize : 4096)
            };
        }

        private void MigrateLegacyIniInto(DisplayConfig cfg)
        {
            string ini = Path.Combine(BaseDir, "config.ini");
            if (!File.Exists(ini)) return;
            try
            {
                foreach (string line in File.ReadAllLines(ini))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim();
                    string v = line.Substring(eq + 1).Trim();
                    switch (k)
                    {
                        case "Mode": cfg.Mode = v; break;
                        case "Rotation": cfg.RotationDegrees = int.Parse(v); break;
                        case "Brightness": cfg.Brightness = byte.Parse(v); break;
                        case "Fps": cfg.TargetFps = Math.Max(1, Math.Min(30, int.Parse(v))); break;
                        case "AutoRefreshMin": cfg.AutoRefreshMinutes = Math.Max(0, Math.Min(60, int.Parse(v))); break;
                        case "Scale": cfg.ScaleMode = v; break;
                        case "Cursor": cfg.ShowCursor = bool.Parse(v); break;
                        case "WireFormat": cfg.WireFormat = v; break;
                        case "BlockSize": cfg.WriteBlockSize = int.Parse(v); break;
                        case "BlockDelay": cfg.InterBlockDelayMs = int.Parse(v); break;
                        case "PreReset": cfg.SendPreFrameReset = bool.Parse(v); break;
                        case "PostReset": cfg.SendPostFrameReset = bool.Parse(v); break;
                        case "Pre0x70": cfg.SendPre0x70 = bool.Parse(v); break;
                        case "ReadAck": cfg.ReadAckAfterFrame = bool.Parse(v); break;
                        case "Reset60": cfg.ResetOnAck60 = bool.Parse(v); break;
                        case "VFlip": cfg.VerticalFlip = bool.Parse(v); break;
                        case "ImagePath": cfg.ImagePath = v; break;
                        case "CustomText": cfg.CustomMessage = v.Replace("\\n", "\r\n"); break;
                        case "FontSize": cfg.CustomFontSize = float.Parse(v); break;
                        case "HudStyle": cfg.HudStyle = v; break;
                        case "HudBgPath": cfg.HudBgPath = v; break;
                        case "HudOpacity": cfg.HudOpacityPercent = int.Parse(v); break;
                        case "CosmicBg": cfg.CosmicBg = bool.Parse(v); break;
                        case "TextShadow": cfg.TextShadow = bool.Parse(v); break;
                        case "SlotPrimary": cfg.SlotPrimary = v; break;
                        case "Slot1": cfg.Slot1 = v; break;
                        case "Slot2": cfg.Slot2 = v; break;
                        case "Slot3": cfg.Slot3 = v; break;
                        case "Slot4": cfg.Slot4 = v; break;
                        case "AccentArgb": cfg.AccentArgb = int.Parse(v); break;
                        case "TextArgb": cfg.TextArgb = int.Parse(v); break;
                    }
                }
            }
            catch { }
        }

        private void RebuildInstances()
        {
            foreach (var inst in Instances) inst.Dispose();
            Instances.Clear();
            foreach (var cfg in State.Displays)
            {
                var c = cfg;
                Instances.Add(new DisplayInstance(c, GetSharedTelemetry, () => FindProfile(c.ProfileId)));
            }
        }

        public int ScanAndAddNewDisplays()
        {
            var existingPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var inst in Instances)
            {
                if (!string.IsNullOrEmpty(inst.Cfg.DevicePath))
                    existingPaths.Add(DeviceDiscovery.GetInstanceKey(inst.Cfg.DevicePath));
            }

            var found = DeviceDiscovery.ScanConnectedDisplays(Profiles, false);
            int added = 0;
            foreach (var d in found)
            {
                string key = DeviceDiscovery.GetInstanceKey(d.DevicePathOrPort);
                if (!string.IsNullOrEmpty(key) && existingPaths.Contains(key))
                    continue;
                int nextIdx = State.Displays.Count + 1;
                var cfg = BuildConfigFromDiscovery(d, nextIdx);
                State.Displays.Add(cfg);
                var inst = new DisplayInstance(cfg, GetSharedTelemetry, () => FindProfile(cfg.ProfileId));
                inst.StartWorker();
                inst.TryConnect();
                Instances.Add(inst);
                existingPaths.Add(key);
                added++;
            }
            if (added > 0) SaveState();
            return added;
        }

        public void AddManualDisplay(DriverKind kind = DriverKind.WchWinUsb)
        {
            int nextIdx = State.Displays.Count + 1;
            var cfg = new DisplayConfig
            {
                Id = "display-" + nextIdx,
                Name = string.Format("Display {0} ({1})", nextIdx, kind),
                Driver = kind.ToString(),
                DevicePath = ""
            };
            State.Displays.Add(cfg);
            var inst = new DisplayInstance(cfg, GetSharedTelemetry, () => FindProfile(cfg.ProfileId));
            inst.StartWorker();
            Instances.Add(inst);
            SaveState();
        }

        public void RemoveDisplay(int index)
        {
            if (Instances.Count <= 1 || index < 0 || index >= Instances.Count) return;
            Instances[index].Dispose();
            Instances.RemoveAt(index);
            State.Displays.RemoveAt(index);
            if (State.SelectedDisplayIndex >= Instances.Count)
                State.SelectedDisplayIndex = Instances.Count - 1;
            SaveState();
        }

        public void SaveState()
        {
            try
            {
                foreach (var inst in Instances)
                    inst.CaptureRuntimeToConfig();
                var js = new JavaScriptSerializer();
                File.WriteAllText(StatePath, FormatJson(js.Serialize(State)));
            }
            catch { }
        }

        private static string FormatJson(string json)
        {
            // Lightweight indentation without external JSON libraries
            var sb = new System.Text.StringBuilder();
            int indent = 0;
            bool inStr = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (c == '"' && (i == 0 || json[i - 1] != '\\')) inStr = !inStr;
                if (!inStr)
                {
                    if (c == '{' || c == '[')
                    {
                        sb.Append(c).Append("\r\n").Append(' ', (++indent) * 2);
                        continue;
                    }
                    if (c == '}' || c == ']')
                    {
                        sb.Append("\r\n").Append(' ', Math.Max(0, --indent) * 2).Append(c);
                        continue;
                    }
                    if (c == ',')
                    {
                        sb.Append(c).Append("\r\n").Append(' ', indent * 2);
                        continue;
                    }
                    if (c == ':')
                    {
                        sb.Append(": ");
                        continue;
                    }
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        public void Dispose()
        {
            foreach (var inst in Instances) inst.Dispose();
            Instances.Clear();
        }
    }
}
