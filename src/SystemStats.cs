using System;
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

        private bool _nvmlReady = false;
        private IntPtr _nvmlDevice = IntPtr.Zero;
        private string _gpuName = "GPU";

        private long _prevRxBytes = 0;
        private long _prevTxBytes = 0;
        private DateTime _prevNetTime = DateTime.MinValue;
        private DateTime _prevDiskTime = DateTime.MinValue;
        private double _cachedDiskUsedPercent = 0;

        public bool IsAdmin { get; private set; }

        #region Win32 Memory & NVML P/Invoke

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

            try
            {
                if (nvmlInit_v2() == 0)
                {
                    uint count;
                    if (nvmlDeviceGetCount_v2(out count) == 0 && count > 0)
                    {
                        if (nvmlDeviceGetHandleByIndex_v2(0, out _nvmlDevice) == 0)
                        {
                            _nvmlReady = true;
                            var sb = new StringBuilder(96);
                            if (nvmlDeviceGetName(_nvmlDevice, sb, 96) == 0)
                                _gpuName = sb.ToString();
                        }
                    }
                }
            }
            catch { _nvmlReady = false; }
        }

        public TelemetrySnapshot Sample()
        {
            var snap = new TelemetrySnapshot
            {
                IsAdmin = IsAdmin,
                CpuName = ShortenCpuName(_cpuName),
                GpuName = _gpuName.Replace("NVIDIA GeForce ", ""),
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
            snap.CpuTempC = TryReadCpuTemp(out tempSrc);
            snap.CpuTempSource = tempSrc;

            if (_nvmlReady && _nvmlDevice != IntPtr.Zero)
            {
                try
                {
                    uint t;
                    if (nvmlDeviceGetTemperature(_nvmlDevice, 0, out t) == 0)
                        snap.GpuTempC = t;
                    NvmlUtilization util;
                    if (nvmlDeviceGetUtilizationRates(_nvmlDevice, out util) == 0)
                        snap.GpuLoadPercent = util.gpu;
                    NvmlMemory mem;
                    if (nvmlDeviceGetMemoryInfo(_nvmlDevice, out mem) == 0)
                    {
                        snap.GpuVramUsedGB = mem.used / (1024.0 * 1024.0 * 1024.0);
                        snap.GpuVramTotalGB = mem.total / (1024.0 * 1024.0 * 1024.0);
                    }
                    uint clk;
                    if (nvmlDeviceGetClockInfo(_nvmlDevice, 0, out clk) == 0)
                        snap.GpuClockMHz = clk;
                    uint mw;
                    if (nvmlDeviceGetPowerUsage(_nvmlDevice, out mw) == 0)
                        snap.GpuPowerW = mw / 1000.0;
                }
                catch { }
            }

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

        private static double? TryReadCpuTemp(out string source)
        {
            source = "None";

            // 1. Try LibreHardwareMonitor / OpenHardwareMonitor WMI if user runs either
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
                    if (sig == 0x53695748) // 'HWiS'
                    {
                        uint readingOff = acc.ReadUInt32(28);
                        uint readingSize = acc.ReadUInt32(32);
                        uint readingCount = acc.ReadUInt32(36);
                        byte[] labelBuf = new byte[128];
                        for (uint i = 0; i < readingCount && i < 512; i++)
                        {
                            long pos = readingOff + (long)i * readingSize;
                            uint rType = acc.ReadUInt32(pos);
                            if (rType == 1) // SENSOR_TYPE_TEMP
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

            // 3. Fallback: ACPI thermal zone (may require elevation on desktop boards)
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

            return null;
        }

        private static string ShortenCpuName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "CPU";
            name = name.Replace("(R)", "").Replace("(TM)", "").Replace("CPU", "").Replace("Processor", "");
            while (name.Contains("  ")) name = name.Replace("  ", " ");
            return name.Trim();
        }

        public void Dispose()
        {
            if (_cpuCounter != null) { _cpuCounter.Dispose(); _cpuCounter = null; }
            if (_cpuPerfCounter != null) { _cpuPerfCounter.Dispose(); _cpuPerfCounter = null; }
            if (_nvmlReady)
            {
                try { nvmlShutdown(); } catch { }
                _nvmlReady = false;
            }
        }
    }
}
