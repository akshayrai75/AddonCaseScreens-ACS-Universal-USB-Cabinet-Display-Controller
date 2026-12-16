using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Ports;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace AntDisplay
{
    /// <summary>
    /// Base helper shared by non-WCH transports to keep properties and hex parsing uniform.
    /// </summary>
    public abstract class BaseTransport : IDisplayTransport
    {
        protected readonly object _ioLock = new object();

        public abstract DriverKind Kind { get; }
        public string DevicePath { get; protected set; }
        public string ModelName { get; protected set; }
        public string FirmwareVersion { get; protected set; }
        public int DetectedWidth { get; protected set; }
        public int DetectedHeight { get; protected set; }
        public byte LastAckByte2 { get; protected set; }
        public string LastAckHex { get; protected set; }
        public string LastCmdReplyHex { get; protected set; }
        public string LastError { get; protected set; }
        public abstract bool IsConnected { get; }

        public abstract bool Connect(string targetPath = null, DeviceProfile profile = null);
        public abstract void Disconnect();
        public virtual void SetBrightness(byte brightness) { }
        public virtual void ResetTransfer() { }
        public virtual void ClearScreen() { }
        public virtual byte[] SendCommand(byte cmd, byte arg, bool readReply = true) { return null; }
        public abstract bool SendBitmap(Bitmap bmp, FrameSyncOptions opts);

        public void Dispose() { Disconnect(); }

        protected static byte[] ParseHexBytes(string hex)
        {
            if (string.IsNullOrWhiteSpace(hex)) return new byte[0];
            string clean = hex.Replace("-", "").Replace(" ", "").Trim();
            if ((clean.Length % 2) != 0) return new byte[0];
            byte[] res = new byte[clean.Length / 2];
            for (int i = 0; i < res.Length; i++)
                res[i] = Convert.ToByte(clean.Substring(i * 2, 2), 16);
            return res;
        }
    }

    /// <summary>
    /// USB Serial (CDC / CH340) transport supporting Turing Smart Screen Rev A/B style 6-byte commands
    /// and full-frame RGB565_LE / JPEG streaming over COM ports.
    /// </summary>
    public class SerialTuringTransport : BaseTransport
    {
        private SerialPort _port;
        private DeviceProfile _profile;

        public override DriverKind Kind { get { return DriverKind.SerialTuring; } }
        public override bool IsConnected { get { return _port != null && _port.IsOpen; } }

        public override bool Connect(string targetPath = null, DeviceProfile profile = null)
        {
            lock (_ioLock)
            {
                Disconnect();
                _profile = profile;
                LastError = null;
                DetectedWidth = profile != null && profile.Width > 0 ? profile.Width : 320;
                DetectedHeight = profile != null && profile.Height > 0 ? profile.Height : 480;
                ModelName = profile != null ? profile.Name : "USB Serial LCD";
                FirmwareVersion = "Serial";

                string comPort = ExtractComPort(targetPath);
                if (string.IsNullOrEmpty(comPort))
                {
                    var ports = SerialPort.GetPortNames();
                    foreach (var p in ports)
                    {
                        if (!string.Equals(p, "COM1", StringComparison.OrdinalIgnoreCase))
                        {
                            comPort = p;
                            break;
                        }
                    }
                    if (string.IsNullOrEmpty(comPort) && ports.Length > 0) comPort = ports[0];
                }

                if (string.IsNullOrEmpty(comPort))
                {
                    LastError = "No USB Serial (COM) display port found.";
                    return false;
                }

                try
                {
                    int baud = profile != null && profile.BaudRate > 0 ? profile.BaudRate : 115200;
                    _port = new SerialPort(comPort, baud, Parity.None, 8, StopBits.One)
                    {
                        DtrEnable = true,
                        RtsEnable = true,
                        ReadTimeout = 300,
                        WriteTimeout = 2000,
                        WriteBufferSize = 65536
                    };
                    _port.Open();
                    DevicePath = comPort;

                    // Send HELLO (0x45 / 69) or Reset (101)
                    SendTuringCmd6(101, 0, 0, 0, 0);
                    Thread.Sleep(50);
                    return true;
                }
                catch (Exception ex)
                {
                    LastError = "Serial open failed (" + comPort + "): " + ex.Message;
                    Disconnect();
                    return false;
                }
            }
        }

        private static string ExtractComPort(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return null;
            var m = Regex.Match(input, @"COM\d+", RegexOptions.IgnoreCase);
            return m.Success ? m.Value.ToUpperInvariant() : input.Trim();
        }

        public override void Disconnect()
        {
            lock (_ioLock)
            {
                if (_port != null)
                {
                    try { if (_port.IsOpen) _port.Close(); } catch { }
                    try { _port.Dispose(); } catch { }
                    _port = null;
                }
            }
        }

        private void SendTuringCmd6(byte cmd, int x, int y, int ex, int ey)
        {
            if (!IsConnected) return;
            byte[] buf = new byte[6];
            buf[0] = (byte)(x >> 2);
            buf[1] = (byte)(((x & 3) << 6) + (y >> 4));
            buf[2] = (byte)(((y & 15) << 4) + (ex >> 6));
            buf[3] = (byte)(((ex & 63) << 2) + (ey >> 8));
            buf[4] = (byte)(ey & 255);
            buf[5] = cmd;
            _port.Write(buf, 0, 6);
            LastCmdReplyHex = BitConverter.ToString(buf);
        }

        public override void SetBrightness(byte brightness)
        {
            lock (_ioLock)
            {
                if (!IsConnected) return;
                // Rev A/B brightness cmd (110) maps 0..255
                try { SendTuringCmd6(110, brightness, 0, 0, 0); } catch { }
            }
        }

        public override void ResetTransfer()
        {
            lock (_ioLock)
            {
                try { SendTuringCmd6(101, 0, 0, 0, 0); } catch { }
            }
        }

        public override void ClearScreen()
        {
            lock (_ioLock)
            {
                try { SendTuringCmd6(102, 0, 0, 0, 0); } catch { }
            }
        }

        public override bool SendBitmap(Bitmap bmp, FrameSyncOptions opts)
        {
            lock (_ioLock)
            {
                if (!IsConnected) return false;
                try
                {
                    int w = opts.PanelWidth > 0 ? opts.PanelWidth : DetectedWidth;
                    int h = opts.PanelHeight > 0 ? opts.PanelHeight : DetectedHeight;
                    PixelWireFormat fmt = opts.WireFormat == PixelWireFormat.Jpeg ? PixelWireFormat.Jpeg : PixelWireFormat.Rgb565Le;
                    byte[] payload = BitmapCodec.BitmapToWireBytes(bmp, fmt, opts.VerticalFlip, w, h, opts.JpegQuality);

                    // DISPLAY_BITMAP (197) header across full panel (0, 0, w-1, h-1)
                    SendTuringCmd6(197, 0, 0, w - 1, h - 1);
                    int block = Math.Max(512, opts.WriteBlockSize);
                    for (int off = 0; off < payload.Length; off += block)
                    {
                        int len = Math.Min(block, payload.Length - off);
                        _port.Write(payload, off, len);
                        if (opts.InterBlockDelayMs > 0) Thread.Sleep(opts.InterBlockDelayMs);
                    }
                    LastAckByte2 = 0x00;
                    LastAckHex = string.Format("Serial {0} bytes ({1})", payload.Length, fmt);
                    return true;
                }
                catch (Exception ex)
                {
                    LastError = "Serial write failed: " + ex.Message;
                    return false;
                }
            }
        }
    }

    /// <summary>
    /// Generic WinUSB Bulk OUT/IN driver for custom vendor USB displays.
    /// Sends optional profile HeaderHex followed by raw pixels (BGR24/RGB565) or compressed JPEG.
    /// </summary>
    public class GenericWinUsbTransport : BaseTransport
    {
        private SafeFileHandle _devHandle;
        private IntPtr _winUsbHandle = IntPtr.Zero;
        private byte _epOut = 0x01;
        private byte _epIn = 0x81;
        private byte[] _frameHeader = new byte[0];

        public override DriverKind Kind { get { return DriverKind.GenericWinUsbBulk; } }
        public override bool IsConnected { get { return _winUsbHandle != IntPtr.Zero && _devHandle != null && !_devHandle.IsInvalid && !_devHandle.IsClosed; } }

        public override bool Connect(string targetPath = null, DeviceProfile profile = null)
        {
            lock (_ioLock)
            {
                Disconnect();
                LastError = null;
                DetectedWidth = profile != null && profile.Width > 0 ? profile.Width : 480;
                DetectedHeight = profile != null && profile.Height > 0 ? profile.Height : 480;
                ModelName = profile != null ? profile.Name : "Generic WinUSB Bulk LCD";
                FirmwareVersion = "WinUSB";

                if (profile != null)
                {
                    if (profile.EpOut > 0) _epOut = (byte)profile.EpOut;
                    if (profile.EpIn > 0) _epIn = (byte)profile.EpIn;
                    _frameHeader = ParseHexBytes(profile.HeaderHex);
                }

                var paths = new List<string>();
                if (!string.IsNullOrEmpty(targetPath))
                {
                    paths.Add(targetPath);
                }
                else
                {
                    Guid guid = WinUsbNative.UsbDeviceGuid;
                    if (profile != null && !string.IsNullOrEmpty(profile.InterfaceGuid))
                    {
                        Guid g;
                        if (Guid.TryParse(profile.InterfaceGuid, out g)) guid = g;
                    }
                    string vid = profile != null && profile.Vid != "*" && profile.Vid != "0000" ? profile.Vid.ToLowerInvariant() : "";
                    string pid = profile != null && profile.Pid != "*" && profile.Pid != "0000" ? profile.Pid.ToLowerInvariant() : "";
                    foreach (string p in WinUsbNative.EnumerateDevicePaths(guid))
                    {
                        string l = p.ToLowerInvariant();
                        if ((string.IsNullOrEmpty(vid) || l.Contains("vid_" + vid)) &&
                            (string.IsNullOrEmpty(pid) || l.Contains("pid_" + pid)))
                            paths.Add(p);
                    }
                }

                if (paths.Count == 0)
                {
                    LastError = "Generic WinUSB device not found (check VID/PID in devices\\profiles.json).";
                    return false;
                }

                foreach (string path in paths)
                {
                    SafeFileHandle fh = WinUsbNative.CreateFile(
                        path,
                        WinUsbNative.GENERIC_READ | WinUsbNative.GENERIC_WRITE,
                        WinUsbNative.FILE_SHARE_READ | WinUsbNative.FILE_SHARE_WRITE,
                        IntPtr.Zero,
                        WinUsbNative.OPEN_EXISTING,
                        WinUsbNative.FILE_FLAG_OVERLAPPED,
                        IntPtr.Zero);

                    if (fh == null || fh.IsInvalid)
                    {
                        LastError = "CreateFile failed (Win32 error " + Marshal.GetLastWin32Error() + ").";
                        if (fh != null) fh.Dispose();
                        continue;
                    }

                    IntPtr winUsb;
                    if (!WinUsbNative.WinUsb_Initialize(fh, out winUsb))
                    {
                        LastError = "WinUsb_Initialize failed (Win32 error " + Marshal.GetLastWin32Error() + ").";
                        fh.Dispose();
                        continue;
                    }

                    uint timeout = 2000;
                    WinUsbNative.WinUsb_SetPipePolicy(winUsb, _epOut, WinUsbNative.PIPE_TRANSFER_TIMEOUT, 4, ref timeout);
                    _devHandle = fh;
                    _winUsbHandle = winUsb;
                    DevicePath = path;
                    return true;
                }
                return false;
            }
        }

        public override void Disconnect()
        {
            lock (_ioLock)
            {
                if (_winUsbHandle != IntPtr.Zero) { try { WinUsbNative.WinUsb_Free(_winUsbHandle); } catch { } _winUsbHandle = IntPtr.Zero; }
                if (_devHandle != null) { try { _devHandle.Dispose(); } catch { } _devHandle = null; }
            }
        }

        public override bool SendBitmap(Bitmap bmp, FrameSyncOptions opts)
        {
            lock (_ioLock)
            {
                if (!IsConnected) return false;
                byte[] payload = BitmapCodec.BitmapToWireBytes(bmp, opts.WireFormat, opts.VerticalFlip, opts.PanelWidth, opts.PanelHeight, opts.JpegQuality);
                byte[] frame = payload;
                if (_frameHeader.Length > 0)
                {
                    frame = new byte[_frameHeader.Length + payload.Length];
                    Buffer.BlockCopy(_frameHeader, 0, frame, 0, _frameHeader.Length);
                    Buffer.BlockCopy(payload, 0, frame, _frameHeader.Length, payload.Length);
                }

                int block = Math.Max(512, opts.WriteBlockSize);
                string err;
                for (int off = 0; off < frame.Length; off += block)
                {
                    int len = Math.Min(block, frame.Length - off);
                    if (!WinUsbNative.WritePipeSync(_winUsbHandle, _epOut, frame, off, len, 2000, out err))
                    {
                        LastError = err;
                        return false;
                    }
                    if (opts.InterBlockDelayMs > 0) Thread.Sleep(opts.InterBlockDelayMs);
                }
                LastAckHex = string.Format("WinUSB {0} bytes ({1})", frame.Length, opts.WireFormat);
                return true;
            }
        }
    }

    /// <summary>
    /// USB HID display transport using standard Windows hid.dll / WriteFile output reports.
    /// Useful for driverless HID-based case screens and AIO pump displays.
    /// </summary>
    public class HidImageTransport : BaseTransport
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct HIDD_ATTRIBUTES
        {
            public int Size;
            public ushort VendorID;
            public ushort ProductID;
            public ushort VersionNumber;
        }

        [DllImport("hid.dll", SetLastError = true)]
        public static extern void HidD_GetHidGuid(out Guid hidGuid);

        [DllImport("hid.dll", SetLastError = true)]
        public static extern bool HidD_GetAttributes(SafeFileHandle hidDeviceObject, ref HIDD_ATTRIBUTES attributes);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WriteFile(SafeFileHandle hFile, byte[] lpBuffer, uint nNumberOfBytesToWrite, out uint lpNumberOfBytesWritten, IntPtr lpOverlapped);

        private SafeFileHandle _hidHandle;
        private int _reportSize = 64;
        private byte[] _frameHeader = new byte[0];

        public override DriverKind Kind { get { return DriverKind.HidImage; } }
        public override bool IsConnected { get { return _hidHandle != null && !_hidHandle.IsInvalid && !_hidHandle.IsClosed; } }

        public override bool Connect(string targetPath = null, DeviceProfile profile = null)
        {
            lock (_ioLock)
            {
                Disconnect();
                LastError = null;
                DetectedWidth = profile != null && profile.Width > 0 ? profile.Width : 320;
                DetectedHeight = profile != null && profile.Height > 0 ? profile.Height : 320;
                ModelName = profile != null ? profile.Name : "USB HID Display";
                FirmwareVersion = "HID";

                if (profile != null)
                {
                    if (profile.ReportSize > 1) _reportSize = profile.ReportSize;
                    _frameHeader = ParseHexBytes(profile.HeaderHex);
                }

                var paths = new List<string>();
                if (!string.IsNullOrEmpty(targetPath))
                {
                    paths.Add(targetPath);
                }
                else
                {
                    Guid hidGuid;
                    HidD_GetHidGuid(out hidGuid);
                    string vid = profile != null && profile.Vid != "*" && profile.Vid != "0000" ? profile.Vid.ToLowerInvariant() : "";
                    string pid = profile != null && profile.Pid != "*" && profile.Pid != "0000" ? profile.Pid.ToLowerInvariant() : "";
                    foreach (string p in WinUsbNative.EnumerateDevicePaths(hidGuid))
                    {
                        string l = p.ToLowerInvariant();
                        if ((string.IsNullOrEmpty(vid) || l.Contains("vid_" + vid)) &&
                            (string.IsNullOrEmpty(pid) || l.Contains("pid_" + pid)))
                            paths.Add(p);
                    }
                }

                if (paths.Count == 0)
                {
                    LastError = "Matching USB HID display not found.";
                    return false;
                }

                foreach (string path in paths)
                {
                    SafeFileHandle fh = WinUsbNative.CreateFile(
                        path,
                        WinUsbNative.GENERIC_READ | WinUsbNative.GENERIC_WRITE,
                        WinUsbNative.FILE_SHARE_READ | WinUsbNative.FILE_SHARE_WRITE,
                        IntPtr.Zero,
                        WinUsbNative.OPEN_EXISTING,
                        0,
                        IntPtr.Zero);

                    if (fh != null && !fh.IsInvalid)
                    {
                        _hidHandle = fh;
                        DevicePath = path;
                        return true;
                    }
                    if (fh != null) fh.Dispose();
                }

                LastError = "Unable to open HID device (Win32 error " + Marshal.GetLastWin32Error() + ").";
                return false;
            }
        }

        public override void Disconnect()
        {
            lock (_ioLock)
            {
                if (_hidHandle != null) { try { _hidHandle.Dispose(); } catch { } _hidHandle = null; }
            }
        }

        public override bool SendBitmap(Bitmap bmp, FrameSyncOptions opts)
        {
            lock (_ioLock)
            {
                if (!IsConnected) return false;
                byte[] payload = BitmapCodec.BitmapToWireBytes(bmp, opts.WireFormat, opts.VerticalFlip, opts.PanelWidth, opts.PanelHeight, opts.JpegQuality);
                int chunkCap = Math.Max(16, _reportSize - 1);
                byte[] report = new byte[_reportSize];

                // First optional header packet if configured
                if (_frameHeader.Length > 0)
                {
                    Array.Clear(report, 0, report.Length);
                    report[0] = 0x00;
                    Buffer.BlockCopy(_frameHeader, 0, report, 1, Math.Min(chunkCap, _frameHeader.Length));
                    uint written;
                    WriteFile(_hidHandle, report, (uint)report.Length, out written, IntPtr.Zero);
                }

                for (int off = 0; off < payload.Length; off += chunkCap)
                {
                    Array.Clear(report, 0, report.Length);
                    report[0] = 0x00; // Report ID
                    int len = Math.Min(chunkCap, payload.Length - off);
                    Buffer.BlockCopy(payload, off, report, 1, len);
                    uint written;
                    if (!WriteFile(_hidHandle, report, (uint)report.Length, out written, IntPtr.Zero))
                    {
                        LastError = "HID WriteFile failed: " + Marshal.GetLastWin32Error();
                        return false;
                    }
                }
                LastAckHex = string.Format("HID {0} bytes ({1})", payload.Length, opts.WireFormat);
                return true;
            }
        }
    }

    public static class ProfileStore
    {
        public static List<DeviceProfile> LoadProfiles(string baseDir)
        {
            string path = Path.Combine(baseDir ?? Environment.CurrentDirectory, "devices", "profiles.json");
            if (File.Exists(path))
            {
                try
                {
                    var js = new JavaScriptSerializer();
                    var list = js.Deserialize<List<DeviceProfile>>(File.ReadAllText(path));
                    if (list != null && list.Count > 0) return list;
                }
                catch { }
            }
            return new List<DeviceProfile> { new DeviceProfile() };
        }

        public static DriverKind ParseDriverKind(string name)
        {
            DriverKind k;
            return Enum.TryParse(name ?? "", true, out k) ? k : DriverKind.WchWinUsb;
        }

        public static PixelWireFormat ParseWireFormat(string name)
        {
            PixelWireFormat f;
            return Enum.TryParse(name ?? "", true, out f) ? f : PixelWireFormat.Bgr24;
        }
    }

    public static class TransportFactory
    {
        private static readonly Dictionary<DriverKind, Func<IDisplayTransport>> _creators =
            new Dictionary<DriverKind, Func<IDisplayTransport>>
            {
                { DriverKind.WchWinUsb, () => new WchWinUsbTransport() },
                { DriverKind.SerialTuring, () => new SerialTuringTransport() },
                { DriverKind.GenericWinUsbBulk, () => new GenericWinUsbTransport() },
                { DriverKind.HidImage, () => new HidImageTransport() }
            };

        public static IDisplayTransport Create(DriverKind kind)
        {
            Func<IDisplayTransport> factory;
            if (_creators.TryGetValue(kind, out factory))
                return factory();
            return new WchWinUsbTransport();
        }
    }

    public static class DeviceDiscovery
    {
        public static string GetInstanceKey(string devicePathOrPort)
        {
            if (string.IsNullOrEmpty(devicePathOrPort)) return "";
            string[] parts = devicePathOrPort.Split('#');
            if (parts.Length >= 3)
                return string.Join("#", parts, 0, 3);
            return devicePathOrPort;
        }

        /// <summary>
        /// Scans WinUSB interfaces, USB Serial COM ports, and USB HID devices, matching against profiles.json
        /// and querying WCH hardware on first run to determine native panel resolution.
        /// </summary>
        public static List<DiscoveredDevice> ScanConnectedDisplays(List<DeviceProfile> profiles, bool probeHardwareResolution)
        {
            var found = new List<DiscoveredDevice>();
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Scan WinUSB interfaces declared in profiles + standard USB device class
            var guids = new List<Guid> { WchWinUsbTransport.DefaultTurzxGuid, WinUsbNative.UsbDeviceGuid };
            foreach (var p in profiles)
            {
                Guid g;
                if (!string.IsNullOrEmpty(p.InterfaceGuid) && Guid.TryParse(p.InterfaceGuid, out g) && !guids.Contains(g))
                    guids.Add(g);
            }

            foreach (var g in guids)
            {
                foreach (string devPath in WinUsbNative.EnumerateDevicePaths(g))
                {
                    if (!seenPaths.Add(GetInstanceKey(devPath))) continue;
                    string vid, pid;
                    WinUsbNative.ExtractVidPid(devPath, out vid, out pid);
                    if (string.IsNullOrEmpty(vid)) continue;

                    DeviceProfile match = MatchProfile(profiles, DriverKind.WchWinUsb, vid, pid)
                                       ?? MatchProfile(profiles, DriverKind.GenericWinUsbBulk, vid, pid);
                    if (match == null) continue;

                    DriverKind drv = ProfileStore.ParseDriverKind(match.Driver);
                    int w = match.Width;
                    int h = match.Height;
                    string model = match.Name;

                    if (probeHardwareResolution && drv == DriverKind.WchWinUsb)
                    {
                        using (var probe = new WchWinUsbTransport())
                        {
                            if (probe.Connect(devPath, match))
                            {
                                if (probe.DetectedWidth > 0 && probe.DetectedHeight > 0)
                                {
                                    w = probe.DetectedWidth;
                                    h = probe.DetectedHeight;
                                }
                                if (!string.IsNullOrEmpty(probe.ModelName))
                                    model = probe.ModelName;
                            }
                        }
                    }

                    found.Add(new DiscoveredDevice
                    {
                        Driver = drv,
                        DisplayName = model,
                        Vid = vid,
                        Pid = pid,
                        DevicePathOrPort = devPath,
                        MatchedProfile = match,
                        DetectedWidth = w,
                        DetectedHeight = h,
                        DetectedModel = model
                    });
                }
            }

            // 2. Scan USB Serial COM ports (Turing / CH340 / CDC displays)
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT Name, PNPDeviceID FROM Win32_PnPEntity WHERE Name LIKE '%(COM%'"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        string name = (obj["Name"] ?? "").ToString();
                        string pnp = (obj["PNPDeviceID"] ?? "").ToString();
                        var m = Regex.Match(name, @"\((COM\d+)\)", RegexOptions.IgnoreCase);
                        if (!m.Success) continue;
                        string port = m.Groups[1].Value.ToUpperInvariant();
                        string vid, pid;
                        WinUsbNative.ExtractVidPid(pnp, out vid, out pid);
                        DeviceProfile match = MatchProfile(profiles, DriverKind.SerialTuring, vid, pid);
                        if (match != null && seenPaths.Add(port))
                        {
                            found.Add(new DiscoveredDevice
                            {
                                Driver = DriverKind.SerialTuring,
                                DisplayName = match.Name + " (" + port + ")",
                                Vid = vid,
                                Pid = pid,
                                DevicePathOrPort = port,
                                MatchedProfile = match,
                                DetectedWidth = match.Width,
                                DetectedHeight = match.Height,
                                DetectedModel = match.Name
                            });
                        }
                    }
                }
            }
            catch { }

            // 3. Scan HID devices matching explicit HID profile VID/PIDs
            try
            {
                Guid hidGuid;
                HidImageTransport.HidD_GetHidGuid(out hidGuid);
                foreach (string devPath in WinUsbNative.EnumerateDevicePaths(hidGuid))
                {
                    if (!seenPaths.Add(devPath)) continue;
                    string vid, pid;
                    WinUsbNative.ExtractVidPid(devPath, out vid, out pid);
                    DeviceProfile match = MatchProfile(profiles, DriverKind.HidImage, vid, pid);
                    if (match != null && match.Vid != "0000")
                    {
                        found.Add(new DiscoveredDevice
                        {
                            Driver = DriverKind.HidImage,
                            DisplayName = match.Name,
                            Vid = vid,
                            Pid = pid,
                            DevicePathOrPort = devPath,
                            MatchedProfile = match,
                            DetectedWidth = match.Width,
                            DetectedHeight = match.Height,
                            DetectedModel = match.Name
                        });
                    }
                }
            }
            catch { }

            return found;
        }

        public static DeviceProfile MatchProfile(List<DeviceProfile> profiles, DriverKind kind, string vid, string pid)
        {
            DeviceProfile wildcard = null;
            foreach (var p in profiles)
            {
                if (ProfileStore.ParseDriverKind(p.Driver) != kind) continue;
                if (!string.Equals(p.Vid, vid, StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(p.Pid, pid, StringComparison.OrdinalIgnoreCase)) return p;
                if (p.Pid == "*") wildcard = p;
            }
            return wildcard;
        }
    }
}
