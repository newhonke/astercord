[CmdletBinding()]
param([string]$KeyPath="$HOME\.minisign\astercord-release.key")
$ErrorActionPreference='Stop'
$ac=(Resolve-Path "$PSScriptRoot\..").Path
$pub="$ac\inject-fork\crates\phoecord-installer\astercord-update-key.pub"
$secret=[IO.Path]::GetFullPath($KeyPath)
if ($secret.StartsWith((Split-Path $ac -Parent)+'\',[StringComparison]::OrdinalIgnoreCase)) {throw 'Choose a key path outside the workspace, ideally offline media.'}
if ((Test-Path -LiteralPath $secret) -or (Select-String -LiteralPath $pub -Pattern '^(RW|U0)')) {throw 'Existing key detected. Do not overwrite a release identity.'}
$minisign=(Get-Command minisign -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
if (!$minisign -and $env:LOCALAPPDATA) {
    $minisign="$env:LOCALAPPDATA\Microsoft\WinGet\Links\minisign.exe"
    if (!(Test-Path -LiteralPath $minisign -PathType Leaf)) {
        $arch=if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') {'aarch64'} else {'x86_64'}
        $minisign="$env:LOCALAPPDATA\Microsoft\WinGet\Packages\jedisct1.minisign_Microsoft.Winget.Source_8wekyb3d8bbwe\minisign-win64\$arch\minisign.exe"
    }
}
if (!$minisign -or !(Test-Path -LiteralPath $minisign -PathType Leaf)) {throw 'Install minisign on your offline signing machine. Run this script there. Copy only astercord-update-key.pub to the build checkout.'}
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($secret))|Out-Null
$tmp="$secret.pub"
if(Test-Path -LiteralPath $tmp){throw 'Public key output already exists'}
Write-Host 'Set a strong password in minisign. Keep the secret key offline and back it up separately.'
# minisign 2 defaults to SLH-DSA. The updater requires Ed25519 (RW).
$ErrorActionPreference='Continue'
$helpText=(& $minisign -h 2>&1 | Out-String)
$ErrorActionPreference='Stop'
$keyArgs=@('-G')
if ($helpText -match '-E\s+use an Ed25519 key') {$keyArgs+='-E'}
& $minisign @keyArgs -s $secret -p $tmp
if($LASTEXITCODE -ne 0 -or !(Select-String -LiteralPath $tmp -Pattern '^RW[A-Za-z0-9+/]{54}$')) {throw 'Could not create the release key'}
Copy-Item -LiteralPath $pub -Destination "$secret.placeholder-$(Get-Date -Format yyyyMMddHHmmssfff)"
Copy-Item -LiteralPath $tmp -Destination $pub
Write-Host "Public key ready at $pub. Rebuild the first installer with -Repo newhonke/astercord before distribution."
