using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace AntDisplay
{
    public enum GpuTelemetrySource
    {
        Auto,
        Nvml,
        WindowsCounters,
        ExternalSensors,
        Disabled
    }

    public class TelemetryConfig
    {
        public GpuTelemetrySource GpuSource = GpuTelemetrySource.Auto;
        public string PreferredGpuName = "";
        public bool EnableCpuTempFallback = true;
        public int WindowsGpuSampleIntervalMs = 1500;

        public TelemetryConfig Clone()
        {
            return new TelemetryConfig
            {
                GpuSource = GpuSource,
                PreferredGpuName = PreferredGpuName ?? "",
                EnableCpuTempFallback = EnableCpuTempFallback,
                WindowsGpuSampleIntervalMs = WindowsGpuSampleIntervalMs
            };
        }
    }

    public class GpuAdapterInfo
    {
        public string Name = "GPU";
        public uint VendorId;
        public double VramTotalGB;
        public string LuidPrefix = "";
        public int NvmlIndex = -1;
        public bool IsSoftware;

        public override string ToString()
        {
            return VramTotalGB >= 0.5
                ? string.Format("{0} ({1:0.#} GB)", Name, VramTotalGB)
                : Name;
        }
    }

    public class TelemetrySnapshot
    {
        public bool IsAdmin;
        public string CpuName = "CPU";
        public double CpuLoadPercent;
        public double CpuClockMHz;
        public double? CpuTempC;
        public string CpuTempSource = "None";

        public string GpuName = "GPU";
        public double GpuLoadPercent;
        public double? GpuTempC;
        public double GpuVramUsedGB;
        public double GpuVramTotalGB;
        public double GpuClockMHz;
        public double GpuPowerW;
        public string GpuSourceUsed = "None";

        public double RamUsedGB;
        public double RamTotalGB;
        public double RamLoadPercent;

        public double DiskUsedPercent;
        public double NetDownKBps;
        public double NetUpKBps;

        public DateTime Now = DateTime.Now;
        public TimeSpan Uptime;
    }

    public class SystemStats : IDisposable
    {
        private PerformanceCounter _cpuCounter;
        private PerformanceCounter _cpuPerfCounter;
        private string _cpuName = "CPU";
        private double _cpuBaseMHz = 0;

        private bool _nvmlInitialized = false;
        private readonly List<IntPtr> _nvmlDevices = new List<IntPtr>();
        private readonly List<string> _nvmlNames = new List<string>();
        private readonly List<GpuAdapterInfo> _adapters = new List<GpuAdapterInfo>();

        private readonly object _cfgLock = new object();
        private TelemetryConfig _config = new TelemetryConfig();

        // Windows GPU Engine & Adapter Memory two-sample cache
        private bool _winGpuCountersAvailable = true;
        private DateTime _lastWinGpuSampleUtc = DateTime.MinValue;
        private readonly Dictionary<string, CounterSample> _prevGpuEngineSamples = new Dictionary<string, CounterSample>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, double> _cachedWinGpuLoadByLuid = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, double> _cachedWinVramGbByLuid = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        private long _prevRxBytes = 0;
        private long _prevTxBytes = 0;
        private DateTime _prevNetTime = DateTime.MinValue;
        private DateTime _prevDiskTime = DateTime.MinValue;
        private double _cachedDiskUsedPercent = 0;

        public bool IsAdmin { get; private set; }

        public IList<GpuAdapterInfo> DetectedGpus
        {
            get { return _adapters.AsReadOnly(); }
        }

        public TelemetryConfig Config
        {
            get { lock (_cfgLock) return _config.Clone(); }
        }

        public void Configure(TelemetryConfig cfg)
        {
            lock (_cfgLock)
            {
                _config = cfg != null ? cfg.Clone() : new TelemetryConfig();
            }
        }

        public void Configure(GpuTelemetrySource source, string preferredGpuName)
        {
            lock (_cfgLock)
            {
                _config.GpuSource = source;
                _config.PreferredGpuName = preferredGpuName ?? "";
            }
        }

        public static GpuTelemetrySource ParseGpuSource(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return GpuTelemetrySource.Auto;
            GpuTelemetrySource parsed;
            if (Enum.TryParse(raw.Trim(), true, out parsed)) return parsed;
            string low = raw.Trim().ToLowerInvariant();
            if (low.Contains("nvml") || low.Contains("nvidia")) return GpuTelemetrySource.Nvml;
            if (low.Contains("win")) return GpuTelemetrySource.WindowsCounters;
            if (low.Contains("ext") || low.Contains("lhm") || low.Contains("hwinfo") || low.Contains("ohm")) return GpuTelemetrySource.ExternalSensors;
            if (low.Contains("dis") || low.Contains("off")) return GpuTelemetrySource.Disabled;
            return GpuTelemetrySource.Auto;
        }

        #region Win32 Memory, DXGI & NVML P/Invoke

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private class MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
            public MEMORYSTATUSEX() { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)); }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

        [StructLayout(LayoutKind.Sequential)]
        private struct DXGI_LUID { public uint LowPart; public int HighPart; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DXGI_ADAPTER_DESC1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
            public uint VendorId;
            public uint DeviceId;
            public uint SubSysId;
            public uint Revision;
            public UIntPtr DedicatedVideoMemory;
            public UIntPtr DedicatedSystemMemory;
            public UIntPtr SharedSystemMemory;
            public DXGI_LUID AdapterLuid;
            public uint Flags;
        }

        [DllImport("dxgi.dll")]
        private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr ppFactory);

        [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIFactory1
        {
            void SetPrivateData();
            void SetPrivateDataInterface();
            void GetPrivateData();
            void GetParent();
            [PreserveSig] int EnumAdapters(uint Adapter, out IntPtr ppAdapter);
            void MakeWindowAssociation();
            void GetWindowAssociation();
            void CreateSwapChain();
            void CreateSoftwareAdapter();
            [PreserveSig] int EnumAdapters1(uint Adapter, out IDXGIAdapter1 ppAdapter);
            [PreserveSig] int IsCurrent();
        }

        [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIAdapter1
        {
            void SetPrivateData();
            void SetPrivateDataInterface();
            void GetPrivateData();
            void GetParent();
            [PreserveSig] int EnumOutputs(uint Output, out IntPtr ppOutput);
            [PreserveSig] int GetDesc(IntPtr pDesc);
            [PreserveSig] int CheckInterfaceSupport();
            [PreserveSig] int GetDesc1(out DXGI_ADAPTER_DESC1 pDesc);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NvmlUtilization { public uint gpu; public uint memory; }

        [StructLayout(LayoutKind.Sequential)]
        private struct NvmlMemory { public ulong total; public ulong free; public ulong used; }

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlInit_v2();

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlShutdown();

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlDeviceGetCount_v2(out uint deviceCount);

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlDeviceGetName(IntPtr device, StringBuilder name, uint length);

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlDeviceGetTemperature(IntPtr device, uint sensorType, out uint temp);

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out NvmlUtilization utilization);

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out NvmlMemory memory);

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlDeviceGetClockInfo(IntPtr device, uint type, out uint clock);

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint power);

        #endregion

        public static bool IsRunningAsAdministrator()
        {
            try
            {
                using (var id = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        public SystemStats()
        {
            IsAdmin = IsRunningAsAdministrator();
            try
            {
                _cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total", true);
                _cpuCounter.NextValue();
            }
            catch { }

            try
            {
                _cpuPerfCounter = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total", true);
                _cpuPerfCounter.NextValue();
            }
            catch { }

            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT Name, MaxClockSpeed FROM Win32_Processor"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        _cpuName = (obj["Name"] ?? "CPU").ToString().Trim();
                        _cpuBaseMHz = Convert.ToDouble(obj["MaxClockSpeed"] ?? 0);
                        break;
                    }
                }
            }
            catch { }

            InitNvml();
            DiscoverGpuAdapters();
        }

        private void InitNvml()
        {
            try
            {
                if (nvmlInit_v2() == 0)
                {
                    _nvmlInitialized = true;
                    uint count;
                    if (nvmlDeviceGetCount_v2(out count) == 0 && count > 0)
                    {
                        for (uint i = 0; i < count; i++)
                        {
                            IntPtr dev;
                            if (nvmlDeviceGetHandleByIndex_v2(i, out dev) == 0 && dev != IntPtr.Zero)
                            {
                                var sb = new StringBuilder(96);
                                string name = nvmlDeviceGetName(dev, sb, 96) == 0 ? sb.ToString().Trim() : ("NVIDIA GPU " + i);
                                _nvmlDevices.Add(dev);
                                _nvmlNames.Add(name);
                            }
                        }
                    }
                }
            }
            catch { _nvmlInitialized = false; }
        }

        private void DiscoverGpuAdapters()
        {
            _adapters.Clear();
            try
            {
                Guid g = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
                IntPtr pFac;
                if (CreateDXGIFactory1(ref g, out pFac) == 0 && pFac != IntPtr.Zero)
                {
                    var fac = (IDXGIFactory1)Marshal.GetObjectForIUnknown(pFac);
                    try
                    {
                        for (uint i = 0; ; i++)
                        {
                            IDXGIAdapter1 adp;
                            if (fac.EnumAdapters1(i, out adp) != 0 || adp == null) break;
                            try
                            {
                                DXGI_ADAPTER_DESC1 desc;
                                if (adp.GetDesc1(out desc) == 0)
                                {
                                    bool isSw = (desc.Flags & 2) != 0;
                                    if (isSw) continue;
                                    string name = (desc.Description ?? "GPU").Trim();
                                    string luid = string.Format("luid_0x{0:X8}_0x{1:X8}", (uint)desc.AdapterLuid.HighPart, desc.AdapterLuid.LowPart);
                                    double vramGb = desc.DedicatedVideoMemory.ToUInt64() / (1024.0 * 1024.0 * 1024.0);
                                    int nvmlIdx = FindMatchingNvmlIndex(name, desc.VendorId);
                                    _adapters.Add(new GpuAdapterInfo
                                    {
                                        Name = name,
                                        VendorId = desc.VendorId,
                                        VramTotalGB = vramGb,
                                        LuidPrefix = luid,
                                        NvmlIndex = nvmlIdx,
                                        IsSoftware = false
                                    });
                                }
                            }
                            finally { Marshal.ReleaseComObject(adp); }
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(fac);
                        Marshal.Release(pFac);
                    }
                }
            }
            catch { }

            if (_adapters.Count == 0)
            {
                try
                {
                    using (var s = new ManagementObjectSearcher("SELECT Name, AdapterRAM FROM Win32_VideoController"))
                    {
                        foreach (ManagementObject o in s.Get())
                        {
                            string name = (o["Name"] ?? "").ToString().Trim();
                            if (string.IsNullOrEmpty(name)) continue;
                            double vramGb = 0;
                            try { vramGb = Convert.ToDouble(o["AdapterRAM"] ?? 0) / (1024.0 * 1024.0 * 1024.0); } catch { }
                            uint vid = name.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0 ? 0x10DEu
                                : (name.IndexOf("AMD", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Radeon", StringComparison.OrdinalIgnoreCase) >= 0 ? 0x1002u
                                : (name.IndexOf("Intel", StringComparison.OrdinalIgnoreCase) >= 0 ? 0x8086u : 0u));
                            _adapters.Add(new GpuAdapterInfo
                            {
                                Name = name,
                                VendorId = vid,
                                VramTotalGB = vramGb,
                                NvmlIndex = FindMatchingNvmlIndex(name, vid)
                            });
                        }
                    }
                }
                catch { }
            }

            if (_adapters.Count == 0 && _nvmlDevices.Count > 0)
            {
                for (int i = 0; i < _nvmlDevices.Count; i++)
                {
                    _adapters.Add(new GpuAdapterInfo
                    {
                        Name = _nvmlNames[i],
                        VendorId = 0x10DE,
                        NvmlIndex = i
                    });
                }
            }
        }

        private int FindMatchingNvmlIndex(string adapterName, uint vendorId)
        {
            if (!_nvmlInitialized || _nvmlDevices.Count == 0) return -1;
            if (vendorId != 0 && vendorId != 0x10DE) return -1;
            for (int i = 0; i < _nvmlNames.Count; i++)
            {
                if (string.Equals(_nvmlNames[i], adapterName, StringComparison.OrdinalIgnoreCase) ||
                    adapterName.IndexOf(_nvmlNames[i], StringComparison.OrdinalIgnoreCase) >= 0 ||
                    _nvmlNames[i].IndexOf(adapterName, StringComparison.OrdinalIgnoreCase) >= 0)
                    return i;
            }
            return vendorId == 0x10DE ? 0 : -1;
        }

        private GpuAdapterInfo SelectTargetGpu(TelemetryConfig cfg)
        {
            if (_adapters.Count == 0) return null;
            if (cfg != null && !string.IsNullOrEmpty(cfg.PreferredGpuName))
            {
                foreach (var a in _adapters)
                {
                    if (string.Equals(a.Name, cfg.PreferredGpuName, StringComparison.OrdinalIgnoreCase) ||
                        a.Name.IndexOf(cfg.PreferredGpuName, StringComparison.OrdinalIgnoreCase) >= 0)
                        return a;
                }
            }

            // Default Auto pick: discrete / highest dedicated VRAM GPU
            GpuAdapterInfo best = _adapters[0];
            for (int i = 1; i < _adapters.Count; i++)
            {
                if (_adapters[i].VramTotalGB > best.VramTotalGB + 0.1)
                    best = _adapters[i];
            }
            return best;
        }

        public TelemetrySnapshot Sample()
        {
            TelemetryConfig cfg;
            lock (_cfgLock) cfg = _config.Clone();

            GpuAdapterInfo targetGpu = SelectTargetGpu(cfg);
            string rawGpuName = targetGpu != null ? targetGpu.Name : (_nvmlNames.Count > 0 ? _nvmlNames[0] : "GPU");

            var snap = new TelemetrySnapshot
            {
                IsAdmin = IsAdmin,
                CpuName = ShortenCpuName(_cpuName),
                GpuName = ShortenGpuName(rawGpuName),
                GpuVramTotalGB = targetGpu != null ? targetGpu.VramTotalGB : 0,
                Now = DateTime.Now,
                Uptime = TimeSpan.FromMilliseconds(Environment.TickCount & 0x7FFFFFFF)
            };

            if (_cpuCounter != null)
            {
                try { snap.CpuLoadPercent = Math.Max(0, Math.Min(100, _cpuCounter.NextValue())); } catch { }
            }
            if (_cpuPerfCounter != null && _cpuBaseMHz > 0)
            {
                try { snap.CpuClockMHz = _cpuBaseMHz * (_cpuPerfCounter.NextValue() / 100.0); } catch { }
            }

            string tempSrc;
            snap.CpuTempC = TryReadCpuTemp(cfg.EnableCpuTempFallback, out tempSrc);
            snap.CpuTempSource = tempSrc;

            SampleGpuTelemetry(snap, targetGpu, cfg);

            var memStat = new MEMORYSTATUSEX();
            if (GlobalMemoryStatusEx(memStat))
            {
                double totalGB = memStat.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
                double availGB = memStat.ullAvailPhys / (1024.0 * 1024.0 * 1024.0);
                snap.RamTotalGB = totalGB;
                snap.RamUsedGB = totalGB - availGB;
                snap.RamLoadPercent = memStat.dwMemoryLoad;
            }

            SampleDisk(snap);
            SampleNetwork(snap);
            return snap;
        }

        private void SampleGpuTelemetry(TelemetrySnapshot snap, GpuAdapterInfo targetGpu, TelemetryConfig cfg)
        {
            if (cfg.GpuSource == GpuTelemetrySource.Disabled)
            {
                snap.GpuSourceUsed = "Disabled";
                return;
            }

            var sourcesUsed = new List<string>();
            bool allowNvml = cfg.GpuSource == GpuTelemetrySource.Auto || cfg.GpuSource == GpuTelemetrySource.Nvml;
            bool allowWin = cfg.GpuSource == GpuTelemetrySource.Auto || cfg.GpuSource == GpuTelemetrySource.WindowsCounters;
            bool allowExt = cfg.GpuSource == GpuTelemetrySource.Auto || cfg.GpuSource == GpuTelemetrySource.ExternalSensors;

            bool gotNvml = false;
            if (allowNvml && targetGpu != null && targetGpu.NvmlIndex >= 0 && targetGpu.NvmlIndex < _nvmlDevices.Count)
            {
                gotNvml = TrySampleNvml(_nvmlDevices[targetGpu.NvmlIndex], snap);
                if (gotNvml) sourcesUsed.Add("NVML");
            }
            else if (allowNvml && targetGpu == null && _nvmlDevices.Count > 0)
            {
                gotNvml = TrySampleNvml(_nvmlDevices[0], snap);
                if (gotNvml) sourcesUsed.Add("NVML");
            }

            if (allowWin && (cfg.GpuSource == GpuTelemetrySource.WindowsCounters || !gotNvml))
            {
                if (TrySampleWindowsGpuCounters(targetGpu, cfg.WindowsGpuSampleIntervalMs, snap))
                    sourcesUsed.Add("WinGPU");
            }

            if (allowExt && (cfg.GpuSource == GpuTelemetrySource.ExternalSensors || !snap.GpuTempC.HasValue || !gotNvml))
            {
                string extSrc;
                if (TryReadExternalGpuSensors(targetGpu, snap, out extSrc))
                    sourcesUsed.Add(extSrc);
            }

            snap.GpuSourceUsed = sourcesUsed.Count > 0 ? string.Join("+", sourcesUsed.ToArray()) : "None";
        }

        private bool TrySampleNvml(IntPtr dev, TelemetrySnapshot snap)
        {
            if (dev == IntPtr.Zero) return false;
            bool any = false;
            try
            {
                uint t;
                if (nvmlDeviceGetTemperature(dev, 0, out t) == 0) { snap.GpuTempC = t; any = true; }
                NvmlUtilization util;
                if (nvmlDeviceGetUtilizationRates(dev, out util) == 0) { snap.GpuLoadPercent = util.gpu; any = true; }
                NvmlMemory mem;
                if (nvmlDeviceGetMemoryInfo(dev, out mem) == 0)
                {
                    snap.GpuVramUsedGB = mem.used / (1024.0 * 1024.0 * 1024.0);
                    snap.GpuVramTotalGB = mem.total / (1024.0 * 1024.0 * 1024.0);
                    any = true;
                }
                uint clk;
                if (nvmlDeviceGetClockInfo(dev, 0, out clk) == 0) { snap.GpuClockMHz = clk; any = true; }
                uint mw;
                if (nvmlDeviceGetPowerUsage(dev, out mw) == 0) { snap.GpuPowerW = mw / 1000.0; any = true; }
            }
            catch { }
            return any;
        }

        private bool TrySampleWindowsGpuCounters(GpuAdapterInfo targetGpu, int intervalMs, TelemetrySnapshot snap)
        {
            if (!_winGpuCountersAvailable || targetGpu == null || string.IsNullOrEmpty(targetGpu.LuidPrefix))
                return false;

            DateTime now = DateTime.UtcNow;
            if ((now - _lastWinGpuSampleUtc).TotalMilliseconds >= Math.Max(500, intervalMs))
            {
                _lastWinGpuSampleUtc = now;
                try
                {
                    if (!PerformanceCounterCategory.Exists("GPU Engine"))
                    {
                        _winGpuCountersAvailable = false;
                        return false;
                    }

                    var cat = new PerformanceCounterCategory("GPU Engine");
                    var data = cat.ReadCategory();
                    if (data != null && data.Contains("Utilization Percentage"))
                    {
                        var col = data["Utilization Percentage"];
                        var engineSums = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

                        foreach (InstanceData entry in col.Values)
                        {
                            string inst = entry.InstanceName ?? "";
                            CounterSample curr = entry.Sample;
                            CounterSample prev;
                            if (_prevGpuEngineSamples.TryGetValue(inst, out prev))
                            {
                                double pct = 0;
                                try { pct = CounterSample.Calculate(prev, curr); } catch { pct = 0; }
                                int idxLuid = inst.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
                                int idxEng = inst.IndexOf("engtype_", StringComparison.OrdinalIgnoreCase);
                                if (idxLuid >= 0)
                                {
                                    // luid_0x00000000_0x00010714 -> 27 chars max; extract up to _phys_
                                    int idxPhys = inst.IndexOf("_phys_", idxLuid, StringComparison.OrdinalIgnoreCase);
                                    string luid = idxPhys > idxLuid ? inst.Substring(idxLuid, idxPhys - idxLuid) : inst.Substring(idxLuid, Math.Min(27, inst.Length - idxLuid));
                                    string eng = idxEng >= 0 ? inst.Substring(idxEng) : "other";
                                    string key = luid + "|" + eng;
                                    double prevSum;
                                    engineSums.TryGetValue(key, out prevSum);
                                    engineSums[key] = prevSum + Math.Max(0, pct);
                                }
                            }
                            _prevGpuEngineSamples[inst] = curr;
                        }

                        var maxByLuid = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                        foreach (var kv in engineSums)
                        {
                            int bar = kv.Key.IndexOf('|');
                            if (bar <= 0) continue;
                            string luid = kv.Key.Substring(0, bar);
                            double curMax;
                            maxByLuid.TryGetValue(luid, out curMax);
                            double val = Math.Max(0, Math.Min(100.0, kv.Value));
                            if (val > curMax) maxByLuid[luid] = val;
                        }
                        foreach (var kv in maxByLuid)
                            _cachedWinGpuLoadByLuid[kv.Key] = kv.Value;
                    }

                    if (PerformanceCounterCategory.Exists("GPU Adapter Memory"))
                    {
                        var memCat = new PerformanceCounterCategory("GPU Adapter Memory");
                        var memData = memCat.ReadCategory();
                        if (memData != null && memData.Contains("Dedicated Usage"))
                        {
                            var dedCol = memData["Dedicated Usage"];
                            foreach (InstanceData entry in dedCol.Values)
                            {
                                string inst = entry.InstanceName ?? "";
                                int idxPhys = inst.IndexOf("_phys_", StringComparison.OrdinalIgnoreCase);
                                string luid = idxPhys > 0 ? inst.Substring(0, idxPhys) : inst;
                                double bytes = 0;
                                try { bytes = CounterSample.Calculate(entry.Sample); } catch { }
                                _cachedWinVramGbByLuid[luid] = bytes / (1024.0 * 1024.0 * 1024.0);
                            }
                        }
                    }
                }
                catch { return false; }
            }

            bool gotAny = false;
            double cachedLoad;
            if (_cachedWinGpuLoadByLuid.TryGetValue(targetGpu.LuidPrefix, out cachedLoad))
            {
                snap.GpuLoadPercent = cachedLoad;
                gotAny = true;
            }
            double cachedVram;
            if (_cachedWinVramGbByLuid.TryGetValue(targetGpu.LuidPrefix, out cachedVram))
            {
                snap.GpuVramUsedGB = cachedVram;
                gotAny = true;
            }
            return gotAny;
        }

        private static bool TryReadExternalGpuSensors(GpuAdapterInfo targetGpu, TelemetrySnapshot snap, out string source)
        {
            source = "";
            string vendorHint = "";
            if (targetGpu != null)
            {
                if (targetGpu.VendorId == 0x1002) vendorHint = "AMD";
                else if (targetGpu.VendorId == 0x8086) vendorHint = "Intel";
                else if (targetGpu.VendorId == 0x10DE) vendorHint = "NVIDIA";
            }

            // 1. Try LibreHardwareMonitor / OpenHardwareMonitor WMI
            foreach (string ns in new[] { @"root\LibreHardwareMonitor", @"root\OpenHardwareMonitor" })
            {
                try
                {
                    bool anyInNs = false;
                    using (var s = new ManagementObjectSearcher(ns, "SELECT Name, SensorType, Parent, Value FROM Sensor"))
                    {
                        foreach (ManagementObject o in s.Get())
                        {
                            string sType = (o["SensorType"] ?? "").ToString();
                            string name = (o["Name"] ?? "").ToString();
                            string parent = (o["Parent"] ?? "").ToString();
                            bool isGpu = parent.IndexOf("gpu", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                         name.IndexOf("GPU", StringComparison.OrdinalIgnoreCase) >= 0;
                            if (!isGpu) continue;
                            if (!string.IsNullOrEmpty(vendorHint) &&
                                parent.IndexOf("gpu", StringComparison.OrdinalIgnoreCase) >= 0 &&
                                !MatchesVendorParent(parent, vendorHint))
                                continue;

                            double val = Convert.ToDouble(o["Value"]);
                            if (sType == "Temperature" && !snap.GpuTempC.HasValue &&
                                (name.IndexOf("Core", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 name.IndexOf("Hot", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 name.IndexOf("Package", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 name.IndexOf("GPU", StringComparison.OrdinalIgnoreCase) >= 0))
                            {
                                snap.GpuTempC = val; anyInNs = true;
                            }
                            else if (sType == "Load" && snap.GpuLoadPercent <= 0.01 &&
                                     (name.IndexOf("Core", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                      name.IndexOf("3D", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                      name.IndexOf("GPU", StringComparison.OrdinalIgnoreCase) >= 0))
                            {
                                snap.GpuLoadPercent = Math.Max(0, Math.Min(100, val)); anyInNs = true;
                            }
                            else if (sType == "Clock" && snap.GpuClockMHz <= 0.1 &&
                                     name.IndexOf("Core", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                snap.GpuClockMHz = val; anyInNs = true;
                            }
                            else if (sType == "Power" && snap.GpuPowerW <= 0.1 &&
                                     (name.IndexOf("Package", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                      name.IndexOf("Core", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                      name.IndexOf("Total", StringComparison.OrdinalIgnoreCase) >= 0))
                            {
                                snap.GpuPowerW = val; anyInNs = true;
                            }
                            else if (sType == "SmallData" && snap.GpuVramUsedGB <= 0.001 &&
                                     name.IndexOf("Memory Used", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                snap.GpuVramUsedGB = val / 1024.0; anyInNs = true;
                            }
                        }
                    }
                    if (anyInNs)
                    {
                        source = ns.Contains("Libre") ? "LHM" : "OHM";
                        return true;
                    }
                }
                catch { }
            }

            // 2. Try HWiNFO64 shared memory
            try
            {
                using (var mmf = MemoryMappedFile.OpenExisting(@"Global\HWiNFO_SENS_SM2"))
                using (var acc = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read))
                {
                    uint sig = acc.ReadUInt32(0);
                    if (sig == 0x53695748)
                    {
                        uint readingOff = acc.ReadUInt32(28);
                        uint readingSize = acc.ReadUInt32(32);
                        uint readingCount = acc.ReadUInt32(36);
                        byte[] labelBuf = new byte[128];
                        bool anyHw = false;
                        for (uint i = 0; i < readingCount && i < 640; i++)
                        {
                            long pos = readingOff + (long)i * readingSize;
                            uint rType = acc.ReadUInt32(pos);
                            acc.ReadArray(pos + 12, labelBuf, 0, 128);
                            string lbl = Encoding.ASCII.GetString(labelBuf).Split('\0')[0];
                            if (lbl.IndexOf("GPU", StringComparison.OrdinalIgnoreCase) < 0) continue;

                            double val = acc.ReadDouble(pos + 284);
                            if (rType == 1 && !snap.GpuTempC.HasValue && val > 5 && val < 125 &&
                                (lbl.IndexOf("Temperature", StringComparison.OrdinalIgnoreCase) >= 0 || lbl.IndexOf("Core", StringComparison.OrdinalIgnoreCase) >= 0))
                            {
                                snap.GpuTempC = val; anyHw = true;
                            }
                            else if (rType == 7 && snap.GpuLoadPercent <= 0.01 &&
                                     (lbl.IndexOf("Core Load", StringComparison.OrdinalIgnoreCase) >= 0 || lbl.IndexOf("Utilization", StringComparison.OrdinalIgnoreCase) >= 0))
                            {
                                snap.GpuLoadPercent = Math.Max(0, Math.Min(100, val)); anyHw = true;
                            }
                            else if (rType == 6 && snap.GpuClockMHz <= 0.1 && lbl.IndexOf("Clock", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                snap.GpuClockMHz = val; anyHw = true;
                            }
                            else if (rType == 5 && snap.GpuPowerW <= 0.1 && lbl.IndexOf("Power", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                snap.GpuPowerW = val; anyHw = true;
                            }
                        }
                        if (anyHw) { source = "HWiNFO64"; return true; }
                    }
                }
            }
            catch { }

            return false;
        }

        private static bool MatchesVendorParent(string parent, string vendorHint)
        {
            if (vendorHint == "AMD") return parent.IndexOf("amd", StringComparison.OrdinalIgnoreCase) >= 0 || parent.IndexOf("ati", StringComparison.OrdinalIgnoreCase) >= 0;
            if (vendorHint == "Intel") return parent.IndexOf("intel", StringComparison.OrdinalIgnoreCase) >= 0;
            if (vendorHint == "NVIDIA") return parent.IndexOf("nvidia", StringComparison.OrdinalIgnoreCase) >= 0;
            return true;
        }

        private void SampleDisk(TelemetrySnapshot snap)
        {
            DateTime now = DateTime.UtcNow;
            if ((now - _prevDiskTime).TotalSeconds >= 5.0)
            {
                _prevDiskTime = now;
                try
                {
                    string root = Path.GetPathRoot(Environment.SystemDirectory);
                    var di = new DriveInfo(root);
                    if (di.IsReady && di.TotalSize > 0)
                        _cachedDiskUsedPercent = 100.0 * (di.TotalSize - di.AvailableFreeSpace) / di.TotalSize;
                }
                catch { }
            }
            snap.DiskUsedPercent = _cachedDiskUsedPercent;
        }

        private void SampleNetwork(TelemetrySnapshot snap)
        {
            try
            {
                long rx = 0, tx = 0;
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    var st = ni.GetIPv4Statistics();
                    rx += st.BytesReceived;
                    tx += st.BytesSent;
                }
                DateTime now = DateTime.UtcNow;
                if (_prevNetTime != DateTime.MinValue)
                {
                    double dt = (now - _prevNetTime).TotalSeconds;
                    if (dt > 0.05)
                    {
                        snap.NetDownKBps = Math.Max(0, (rx - _prevRxBytes) / 1024.0 / dt);
                        snap.NetUpKBps = Math.Max(0, (tx - _prevTxBytes) / 1024.0 / dt);
                    }
                }
                _prevRxBytes = rx;
                _prevTxBytes = tx;
                _prevNetTime = now;
            }
            catch { }
        }

        private static double? TryReadCpuTemp(bool allowAcpiFallback, out string source)
        {
            source = "None";

            // 1. Try LibreHardwareMonitor / OpenHardwareMonitor WMI
            foreach (string ns in new[] { @"root\LibreHardwareMonitor", @"root\OpenHardwareMonitor" })
            {
                try
                {
                    using (var s = new ManagementObjectSearcher(ns, "SELECT Name, SensorType, Value FROM Sensor WHERE SensorType='Temperature'"))
                    {
                        foreach (ManagementObject o in s.Get())
                        {
                            string name = (o["Name"] ?? "").ToString();
                            if (name.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                name.IndexOf("Package", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                name.IndexOf("Tctl", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                source = ns.Contains("Libre") ? "LibreHardwareMonitor" : "OpenHardwareMonitor";
                                return Convert.ToDouble(o["Value"]);
                            }
                        }
                    }
                }
                catch { }
            }

            // 2. Try HWiNFO64 shared memory if running
            try
            {
                using (var mmf = MemoryMappedFile.OpenExisting(@"Global\HWiNFO_SENS_SM2"))
                using (var acc = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read))
                {
                    uint sig = acc.ReadUInt32(0);
                    if (sig == 0x53695748)
                    {
                        uint readingOff = acc.ReadUInt32(28);
                        uint readingSize = acc.ReadUInt32(32);
                        uint readingCount = acc.ReadUInt32(36);
                        byte[] labelBuf = new byte[128];
                        for (uint i = 0; i < readingCount && i < 512; i++)
                        {
                            long pos = readingOff + (long)i * readingSize;
                            uint rType = acc.ReadUInt32(pos);
                            if (rType == 1)
                            {
                                acc.ReadArray(pos + 12, labelBuf, 0, 128);
                                string lbl = Encoding.ASCII.GetString(labelBuf).Split('\0')[0];
                                if (lbl.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    lbl.IndexOf("Package", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    lbl.IndexOf("Tctl", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    double val = acc.ReadDouble(pos + 284);
                                    if (val > 5 && val < 125)
                                    {
                                        source = "HWiNFO64";
                                        return val;
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch { }

            // 3. Optional ACPI thermal zone fallback
            if (allowAcpiFallback)
            {
                try
                {
                    using (var s = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature"))
                    {
                        foreach (ManagementObject o in s.Get())
                        {
                            double k10 = Convert.ToDouble(o["CurrentTemperature"]);
                            double c = (k10 / 10.0) - 273.15;
                            if (c > 5 && c < 120)
                            {
                                source = "ACPI WMI";
                                return c;
                            }
                        }
                    }
                }
                catch { }
            }

            return null;
        }

        private static string ShortenCpuName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "CPU";
            name = name.Replace("(R)", "").Replace("(TM)", "").Replace("CPU", "").Replace("Processor", "");
            while (name.Contains("  ")) name = name.Replace("  ", " ");
            return name.Trim();
        }

        private static string ShortenGpuName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "GPU";
            name = name.Replace("NVIDIA GeForce ", "")
                       .Replace("AMD Radeon ", "RX ")
                       .Replace("Intel(R) ", "Intel ")
                       .Replace("(TM)", "")
                       .Replace("(R)", "");
            while (name.Contains("  ")) name = name.Replace("  ", " ");
            return name.Trim();
        }

        public void Dispose()
        {
            if (_cpuCounter != null) { _cpuCounter.Dispose(); _cpuCounter = null; }
            if (_cpuPerfCounter != null) { _cpuPerfCounter.Dispose(); _cpuPerfCounter = null; }
            if (_nvmlInitialized)
            {
                try { nvmlShutdown(); } catch { }
                _nvmlInitialized = false;
            }
        }
    }
}
