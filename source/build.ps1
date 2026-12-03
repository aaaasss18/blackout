param(
    [string]$OutputPath = (Join-Path (Split-Path -Parent $PSScriptRoot) 'Blackout.exe'),
    [switch]$Console
)

$ErrorActionPreference = 'Stop'
$blackoutFramework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$blackoutCompiler = Join-Path $blackoutFramework 'csc.exe'
$blackoutWpf = Join-Path $blackoutFramework 'WPF'
$blackoutSdk = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\UnionMetadata'
$blackoutWinmd = Get-ChildItem -LiteralPath $blackoutSdk -Filter 'Windows.winmd' -Recurse -File |
    Where-Object { $_.Directory.Name -match '^10\.' } | Sort-Object { [version]$_.Directory.Name } -Descending | Select-Object -First 1
if (!$blackoutWinmd) { throw 'Install the Windows 10 or 11 SDK to build LampArray support.' }
$blackoutOptions = @(
    '/nologo', '/optimize+', '/platform:x64', '/codepage:65001',
    "/win32manifest:$PSScriptRoot\Blackout.manifest",
    "/win32icon:$PSScriptRoot\Blackout.ico",
    "/resource:$PSScriptRoot\Blackout.ico,Blackout.ico",
    "/resource:$PSScriptRoot\Bench.xaml,Blackout.Bench.xaml",
    "/resource:$PSScriptRoot\en.json,Blackout.en.json",
    '/r:System.Drawing.dll', '/r:System.Management.dll', '/r:System.ServiceProcess.dll',
    '/r:System.Runtime.Serialization.dll', '/r:System.Xaml.dll',
    "/r:$($blackoutWinmd.FullName)", '/r:System.Runtime.WindowsRuntime.dll', '/r:System.Runtime.dll',
    '/r:System.Runtime.InteropServices.WindowsRuntime.dll', '/r:System.Collections.dll', '/r:System.Threading.Tasks.dll',
    "/r:$blackoutWpf\WindowsBase.dll",
    "/r:$blackoutWpf\PresentationCore.dll",
    "/r:$blackoutWpf\PresentationFramework.dll",
    "/r:$blackoutWpf\UIAutomationTypes.dll"
)
$blackoutSupport = Split-Path -Parent $PSScriptRoot
$sensorLibs = Join-Path $blackoutSupport 'vendor\sensors'
$blackoutOptions += "/r:$sensorLibs\LibreHardwareMonitorLib.dll"
foreach ($lib in Get-ChildItem -LiteralPath $sensorLibs -Filter '*.dll' -File) {
    $blackoutOptions += "/resource:$($lib.FullName),Blackout.Sensors.$($lib.Name)"
}
foreach ($asset in 'hidapi-hotplug.dll','PawnIOLib.dll','SmbusI801.bin') {
    $blackoutOptions += "/resource:$blackoutSupport\$asset,Blackout.Support.$asset"
}
$blackoutFiles = @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File | Select-Object -ExpandProperty FullName)
$blackoutHost = Join-Path ([IO.Path]::GetTempPath()) ('BlackoutCooling-' + [guid]::NewGuid().ToString('N') + '.exe')
try {
    & $blackoutCompiler @blackoutOptions '/target:winexe' '/main:CoolingServiceEntry' "/out:$blackoutHost" @blackoutFiles
    if ($LASTEXITCODE -ne 0) { throw 'Blackout cooling host build failed' }
    $blackoutApp = @('/main:App', "/out:$OutputPath", "/resource:$blackoutHost,Blackout.CoolingHost.exe")
    if ($Console) { $blackoutApp += '/target:exe', '/define:BLACKOUT_CONSOLE' }
    else { $blackoutApp += '/target:winexe' }
    & $blackoutCompiler @blackoutOptions @blackoutApp @blackoutFiles
    if ($LASTEXITCODE -ne 0) { throw 'Blackout build failed' }
}
finally {
    if (Test-Path -LiteralPath $blackoutHost -PathType Leaf) { [IO.File]::Delete($blackoutHost) }
}
