using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace AntDisplay
{
    public enum DriverKind
    {
        Auto,
        WchWinUsb,
        SerialTuring,
        GenericWinUsbBulk,
        HidImage
    }

    public enum PixelWireFormat
    {
        Bgr24,      // W*H*3 bytes
        Rgb24,      // W*H*3 bytes (R/B swapped)
        Rgb565Le,   // W*H*2 bytes (16-bit little-endian)
        Rgb565Be,   // W*H*2 bytes (16-bit big-endian)
        Jpeg        // Variable-length JPEG compressed frame
    }

    public class FrameSyncOptions
    {
        public PixelWireFormat WireFormat = PixelWireFormat.Bgr24;
        public int PanelWidth = 320;
        public int PanelHeight = 320;
        public int WriteBlockSize = 4096;
        public int InterBlockDelayMs = 0;
        public bool SendPreFrameReset = false;
        public bool SendPostFrameReset = false;
        public bool SendPre0x70 = false;
        public bool ReadAckAfterFrame = true;
        public bool ResetOnAck60 = true;
        public bool VerticalFlip = false;
        public int JpegQuality = 90;
    }

    /// <summary>
    /// JSON-serializable hardware profile describing a USB display device family.
    /// Loaded from devices\profiles.json.
    /// </summary>
    public class DeviceProfile
    {
        public string Id = "turzx-28sq-wch";
        public string Name = "TURZX / ANT Esports 28R 2.8\" Square";
        public string Driver = "WchWinUsb";
        public string Vid = "43A8";
        public string Pid = "0E64";
        public string InterfaceGuid = "12345678-1234-1344-1234-123456789abc";
        public int EpOut = 0x02;
        public int EpIn = 0x82;
        public int BaudRate = 115200;
        public int Width = 320;
        public int Height = 320;
        public string WireFormat = "Bgr24";
        public int ChunkSize = 512;
        public int ReportSize = 64;
        public string DesKeyHex = "415FD9FA134258B7";
        public string HeaderHex = "";
        public string[] SupportedResolutions = new[] { "320x320", "240x320", "240x240", "480x480" };
    }

    public class DiscoveredDevice
    {
        public DriverKind Driver;
        public string DisplayName;
        public string Vid;
        public string Pid;
        public string DevicePathOrPort;
        public DeviceProfile MatchedProfile;
        public int DetectedWidth;
        public int DetectedHeight;
        public string DetectedModel;

        public override string ToString()
        {
            return string.Format("{0} [{1}x{2}] ({3})", DisplayName, DetectedWidth, DetectedHeight, Driver);
        }
    }

    /// <summary>
    /// Common transport contract implemented by all USB/Serial/HID display drivers.
    /// Contributors can implement this interface in DisplayDrivers.cs and register it in TransportFactory.
    /// </summary>
    public interface IDisplayTransport : IDisposable
    {
        DriverKind Kind { get; }
        string DevicePath { get; }
        string ModelName { get; }
        string FirmwareVersion { get; }
        int DetectedWidth { get; }
        int DetectedHeight { get; }
        byte LastAckByte2 { get; }
        string LastAckHex { get; }
        string LastCmdReplyHex { get; }
        string LastError { get; }
        bool IsConnected { get; }

        bool Connect(string targetPath = null, DeviceProfile profile = null);
        void Disconnect();
        void SetBrightness(byte brightness);
        void ResetTransfer();
        void ClearScreen();
        byte[] SendCommand(byte cmd, byte arg, bool readReply = true);
        bool SendBitmap(Bitmap bmp, FrameSyncOptions opts);
    }

    public static class BitmapCodec
    {
        private static ImageCodecInfo _jpegCodec;

        private static ImageCodecInfo GetJpegCodec()
        {
            if (_jpegCodec != null) return _jpegCodec;
            foreach (var c in ImageCodecInfo.GetImageEncoders())
            {
                if (c.FormatID == ImageFormat.Jpeg.Guid)
                {
                    _jpegCodec = c;
                    break;
                }
            }
            return _jpegCodec;
        }

        public static byte[] BitmapToWireBytes(Bitmap bmp, PixelWireFormat format, bool verticalFlip, int targetW = 320, int targetH = 320, int jpegQuality = 90)
        {
            if (targetW <= 0) targetW = 320;
            if (targetH <= 0) targetH = 320;

            Bitmap src = bmp;
            bool ownsSrc = false;
            if (bmp.Width != targetW || bmp.Height != targetH || bmp.PixelFormat != PixelFormat.Format24bppRgb)
            {
                src = new Bitmap(targetW, targetH, PixelFormat.Format24bppRgb);
                ownsSrc = true;
                using (var g = Graphics.FromImage(src))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(bmp, 0, 0, targetW, targetH);
                }
            }

            try
            {
                if (verticalFlip)
                {
                    if (!ownsSrc)
                    {
                        src = (Bitmap)src.Clone();
                        ownsSrc = true;
                    }
                    src.RotateFlip(RotateFlipType.RotateNoneFlipY);
                }

                if (format == PixelWireFormat.Jpeg)
                {
                    using (var ms = new MemoryStream())
                    {
                        var codec = GetJpegCodec();
                        if (codec != null)
                        {
                            using (var ep = new EncoderParameters(1))
                            {
                                ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, Math.Max(20L, Math.Min(100L, (long)jpegQuality)));
                                src.Save(ms, codec, ep);
                            }
                        }
                        else
                        {
                            src.Save(ms, ImageFormat.Jpeg);
                        }
                        return ms.ToArray();
                    }
                }

                Rectangle rect = new Rectangle(0, 0, targetW, targetH);
                BitmapData bd = src.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                try
                {
                    int stride = bd.Stride;
                    int rawLen = targetW * targetH * 3;
                    byte[] bgr = new byte[rawLen];
                    if (stride == targetW * 3)
                    {
                        Marshal.Copy(bd.Scan0, bgr, 0, rawLen);
                    }
                    else
                    {
                        for (int y = 0; y < targetH; y++)
                        {
                            Marshal.Copy(new IntPtr(bd.Scan0.ToInt64() + y * stride), bgr, y * targetW * 3, targetW * 3);
                        }
                    }

                    if (format == PixelWireFormat.Bgr24)
                        return bgr;

                    if (format == PixelWireFormat.Rgb24)
                    {
                        for (int i = 0; i < bgr.Length; i += 3)
                        {
                            byte t = bgr[i];
                            bgr[i] = bgr[i + 2];
                            bgr[i + 2] = t;
                        }
                        return bgr;
                    }

                    byte[] rgb565 = new byte[targetW * targetH * 2];
                    bool bigEndian = (format == PixelWireFormat.Rgb565Be);
                    int dst = 0;
                    for (int i = 0; i < bgr.Length; i += 3)
                    {
                        byte b = bgr[i];
                        byte g = bgr[i + 1];
                        byte r = bgr[i + 2];
                        ushort val = (ushort)(((r & 0xF8) << 8) | ((g & 0xFC) << 3) | (b >> 3));
                        if (bigEndian)
                        {
                            rgb565[dst++] = (byte)(val >> 8);
                            rgb565[dst++] = (byte)(val & 0xFF);
                        }
                        else
                        {
                            rgb565[dst++] = (byte)(val & 0xFF);
                            rgb565[dst++] = (byte)(val >> 8);
                        }
                    }
                    return rgb565;
                }
                finally
                {
                    src.UnlockBits(bd);
                }
            }
            finally
            {
                if (ownsSrc) src.Dispose();
            }
        }
    }

    public static class WinUsbNative
    {
        public static readonly Guid UsbDeviceGuid = new Guid("A5DCBF10-6530-11D2-901F-00C04FB951ED");
        public const uint GENERIC_READ = 0x80000000;
        public const uint GENERIC_WRITE = 0x40000000;
        public const uint FILE_SHARE_READ = 1;
        public const uint FILE_SHARE_WRITE = 2;
        public const uint OPEN_EXISTING = 3;
        public const uint FILE_FLAG_OVERLAPPED = 0x40000000;
        public const uint DIGCF_PRESENT = 0x02;
        public const uint DIGCF_DEVICEINTERFACE = 0x10;
        public const uint PIPE_TRANSFER_TIMEOUT = 0x03;
        public const int ERROR_IO_PENDING = 997;

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVICE_INTERFACE_DATA
        {
            public uint cbSize;
            public Guid InterfaceClassGuid;
            public uint Flags;
            public IntPtr Reserved;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr deviceInterfaceDetailData, uint deviceInterfaceDetailDataSize, out uint requiredSize, IntPtr deviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

        [DllImport("winusb.dll", SetLastError = true)]
        public static extern bool WinUsb_Initialize(SafeFileHandle deviceHandle, out IntPtr interfaceHandle);

        [DllImport("winusb.dll", SetLastError = true)]
        public static extern bool WinUsb_Free(IntPtr interfaceHandle);

        [DllImport("winusb.dll", SetLastError = true)]
        public static extern bool WinUsb_SetPipePolicy(IntPtr interfaceHandle, byte pipeID, uint policyType, uint valueLength, ref uint value);

        [DllImport("winusb.dll", SetLastError = true)]
        public static extern bool WinUsb_FlushPipe(IntPtr interfaceHandle, byte pipeID);

        [DllImport("winusb.dll", SetLastError = true)]
        public static extern bool WinUsb_WritePipe(IntPtr interfaceHandle, byte pipeID, byte[] buffer, uint bufferLength, out uint lengthTransferred, ref NativeOverlapped overlapped);

        [DllImport("winusb.dll", SetLastError = true)]
        public static extern bool WinUsb_ReadPipe(IntPtr interfaceHandle, byte pipeID, byte[] buffer, uint bufferLength, out uint lengthTransferred, ref NativeOverlapped overlapped);

        [DllImport("winusb.dll", SetLastError = true)]
        public static extern bool WinUsb_GetOverlappedResult(IntPtr interfaceHandle, ref NativeOverlapped lpOverlapped, out uint lpNumberOfBytesTransferred, bool bWait);

        public static List<string> EnumerateDevicePaths(Guid interfaceGuid)
        {
            var results = new List<string>();
            IntPtr devInfo = SetupDiGetClassDevs(ref interfaceGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (devInfo == IntPtr.Zero || devInfo == new IntPtr(-1)) return results;
            try
            {
                uint index = 0;
                while (true)
                {
                    var iface = new SP_DEVICE_INTERFACE_DATA();
                    iface.cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
                    if (!SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref interfaceGuid, index, ref iface))
                        break;
                    index++;

                    uint reqSize = 0;
                    SetupDiGetDeviceInterfaceDetail(devInfo, ref iface, IntPtr.Zero, 0, out reqSize, IntPtr.Zero);
                    if (reqSize == 0) continue;

                    IntPtr detailBuf = Marshal.AllocHGlobal((int)reqSize);
                    try
                    {
                        Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                        uint unused;
                        if (SetupDiGetDeviceInterfaceDetail(devInfo, ref iface, detailBuf, reqSize, out unused, IntPtr.Zero))
                        {
                            string path = Marshal.PtrToStringUni(new IntPtr(detailBuf.ToInt64() + 4));
                            if (!string.IsNullOrEmpty(path)) results.Add(path);
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(detailBuf);
                    }
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(devInfo);
            }
            return results;
        }

        public static void ExtractVidPid(string devicePathOrId, out string vid, out string pid)
        {
            vid = "";
            pid = "";
            if (string.IsNullOrEmpty(devicePathOrId)) return;
            var mv = Regex.Match(devicePathOrId, @"vid_([0-9a-fA-F]{4})");
            var mp = Regex.Match(devicePathOrId, @"pid_([0-9a-fA-F]{4})");
            if (mv.Success) vid = mv.Groups[1].Value.ToUpperInvariant();
            if (mp.Success) pid = mp.Groups[1].Value.ToUpperInvariant();
        }

        public static bool WritePipeSync(IntPtr winUsbHandle, byte epOut, byte[] data, int offset, int length, int timeoutMs, out string errMsg)
        {
            errMsg = null;
            byte[] slice;
            if (offset == 0 && length == data.Length)
            {
                slice = data;
            }
            else
            {
                slice = new byte[length];
                Buffer.BlockCopy(data, offset, slice, 0, length);
            }

            using (var evt = new ManualResetEvent(false))
            {
                var ov = new NativeOverlapped { EventHandle = evt.SafeWaitHandle.DangerousGetHandle() };
                uint transferred;
                bool ok = WinUsb_WritePipe(winUsbHandle, epOut, slice, (uint)length, out transferred, ref ov);
                if (!ok)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != ERROR_IO_PENDING)
                    {
                        errMsg = "WinUsb_WritePipe failed: " + err;
                        return false;
                    }
                    if (!evt.WaitOne(timeoutMs))
                    {
                        errMsg = "WinUsb_WritePipe timed out";
                        return false;
                    }
                    if (!WinUsb_GetOverlappedResult(winUsbHandle, ref ov, out transferred, false))
                    {
                        errMsg = "WinUsb_GetOverlappedResult(write) failed: " + Marshal.GetLastWin32Error();
                        return false;
                    }
                }
                return transferred == length;
            }
        }

        public static byte[] ReadPipeSync(IntPtr winUsbHandle, byte epIn, int length, int timeoutMs, out uint transferred)
        {
            transferred = 0;
            WinUsb_FlushPipe(winUsbHandle, epIn);
            byte[] buf = new byte[length];
            using (var evt = new ManualResetEvent(false))
            {
                var ov = new NativeOverlapped { EventHandle = evt.SafeWaitHandle.DangerousGetHandle() };
                bool ok = WinUsb_ReadPipe(winUsbHandle, epIn, buf, (uint)length, out transferred, ref ov);
                if (!ok)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != ERROR_IO_PENDING) return null;
                    if (!evt.WaitOne(timeoutMs)) return null;
                    if (!WinUsb_GetOverlappedResult(winUsbHandle, ref ov, out transferred, false)) return null;
                }
                return buf;
            }
        }
    }

    /// <summary>
    /// WCH WinUSB display driver for TURZX / ANT Esports 28R / SAMA / Tecware / G-GEAR USB panels (VID 43A8).
    /// </summary>
    public class WchWinUsbTransport : IDisplayTransport
    {
        public const int Width = 320;
        public const int Height = 320;
        public static readonly Guid DefaultTurzxGuid = new Guid("12345678-1234-1344-1234-123456789abc");
        private static readonly byte[] DefaultDesKey = new byte[] { 0x41, 0x5F, 0xD9, 0xFA, 0x13, 0x42, 0x58, 0xB7 };

        private byte _epOut = 0x02;
        private byte _epIn = 0x82;
        private byte[] _desKey = DefaultDesKey;

        private SafeFileHandle _devHandle;
        private IntPtr _winUsbHandle = IntPtr.Zero;
        private readonly object _ioLock = new object();

        public DriverKind Kind { get { return DriverKind.WchWinUsb; } }
        public string DevicePath { get; private set; }
        public string ModelName { get; private set; }
        public string FirmwareVersion { get; private set; }
        public int DetectedWidth { get; private set; }
        public int DetectedHeight { get; private set; }
        public byte LastAckByte2 { get; private set; }
        public string LastAckHex { get; private set; }
        public string LastCmdReplyHex { get; private set; }
        public string LastError { get; private set; }
        public bool IsConnected { get { return _winUsbHandle != IntPtr.Zero && _devHandle != null && !_devHandle.IsInvalid && !_devHandle.IsClosed; } }

        public bool Connect()
        {
            return Connect(null, null);
        }

        public bool Connect(string targetPath = null, DeviceProfile profile = null)
        {
            lock (_ioLock)
            {
                DisconnectInternal();
                LastError = null;
                DetectedWidth = profile != null && profile.Width > 0 ? profile.Width : Width;
                DetectedHeight = profile != null && profile.Height > 0 ? profile.Height : Height;

                if (profile != null)
                {
                    if (profile.EpOut > 0) _epOut = (byte)profile.EpOut;
                    if (profile.EpIn > 0) _epIn = (byte)profile.EpIn;
                    if (!string.IsNullOrEmpty(profile.DesKeyHex) && profile.DesKeyHex.Length == 16)
                    {
                        var key = ParseHex(profile.DesKeyHex);
                        if (key != null && key.Length == 8) _desKey = key;
                    }
                }

                var candidates = new List<string>();
                if (!string.IsNullOrEmpty(targetPath))
                {
                    candidates.Add(targetPath);
                }
                else
                {
                    string vidFilter = (profile != null && !string.IsNullOrEmpty(profile.Vid) && profile.Vid != "*") ? profile.Vid.ToLowerInvariant() : "43a8";
                    string pidFilter = (profile != null && !string.IsNullOrEmpty(profile.Pid) && profile.Pid != "*") ? profile.Pid.ToLowerInvariant() : "";
                    Guid guid = DefaultTurzxGuid;
                    if (profile != null && !string.IsNullOrEmpty(profile.InterfaceGuid))
                    {
                        Guid parsed;
                        if (Guid.TryParse(profile.InterfaceGuid, out parsed)) guid = parsed;
                    }

                    foreach (string p in WinUsbNative.EnumerateDevicePaths(guid))
                    {
                        string l = p.ToLowerInvariant();
                        if (l.Contains("vid_" + vidFilter) && (string.IsNullOrEmpty(pidFilter) || l.Contains("pid_" + pidFilter)))
                            candidates.Add(p);
                    }
                    if (candidates.Count == 0 && guid != WinUsbNative.UsbDeviceGuid)
                    {
                        foreach (string p in WinUsbNative.EnumerateDevicePaths(WinUsbNative.UsbDeviceGuid))
                        {
                            string l = p.ToLowerInvariant();
                            if (l.Contains("vid_" + vidFilter) && (string.IsNullOrEmpty(pidFilter) || l.Contains("pid_" + pidFilter)))
                                candidates.Add(p);
                        }
                    }
                }

                if (candidates.Count == 0)
                {
                    LastError = "WCH USB display not found.";
                    return false;
                }

                foreach (string path in candidates)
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
                        int err = Marshal.GetLastWin32Error();
                        if (err == 5) LastError = "Access denied opening USB device. Close conflicting vendor software first.";
                        else if (err == 32) LastError = "USB device is in use by another program.";
                        else LastError = "CreateFile failed (Win32 error " + err + ").";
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
                    uint readTimeout = 250;
                    WinUsbNative.WinUsb_SetPipePolicy(winUsb, _epIn, WinUsbNative.PIPE_TRANSFER_TIMEOUT, 4, ref readTimeout);

                    _devHandle = fh;
                    _winUsbHandle = winUsb;
                    DevicePath = path;

                    QueryDeviceInfoInternal();
                    SendCommandInternal(0x58, 0x00, true);
                    Thread.Sleep(100);
                    return true;
                }

                return false;
            }
        }

        public void Disconnect()
        {
            lock (_ioLock) { DisconnectInternal(); }
        }

        private void DisconnectInternal()
        {
            if (_winUsbHandle != IntPtr.Zero)
            {
                try { WinUsbNative.WinUsb_Free(_winUsbHandle); } catch { }
                _winUsbHandle = IntPtr.Zero;
            }
            if (_devHandle != null)
            {
                try { _devHandle.Dispose(); } catch { }
                _devHandle = null;
            }
        }

        public void Dispose() { Disconnect(); }

        private byte[] DesTransform8(byte[] block8, bool encrypt)
        {
            using (var des = new DESCryptoServiceProvider())
            {
                des.Mode = CipherMode.ECB;
                des.Padding = PaddingMode.None;
                des.Key = _desKey;
                using (var xform = encrypt ? des.CreateEncryptor() : des.CreateDecryptor())
                    return xform.TransformFinalBlock(block8, 0, 8);
            }
        }

        private static byte[] ParseHex(string hex)
        {
            if (string.IsNullOrEmpty(hex) || (hex.Length % 2) != 0) return null;
            byte[] res = new byte[hex.Length / 2];
            for (int i = 0; i < res.Length; i++)
                res[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return res;
        }

        private bool WriteRaw(byte[] data, int offset, int length, int timeoutMs)
        {
            if (!IsConnected) return false;
            string err;
            bool ok = WinUsbNative.WritePipeSync(_winUsbHandle, _epOut, data, offset, length, timeoutMs, out err);
            if (!ok && err != null) LastError = err;
            return ok;
        }

        private byte[] ReadRaw(int length, bool decrypt, int timeoutMs)
        {
            if (!IsConnected) return null;
            uint transferred;
            byte[] buf = WinUsbNative.ReadPipeSync(_winUsbHandle, _epIn, length, timeoutMs, out transferred);
            if (buf != null && decrypt && transferred >= 10)
            {
                byte[] enc = new byte[8];
                Buffer.BlockCopy(buf, 2, enc, 0, 8);
                byte[] dec = DesTransform8(enc, false);
                Buffer.BlockCopy(dec, 0, buf, 2, 8);
            }
            return buf;
        }

        public byte[] SendCommand(byte cmd, byte arg, bool readReply = true)
        {
            lock (_ioLock) { return SendCommandInternal(cmd, arg, readReply); }
        }

        private byte[] SendCommandInternal(byte cmd, byte arg, bool readReply)
        {
            if (!IsConnected) return null;
            byte[] pkt = new byte[32];
            pkt[0] = 0xAA;
            pkt[1] = 0x55;
            byte[] plain = new byte[8];
            plain[0] = cmd;
            plain[1] = arg;
            byte[] enc = DesTransform8(plain, true);
            Buffer.BlockCopy(enc, 0, pkt, 2, 8);
            pkt[10] = 0x01;
            pkt[31] = 0xBB;

            if (!WriteRaw(pkt, 0, 32, 2000)) return null;
            if (!readReply) return null;
            Thread.Sleep(1);
            byte[] resp = ReadRaw(32, true, 150);
            LastCmdReplyHex = resp != null ? BitConverter.ToString(resp, 0, Math.Min(12, resp.Length)) : "timeout";
            return resp;
        }

        private void QueryDeviceInfoInternal()
        {
            byte[] resp = SendCommandInternal(0x40, 0x00, true);
            if (resp != null && resp.Length >= 6)
            {
                FirmwareVersion = resp[3] + "." + resp[4];
                if (resp[2] == 65)
                {
                    switch (resp[5])
                    {
                        case 4: ModelName = "338_Rect"; DetectedWidth = 320; DetectedHeight = 480; break;
                        case 5: ModelName = "28_Rect"; DetectedWidth = 240; DetectedHeight = 320; break;
                        case 6: ModelName = "28_Sq (320x320)"; DetectedWidth = 320; DetectedHeight = 320; break;
                        case 8: ModelName = "24_Rect"; DetectedWidth = 240; DetectedHeight = 320; break;
                        default: ModelName = "TURZX_Code_" + resp[5]; break;
                    }
                }
                else
                {
                    ModelName = "TURZX (resp[2]=0x" + resp[2].ToString("X2") + ")";
                }
            }
            else
            {
                ModelName = "WCH Display";
                FirmwareVersion = "?";
            }
            if (!string.IsNullOrEmpty(DevicePath) && DevicePath.ToLowerInvariant().Contains("pid_0e6d"))
            {
                ModelName = "4.3_Wch (480x272)";
                DetectedWidth = 480;
                DetectedHeight = 272;
            }
        }

        public void SetBrightness(byte brightness) { SendCommand(0x54, brightness, true); }
        public void ResetTransfer() { SendCommand(0x58, 0x00, true); }
        public void ClearScreen() { SendCommand(0x70, 0x00, true); }

        public bool SendBitmap(Bitmap bmp, FrameSyncOptions opts)
        {
            byte[] payload = BitmapCodec.BitmapToWireBytes(bmp, opts.WireFormat, opts.VerticalFlip, opts.PanelWidth, opts.PanelHeight, opts.JpegQuality);
            return SendFrameBytes(payload, opts);
        }

        public bool SendFrameBytes(byte[] pixelData, FrameSyncOptions opts)
        {
            lock (_ioLock)
            {
                if (!IsConnected) return false;

                if (opts.SendPre0x70)
                {
                    SendCommandInternal(0x70, 0x00, false);
                    Thread.Sleep(2);
                }

                if (opts.SendPreFrameReset)
                {
                    SendCommandInternal(0x58, 0x00, true);
                    Thread.Sleep(3);
                }

                int numChunks = (pixelData.Length + 479) / 480;
                byte[] buf = new byte[numChunks * 512];
                for (int i = 0; i < numChunks; i++)
                {
                    int off = i * 512;
                    buf[off + 0] = 0xAA;
                    buf[off + 1] = 0x55;
                    buf[off + 2] = 0x00;
                    buf[off + 10] = 0x02;
                    int seq = i + 1;
                    buf[off + 11] = (byte)(seq >> 8);
                    buf[off + 12] = (byte)(seq & 0xFF);
                    buf[off + 31] = 0xBB;

                    int srcOff = i * 480;
                    int copyLen = Math.Min(480, pixelData.Length - srcOff);
                    Buffer.BlockCopy(pixelData, srcOff, buf, off + 32, copyLen);
                }

                int blockSize = Math.Max(512, opts.WriteBlockSize);
                for (int offset = 0; offset < buf.Length; offset += blockSize)
                {
                    int len = Math.Min(blockSize, buf.Length - offset);
                    if (!WriteRaw(buf, offset, len, 2000)) return false;
                    if (opts.InterBlockDelayMs > 0) Thread.Sleep(opts.InterBlockDelayMs);
                }

                if (opts.ReadAckAfterFrame)
                {
                    Thread.Sleep(1);
                    byte[] resp = ReadRaw(32, true, 120);
                    if (resp != null && resp.Length > 2)
                    {
                        LastAckByte2 = resp[2];
                        LastAckHex = BitConverter.ToString(resp, 0, Math.Min(12, resp.Length));
                        if (opts.ResetOnAck60 && resp[2] == 0x60)
                        {
                            SendCommandInternal(0x58, 0x00, true);
                            Thread.Sleep(50);
                        }
                    }
                    else
                    {
                        LastAckHex = "timeout";
                    }
                }

                if (opts.SendPostFrameReset)
                {
                    SendCommandInternal(0x58, 0x00, true);
                }

                return true;
            }
        }
    }

    /// <summary>Backward-compatible alias for WchWinUsbTransport.</summary>
    public class WinUsbDisplay : WchWinUsbTransport { }
}
