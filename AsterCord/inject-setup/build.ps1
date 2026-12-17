param(
    [Parameter(Mandatory=$true)][string]$PayloadDirectory,
    [Parameter(Mandatory=$true)][string]$WasmPackagesDir,
    [Parameter(Mandatory=$true)][string]$Icon,
    [Parameter(Mandatory=$true)][string]$Output,
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version='0.5.0',
    [string]$PreviewDirectory,
    [switch]$CheckOnly
)
$ErrorActionPreference = 'Stop'
$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$base = Get-Item -LiteralPath $PayloadDirectory -Force
$wasmBase = Get-Item -LiteralPath $WasmPackagesDir -Force
$mark = Get-Item -LiteralPath $Icon -Force

if (-not $base.PSIsContainer -or -not $wasmBase.PSIsContainer -or $mark.PSIsContainer -or $mark.Extension -ne '.ico' -or
    ($base.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    ($wasmBase.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    ($mark.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Expected valid local PayloadDirectory, WasmPackagesDir, and .ico file (no reparse points)'
}

$resources = @()
$rows = @()
$idx = 0
$ignoredNames = @('Thumbs.db', 'desktop.ini', '.DS_Store')

function Add-Asset([string]$fullPath, [string]$relPath, [bool]$isWasm) {
    $file = Get-Item -LiteralPath $fullPath -Force
    if ($file.PSIsContainer -or $file.Length -le 0 -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Invalid or reparse-point asset: $fullPath"
    }
    if ($file.FullName.Contains(',')) {
        throw "Resource path cannot contain comma: $($file.FullName)"
    }
    $sha = (Get-FileHash -Algorithm SHA256 -LiteralPath $file.FullName).Hash.ToUpperInvariant()
    $resId = "asset$script:idx"
    $script:idx++
    $escapedRel = $relPath.Replace('\', '\\')
    $wasmLit = if ($isWasm) { 'true' } else { 'false' }
    $script:rows += ('new Asset("' + $escapedRel + '","' + $resId + '",' + $file.Length + 'L,"' + $sha + '",' + $wasmLit + ')')
    $script:resources += "/resource:$($file.FullName),$resId"
}

# Core payload files (skip hidden system files & reparse points)
$coreFiles = Get-ChildItem -LiteralPath $base.FullName -Recurse -File | Where-Object {
    ($ignoredNames -notcontains $_.Name) -and -not ($_.Attributes -band [IO.FileAttributes]::ReparsePoint)
} | Sort-Object FullName
foreach ($f in $coreFiles) {
    $rel = $f.FullName.Substring($base.FullName.Length).TrimStart('\')
    Add-Asset $f.FullName $rel $false
}

# AsterCord additional WASM plugins (aster_tools is built into phoecord natively, so ship only the 2 extras!)
foreach ($pkg in @('aster_server_info', 'aster_toolbox')) {
    foreach ($part in @('plugin.toml', 'plugin.wasm', 'i18n\en.ftl')) {
        $p = Join-Path (Join-Path $wasmBase.FullName $pkg) $part
        if (-not (Test-Path -LiteralPath $p)) { throw "Missing WASM asset: $p" }
        Add-Asset $p "$pkg\$part" $true
    }
}

if (-not (Test-Path -LiteralPath $Output)) {
    New-Item -ItemType Directory -Path $Output -Force | Out-Null
}
$dest = (Get-Item -LiteralPath $Output -Force).FullName
$constants = Join-Path $dest 'InjectFiles.cs'
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$buildInfo = Join-Path $dest 'BuildInfo.cs'
[IO.File]::WriteAllText($buildInfo, ('[assembly:System.Reflection.AssemblyVersion("' + $Version + '.0")] [assembly:System.Reflection.AssemblyFileVersion("' + $Version + '.0")] namespace AsterInject { static class BuildInfo { internal const string Version="' + $Version + '"; } }'),$utf8NoBom)

$manifest=Join-Path $dest 'version.manifest'
[IO.File]::WriteAllText($manifest,([IO.File]::ReadAllText("$PSScriptRoot\app.manifest").Replace('0.5.0.0',"$Version.0")),$utf8NoBom)
$options = @(
    '/nologo', '/optimize+', '/platform:x64', '/codepage:65001', '/warnaserror+',
    '/r:System.IO.Compression.dll','/r:System.Web.Extensions.dll',
    "/resource:$PSScriptRoot\Styles.xaml,styles", "/resource:$PSScriptRoot\UpdatePromptWindow.xaml,prompt",
    '/r:System.Xaml.dll' , '/r:System.Windows.Forms.dll',
    "/r:$fw\WPF\PresentationCore.dll",
    "/r:$fw\WPF\PresentationFramework.dll",
    "/r:$fw\WPF\WindowsBase.dll",
    "/win32manifest:$manifest"
)
$stub=Join-Path $dest 'EmptyFiles.cs'
[IO.File]::WriteAllText($stub,'namespace AsterInject { static class InjectFiles { internal static readonly Asset[] All = new Asset[0]; } }',$utf8NoBom)
$helper=Join-Path $dest 'aster-updater.exe'
$common=@("$PSScriptRoot\Engine.cs","$PSScriptRoot\Update.cs",$buildInfo)
& "$fw\csc.exe" @options /target:winexe /define:UPDATER "/out:$helper" @common $stub
if ($LASTEXITCODE -ne 0) {throw 'aster-updater build failed'}
Add-Asset $helper 'aster-updater.exe' $false
[IO.File]::WriteAllText($constants,('namespace AsterInject { static class InjectFiles { internal static readonly Asset[] All = { ' + ($rows -join ', ') + ' }; } }'),$utf8NoBom)
$options+=@("/win32icon:$($mark.FullName)","/resource:$($mark.FullName),brand","/resource:$PSScriptRoot\Window.xaml,form")
$sources=$common+@("$PSScriptRoot\App.cs",$constants)

if ($CheckOnly) {
    $checker = Join-Path $dest 'InjectSetupCheck.exe'
    & "$fw\csc.exe" @options @resources /target:exe /define:CHECK /main:AsterInject.Check "/out:$checker" @sources "$PSScriptRoot\Check.cs"
    if ($LASTEXITCODE -ne 0) { throw "InjectSetupCheck compile failed ($LASTEXITCODE)" }
    & $checker ([IO.Path]::GetTempPath()) $PreviewDirectory
    if ($LASTEXITCODE -ne 0) { throw "InjectSetupCheck tests failed ($LASTEXITCODE)" }
} else {
    $setup = Join-Path $dest 'AsterCordInjectSetup.exe'
    & "$fw\csc.exe" @options @resources /target:winexe "/out:$setup" @sources
    if ($LASTEXITCODE -ne 0) { throw "AsterCordInjectSetup compile failed ($LASTEXITCODE)" }
    Write-Output ("Built: " + $setup)
    Write-Output ("SHA256: " + (Get-FileHash -Algorithm SHA256 -LiteralPath $setup).Hash)
}
