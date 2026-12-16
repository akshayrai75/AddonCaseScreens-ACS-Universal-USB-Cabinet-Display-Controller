$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$ico = Join-Path $root 'assets\app.ico'
$launch = Join-Path $root 'Launch.ps1'
$psExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'

$startMenuDir = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs'
$oldLnkPath = Join-Path $startMenuDir 'ANT Esports AIO Display.lnk'
if (Test-Path $oldLnkPath) { Remove-Item $oldLnkPath -Force }
$lnkPath = Join-Path $startMenuDir 'AddonCaseScreens (ACS).lnk'

$wsh = New-Object -ComObject WScript.Shell
$sc = $wsh.CreateShortcut($lnkPath)
$sc.TargetPath = $psExe
$sc.Arguments = ('-NoProfile -STA -WindowStyle Hidden -ExecutionPolicy Bypass -File "{0}"' -f $launch)
$sc.WorkingDirectory = $root
$sc.IconLocation = ($ico + ', 0')
$sc.WindowStyle = 7
$sc.Description = 'AddonCaseScreens (ACS) — Universal In-Cabinet & USB Display Controller'
$sc.Save()

# Stamp System.AppUserModel.ID onto the shortcut so Windows 11 Taskbar & Start Menu match the running window icon
$cs = @"
using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

public static class ShortcutAppId {
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PROPERTYKEY {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PROPVARIANT {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr pwszVal;
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class CShellLink {}

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    private interface IPropertyStore {
        int GetCount(out uint cProps);
        int GetAt(uint iProp, out PROPERTYKEY pkey);
        int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
        int SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
        int Commit();
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);

    public static void SetAppId(string lnkPath, string appId) {
        var link = new CShellLink();
        var pf = (IPersistFile)link;
        pf.Load(lnkPath, 2); // STGM_READWRITE
        var ps = (IPropertyStore)link;
        var pk = new PROPERTYKEY {
            fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
            pid = 5
        };
        var pv = new PROPVARIANT {
            vt = 31, // VT_LPWSTR
            pwszVal = Marshal.StringToCoTaskMemUni(appId)
        };
        try {
            Marshal.ThrowExceptionForHR(ps.SetValue(ref pk, ref pv));
            Marshal.ThrowExceptionForHR(ps.Commit());
            pf.Save(lnkPath, true);
        } finally {
            PropVariantClear(ref pv);
            Marshal.FinalReleaseComObject(ps);
            Marshal.FinalReleaseComObject(pf);
            Marshal.FinalReleaseComObject(link);
        }
    }
}
"@
Add-Type -TypeDefinition $cs
[ShortcutAppId]::SetAppId($lnkPath, 'AddonCaseScreens.ACS')
Write-Host "SHORTCUT_OK: $lnkPath"
