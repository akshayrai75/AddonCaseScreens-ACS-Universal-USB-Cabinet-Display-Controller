param(
    [switch]$CompileOnly
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$sources = @(
    (Join-Path $root 'src\WinUsbDisplay.cs'),
    (Join-Path $root 'src\DisplayDrivers.cs'),
    (Join-Path $root 'src\SystemStats.cs'),
    (Join-Path $root 'src\DisplayRenderer.cs'),
    (Join-Path $root 'src\RoundedTheme.cs'),
    (Join-Path $root 'src\DisplayManager.cs'),
    (Join-Path $root 'src\CaptureRegionOverlay.cs'),
    (Join-Path $root 'src\MainForm.cs')
)

Add-Type -Path $sources -ReferencedAssemblies @(
    'System',
    'System.Windows.Forms',
    'System.Drawing',
    'System.Management',
    'System.Core',
    'System.Data',
    'System.Web.Extensions'
)

if ($CompileOnly) {
    Write-Output "COMPILE_OK"
    exit 0
}

[AntDisplay.MainForm]::RunApp($root)
