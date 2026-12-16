# AddonCaseScreens (ACS)

> Open Source (MIT) Universal Controller for In-Cabinet PC Screens, USB Sensor Panels & AIO Displays

A lightweight, driver-free-host Windows controller for **in-cabinet PC screens** and **USB-header LCDs** (TURZX, ANT Esports 28R, Turing Smart Screen, SAMA, Tecware, CH340/CDC serial panels, Generic WinUSB Bulk, and USB HID Image displays).

Runs directly via Windows PowerShell + in-memory compiled C# (`Add-Type`), avoiding unsigned `.exe` Smart App Control blocks and heavy background runtimes.

---

## Why I Built This

I created **AddonCaseScreens (ACS)** with the help of AI after running into a frustrating bug in the official `ANTESPORTS 28R` display utility: the image on the screen would continuously roll/drift horizontally over time, and there was no built-in option to fix the sync or reset it automatically.

What started as a lightweight replacement to stabilize the display—while keeping the features I actually wanted (custom image/animated GIF backgrounds, adjustable translucent telemetry overlays, and live second-display mirroring)—grew into a universal, open-source controller designed so anyone with one or more USB-connected in-cabinet screens or AIO LCDs can customize, mirror, and run them without proprietary bloatware.

---

## Features

- **First-Run Auto-Detection & Saved State (`displays.json`)**
  - On first launch, scans connected **WinUSB**, **USB Serial (`COMx`)**, and **USB HID** displays, matches them against `devices\profiles.json`, probes supported hardware (such as WCH `VID_43A8` screens) for native resolution, and saves the configuration to `displays.json` so subsequent launches connect directly without re-probing.
- **Multi-Display Cabinet Support**
  - Run multiple AIO + cabinet screens simultaneously from one app (`+ Scan`, `+ Add`, `Del`, and independent Display selector). Each display has its own driver, resolution, layout, brightness, FPS, and auto-refresh timer while sharing one lightweight telemetry sampler.
- **Pluggable Driver Architecture (`IDisplayTransport`)**
  - `WchWinUsb`: TURZX / ANT Esports 28R / SAMA / WCH WinUSB panels (`VID 43A8`)
  - `SerialTuring`: USB Serial / CH340 / CDC displays (`COMx`, Turing Smart Screen Rev A/B style `RGB565_LE` & `JPEG`)
  - `GenericWinUsbBulk`: Custom WinUSB Bulk OUT/IN LCDs with configurable endpoints & optional frame header
  - `HidImage`: Driverless USB HID output-report displays (`hid.dll`, configurable `ReportSize`)
- **Theme HUD (Image / Animated GIF + Translucent Telemetry Overlays)**
  - **5 HUD Layouts:** `Cyber Slant`, `Quad Grid (2x2)`, `Dual Split (CPU | GPU)`, `Minimal Clock + Stats`, and `Classic Rounded Cards`
  - **Background Layer:** Any `PNG`, `JPG`, `BMP`, or animated `GIF` (native frame timing) + built-in cosmic gradient fallback
  - **Aspect Modes:** `Original (Keep Ratio)`, `Crop to Fit (Fill)`, and `Stretch to Fit`
  - **Transparency Control:** `0%–100%` Card Opacity slider + optional text drop-shadow + 5 customizable telemetry slots
- **Live Second Display (Screen Mirror)**
  - Mirror a **Draggable Screen Region** (with Shift-snap 1:1 square), a **Full Monitor**, or a specific **Application Window** (`PrintWindow`).
- **Anti-Roll Sync Controls & Scheduled USB Auto-Refresh**
  - Tunable Pixel Wire Format (`Bgr24`, `Rgb24`, `Rgb565Le`, `Rgb565Be`, `Jpeg`), USB block size, sync resets (`0x58` / `0x70`), **1 Frame & Pause** test, **Refresh USB Now**, and configurable **Auto-Refresh** (`Off`, `1`, `2`, `5`, `10`, `15`, `30` [default], `45`, `60 min`).
- **Rounded UI & VIBGYOR + Pink + Colorful Theme**
  - Rounded panels, dropdowns, text inputs, numeric fields, and buttons with 9 themes: **Violet**, **Indigo**, **Blue**, **Green**, **Yellow**, **Orange**, **Red**, **Pink**, and animated **Colorful (VIBGYOR Cycle)**.
- **100% Offline (Zero Internet Access)**
  - Contains no HTTP/socket clients, analytics, update checks, or cloud telemetry. All hardware discovery, rendering, and sensor reads run strictly locally (`Network Download`/`Upload` HUD slots only read local Windows NIC byte counters).

---

## Quick Start

1. Close any conflicting vendor display software (e.g. `ANTESPORTS 28R`, TURZX, Turing) so it releases the USB/COM device.
2. Double-click **`Start-DisplayController.bat`** (or run `powershell -NoProfile -STA -ExecutionPolicy Bypass -File Launch.ps1`).
3. *(Optional)* Run **`Install-Shortcuts.ps1`** to add **AddonCaseScreens (ACS)** with its custom icon to your **Start Menu**, then right-click its Taskbar icon → **Pin to taskbar**.

---

## Configuring Displays with `devices\profiles.json`

Edit **`devices\profiles.json`** to add new USB displays without touching C# code:

```json
{
  "Id": "my-cabinet-screen",
  "Name": "My 5-inch Cabinet Screen",
  "Driver": "GenericWinUsbBulk",
  "Vid": "1234",
  "Pid": "5678",
  "InterfaceGuid": "A5DCBF10-6530-11D2-901F-00C04FB951ED",
  "EpOut": 1,
  "EpIn": 129,
  "BaudRate": 115200,
  "Width": 800,
  "Height": 480,
  "WireFormat": "Jpeg",
  "ChunkSize": 4096,
  "ReportSize": 64,
  "DesKeyHex": "",
  "HeaderHex": "",
  "SupportedResolutions": ["800x480", "480x272", "320x320"]
}
```

### Field Reference
| Field | Description |
| :--- | :--- |
| `Driver` | `WchWinUsb`, `SerialTuring`, `GenericWinUsbBulk`, or `HidImage` |
| `Vid` / `Pid` | 4-character hex USB Vendor & Product ID (e.g. `"43A8"`, `"0E64"`, or `"*"` for wildcard PID) |
| `InterfaceGuid` | WinUSB Device Interface GUID (use `"A5DCBF10-6530-11D2-901F-00C04FB951ED"` for standard USB interface) |
| `EpOut` / `EpIn` | Decimal USB endpoint addresses (`0x02` = `2`, `0x82` = `130`, `0x01` = `1`, `0x81` = `129`) |
| `BaudRate` | Serial port baud rate for `SerialTuring` (`115200` or `921600`) |
| `Width` / `Height` | Default native pixel resolution |
| `WireFormat` | `Bgr24`, `Rgb24`, `Rgb565Le`, `Rgb565Be`, or `Jpeg` |
| `ReportSize` | HID output report byte length including Report ID (`64`, `512`, `1024`) |
| `HeaderHex` | Optional static hex frame prefix sent before pixel bytes (for `GenericWinUsbBulk` / `HidImage`) |

> **Windows Driver Tip:** `SerialTuring` (`COMx`) and `HidImage` devices work out of the box. `WchWinUsb` and `GenericWinUsbBulk` devices require Windows' **WinUSB** driver (either installed by the vendor or bound manually via **Zadig**).

Saved user per-display overrides (multiple screens, chosen resolution, driver, path, HUD layout, and sync flags) live in **`displays.json`** next to `Launch.ps1`.

---

## Tested Hardware & Compatibility Notice

### Verified Hardware (Tested Machine)
This software has been physically tested on the following setup:
- **OS:** Microsoft Windows 11 Pro (`10.0.26200`)
- **CPU:** Intel Core i7-13700K (13th Gen)
- **Motherboard:** MSI PRO B760M-A WIFI DDR4 (`MS-7D99`)
- **GPUs:** NVIDIA GeForce RTX 5060 Ti + Intel UHD Graphics 770 (dual-GPU adapter switching & Windows counters verified)
- **USB Display:** ANT Esports 28R / `TURZX-28inch-sq` (`VID_43A8`, `PID_0E64`, `320×320`, `WchWinUsb` driver)

### Other Hardware (Not Hardware-Tested, Easily Configurable)
- **Other GPUs:** AMD Radeon, Intel Arc, and other NVIDIA cards are supported in code via DXGI adapter selection, Windows `GPU Engine` / `GPU Adapter Memory` counters, NVML, LibreHardwareMonitor / OpenHardwareMonitor WMI, and HWiNFO64 Shared Memory, but **AMD Radeon and Intel Arc have not been physically tested on real hardware**.
- **Other USB Screens & Drivers:** `SerialTuring` (COM / Turing Smart Screen), `GenericWinUsbBulk`, `HidImage`, and panel resolutions other than `320×320` are included in the driver/codec layer and `devices\profiles.json`, **without physical hardware testing**.
- Everything is designed to be configured directly via the **UI**, **`displays.json`**, **`devices\profiles.json`**, or clean C# extension points without needing Visual Studio.

---

## Telemetry & Universal GPU Support (AMD / Intel / NVIDIA)

### Configuring GPU Telemetry via UI
In **Tab 2 (`Drivers, Resolution & USB Sync`)**:
- **GPU Source** selects how GPU sensors are queried:
  - `Auto (NVML + WinGPU + External)` *(default)* — uses NVIDIA `nvml.dll` when monitoring an NVIDIA GPU, falls back to built-in Windows `GPU Engine` / `GPU Adapter Memory` counters (works across **AMD, Intel, and NVIDIA** with zero extra apps for GPU Load % & VRAM), and enriches missing Temp/Clock/Power from **LibreHardwareMonitor**, **OpenHardwareMonitor**, or **HWiNFO64**.
  - `NVIDIA NVML Only` — direct `nvml.dll` telemetry.
  - `Windows GPU Counters (AMD / Intel / NV)` — built-in Windows DXGI + Performance Counters (no background sensor app required for Load % and Dedicated VRAM).
  - `External Sensors (LHM / OHM / HWiNFO64)` — reads all GPU metrics via LibreHardwareMonitor/OpenHardwareMonitor WMI or HWiNFO64 Shared Memory.
  - `Disabled` — skips GPU polling.
- **GPU Adapter** picks which GPU to monitor on multi-GPU systems (enumerated via DXGI `EnumAdapters1`, e.g., switching between discrete GPU and Intel/AMD integrated graphics), or leaves it on `Auto (Primary Discrete GPU)`.

### Configuring via `displays.json` or Code
- **`displays.json` (auto-saved):**
  ```json
  {
    "GpuSource": "Auto",
    "PreferredGpu": "NVIDIA GeForce RTX 5060 Ti"
  }
  ```
- **In C# Code (`src\SystemStats.cs`):**
  ```csharp
  var stats = new AntDisplay.SystemStats();
  stats.Configure(new AntDisplay.TelemetryConfig
  {
      GpuSource = AntDisplay.GpuTelemetrySource.WindowsCounters, // Auto | Nvml | WindowsCounters | ExternalSensors | Disabled
      PreferredGpuName = "AMD Radeon",                           // "" for Auto (highest-VRAM GPU)
      EnableCpuTempFallback = true,
      WindowsGpuSampleIntervalMs = 1500
  });
  ```

### CPU Temperature Sensors (100% Open Source)
Reading Intel/AMD CPU thermal MSRs on Windows requires a ring-0 driver. To remain lightweight, clean MIT open-source, and free of blocked `WinRing0` binaries:
- **Automatic Fallback:** If no external CPU temp provider is active, `CPU Temp` automatically falls back to live **CPU Clock (`GHz`)** so no blank placeholder appears.
- **Live CPU `°C` Providers Supported Out of the Box (`src\SystemStats.cs`):**
  1. **LibreHardwareMonitor** (`MPL-2.0`) running with WMI enabled (`root\LibreHardwareMonitor`)
  2. **OpenHardwareMonitor** WMI (`root\OpenHardwareMonitor`)
  3. **HWiNFO64** with *Shared Memory Support* enabled (`Global\HWiNFO_SENS_SM2`)
  4. **ACPI Thermal Zone** (`root\WMI:MSAcpi_ThermalZoneTemperature`, when supported and elevated)

---

## Developer Guide: How to Add or Update a Display Driver

All display drivers are plain C# classes compiled dynamically by `Launch.ps1`—no Visual Studio solution or SDK build is required.

1. **Inspect the Transport Contract (`src\WinUsbDisplay.cs`)**
   Every driver implements `AntDisplay.IDisplayTransport`:
   ```csharp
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
   ```

2. **Add an Enum Value (if creating a brand-new family)**
   - Add your driver identifier to `DriverKind` in **`src\WinUsbDisplay.cs`** (and add matching display label in `_cmbDriver.Items` in **`src\MainForm.cs`**).

3. **Implement Your Driver (`src\DisplayDrivers.cs`)**
   - Subclass `BaseTransport` (which handles locking, hex parsing, and status properties).
   - Inside `Connect(string targetPath, DeviceProfile profile)`: open your USB/Serial/HID handle (you can reuse `WinUsbNative.EnumerateDevicePaths`, `WinUsbNative.CreateFile`, `WinUsbNative.WritePipeSync`, etc.), and populate `DetectedWidth` / `DetectedHeight` if your device reports its resolution dynamically.
   - Inside `SendBitmap(Bitmap bmp, FrameSyncOptions opts)`: convert the rendered `Bitmap` to wire bytes using `BitmapCodec.BitmapToWireBytes(bmp, opts.WireFormat, opts.VerticalFlip, opts.PanelWidth, opts.PanelHeight, opts.JpegQuality)`, prepend your protocol's header/chunking/sequence bytes, and transmit.

4. **Register the Driver (`src\DisplayDrivers.cs`)**
   - Add your class to `TransportFactory._creators`:
     ```csharp
     { DriverKind.MyCustomDriver, () => new MyCustomTransport() }
     ```
   - If your device uses a non-standard Windows interface GUID or USB class, add discovery matching inside `DeviceDiscovery.ScanConnectedDisplays(...)`.
   - Add a JSON entry in **`devices\profiles.json`** with your device's `Vid`, `Pid`, `Driver`, and `SupportedResolutions`.

5. **Compile-Check Your Changes**
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File Launch.ps1 -CompileOnly
   ```
   A clean build outputs `COMPILE_OK`.

---

## Project Layout

- `Launch.ps1` / `Start-DisplayController.bat` — Compiles C# sources in memory and starts the app
- `Install-Shortcuts.ps1` — Registers the Start Menu shortcut with custom icon and AppUserModelID
- `devices\profiles.json` — Hardware driver & resolution profiles
- `displays.json` — Auto-saved per-display state and first-run detection flag
- `assets\app.ico` / `assets\app_icon.png` — Snowflake-display application icon
- `src\WinUsbDisplay.cs` — Core contracts, `BitmapCodec`, `WinUsbNative`, and `WchWinUsbTransport`
- `src\DisplayDrivers.cs` — `SerialTuringTransport`, `GenericWinUsbTransport`, `HidImageTransport`, `ProfileStore`, `TransportFactory`, `DeviceDiscovery`
- `src\DisplayManager.cs` — Multi-display worker manager & JSON persistence
- `src\DisplayRenderer.cs` — Resolution-independent HUD, GIF/Image, Second Display, Custom Text, and Diagnostic rendering
- `src\RoundedTheme.cs` — VIBGYOR + Pink + Colorful theme palette and rounded WinForms controls
- `src\SystemStats.cs` — CPU/GPU/RAM/Disk/Network telemetry
- `src\CaptureRegionOverlay.cs` — Draggable transparent Second Display capture frame
- `src\MainForm.cs` — Multi-display UI

---

## Privacy, Security & Reporting Issues

This app is intended to run **100% offline** with no internet access, telemetry collection, or hidden network activity.

If you ever identify a **privacy concern**, a **security vulnerability**, or **any unexpected internet/network access** made by the application, please **open an issue, submit a pull request to help fix it, or let me know directly** on GitHub so it can be investigated and resolved right away.

## License
[MIT License](LICENSE)
