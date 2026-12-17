[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})$')][string]$Version,
    [string]$KeyPath="$HOME\.minisign\astercord-release.key"
)
$ErrorActionPreference='Stop'
$ac=(Resolve-Path "$PSScriptRoot\..").Path
$out="$ac\release-inject"
$pub="$ac\inject-fork\crates\phoecord-installer\astercord-update-key.pub"
$KeyPath=(Resolve-Path -LiteralPath $KeyPath).Path
if ($KeyPath.StartsWith((Split-Path $ac -Parent)+"\",[StringComparison]::OrdinalIgnoreCase)) {throw 'Keep the private key outside the checkout'}
if (!(Select-String -LiteralPath $pub -Pattern '^RW[A-Za-z0-9+/]{54}$')) {throw 'Run init-release-key.ps1 first'}
$minisign=(Get-Command minisign -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
if (!$minisign -and $env:LOCALAPPDATA) {
    $minisign="$env:LOCALAPPDATA\Microsoft\WinGet\Links\minisign.exe"
    if (!(Test-Path -LiteralPath $minisign -PathType Leaf)) {
        $arch=if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') {'aarch64'} else {'x86_64'}
        $minisign="$env:LOCALAPPDATA\Microsoft\WinGet\Packages\jedisct1.minisign_Microsoft.Winget.Source_8wekyb3d8bbwe\minisign-win64\$arch\minisign.exe"
    }
}
if (!$minisign -or !(Test-Path -LiteralPath $minisign -PathType Leaf)) {throw 'Install minisign offline first'}
$sums="$out\SHA256SUMS"
$sig="$sums.minisig"
if (Test-Path -LiteralPath $sig) {throw 'Existing signature found. Move it aside before signing again.'}
$lines=@(Get-Content -LiteralPath $sums)
if ($lines.Count -ne 2) {throw 'Expected exactly two release checksums'}
foreach ($name in "AsterCordInjectSetup-$Version.exe","AsterCord-update-$Version-win-x64.zip") {
    $hash=(Get-FileHash -LiteralPath "$out\$name" -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($lines -cnotcontains "$hash  $name") {throw "Checksum mismatch for $name"}
}
$tmp="$sig.$([guid]::NewGuid()).tmp"
try {
    & $minisign -S -s $KeyPath -m $sums -t "astercord $Version" -x $tmp
    if ($LASTEXITCODE -ne 0) {throw 'minisign signing failed'}
    & $minisign -V -p $pub -m $sums -x $tmp
    if ($LASTEXITCODE -ne 0) {throw 'Signature did not verify with compiled public key'}
    [IO.File]::Move($tmp,$sig)
    Write-Host "Verified signature: $sig"
} finally {
    if (Test-Path -LiteralPath $tmp) {Remove-Item -LiteralPath $tmp}
}
