[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})$')][string]$Version,
    [string]$Repo = 'newhonke/astercord',
    [string]$KeyPath,
    [string]$DiscordExe="$env:LOCALAPPDATA\Discord\phoenix-2.0.101652\Discord.exe"
)
$ErrorActionPreference='Stop'
if ($Repo -and ($Repo -notmatch '^[a-z0-9_-][a-z0-9_.-]*/[a-z0-9_-][a-z0-9_.-]*$' -or $Repo -eq 'nanda070/phoecord')) {throw 'Use the dedicated AsterCord owner/repo'}
$ac=(Resolve-Path "$PSScriptRoot\..").Path
$source="$ac\inject-fork"
$out="$ac\release-inject"
$pub="$source\crates\phoecord-installer\astercord-update-key.pub"
if ($KeyPath) {
    $KeyPath=(Resolve-Path -LiteralPath $KeyPath).Path
    if ($KeyPath.StartsWith((Split-Path $ac -Parent)+"\",[StringComparison]::OrdinalIgnoreCase)) {throw 'Keep the private key outside the checkout'}
    $minisign=(Get-Command minisign -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
    if (!$minisign -and $env:LOCALAPPDATA) {
        $minisign="$env:LOCALAPPDATA\Microsoft\WinGet\Links\minisign.exe"
        if (!(Test-Path -LiteralPath $minisign -PathType Leaf)) {
            $arch=if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') {'aarch64'} else {'x86_64'}
            $minisign="$env:LOCALAPPDATA\Microsoft\WinGet\Packages\jedisct1.minisign_Microsoft.Winget.Source_8wekyb3d8bbwe\minisign-win64\$arch\minisign.exe"
        }
    }
    if (!$minisign -or !(Test-Path -LiteralPath $minisign -PathType Leaf)) {throw 'Install minisign offline first'}
    if (!(Select-String -LiteralPath $pub -Pattern '^RW[A-Za-z0-9+/]{54}$')) {throw 'Run init-release-key.ps1 first'}
}
if (!$Repo -or !$KeyPath) {Write-Warning 'Development output. Production updates require a repository and a verified signature. Use -KeyPath or sign-release.ps1.'}
if (!(Test-Path -LiteralPath $DiscordExe -PathType Leaf)) {throw 'Specify -DiscordExe pointing to the 2.0.101652 regression sample'}
$names=@('PATH','CARGO_HOME','CARGO_TARGET_DIR','CARGO_PROFILE_RELEASE_LTO','CARGO_PROFILE_RELEASE_CODEGEN_UNITS','CARGO_PROFILE_RELEASE_OPT_LEVEL','RUSTFLAGS','CC','CXX','AR','ASTERCORD_VERSION','ASTERCORD_REPO','ASTERCORD_UPDATE_URL','ASTERCORD_UPDATE_PUBKEY','PHOECORD_CONFIG','PHOECORD_DATA','PHOECORD_PHOENIX_EXE','PHOECORD_101652','APPDATA','LOCALAPPDATA')
$save=@{}
foreach($n in $names){$save[$n]=[Environment]::GetEnvironmentVariable($n)}
Push-Location "$ac\.."
try {
$tools = "$PWD\toolchain-local"; $rust = "$tools\rust"; $bin = "$tools\w64devkit\bin"
$env:PATH = "$bin;$rust\bin;$rust\lib\rustlib\x86_64-pc-windows-gnu\bin;$rust\lib\rustlib\x86_64-pc-windows-gnu\bin\self-contained;$env:PATH"
$env:CARGO_HOME = "$tools\cargo-home"
$env:CARGO_TARGET_DIR = "$tools\target-inject"
$env:CARGO_PROFILE_RELEASE_LTO = "off"
$env:CARGO_PROFILE_RELEASE_CODEGEN_UNITS = "16"
$env:CARGO_PROFILE_RELEASE_OPT_LEVEL = "2"
$env:RUSTFLAGS = "-C link-self-contained=yes -C dlltool=$bin/dlltool.exe --remap-path-prefix=$PWD=/AsterCord --remap-path-prefix=$($PWD.Path.Replace('\','/'))=/AsterCord"
$env:CC = "$bin\gcc.exe"; $env:CXX = "$bin\g++.exe"; $env:AR = "$bin\ar.exe"

$work="$tools\v050\release-$(Get-Date -Format yyyyMMdd-HHmmss-fff)"
$payload="$work\payload"
$assets="$work\publish"
$setup="$work\setup"
$utf8=[Text.UTF8Encoding]::new($false)
foreach($dir in @("$payload\loader","$payload\signatures",$assets,$out,"$work\Local","$work\Roaming")){
    [IO.Directory]::CreateDirectory($dir)|Out-Null
}
$env:ASTERCORD_VERSION=$Version
$env:ASTERCORD_REPO=$Repo
$env:ASTERCORD_UPDATE_URL=$null
$env:ASTERCORD_UPDATE_PUBKEY=$null
$env:PHOECORD_CONFIG="$work\config.toml"
$env:PHOECORD_DATA="$work\data"
$env:PHOECORD_PHOENIX_EXE=$null
$env:PHOECORD_101652=$DiscordExe
Set-Location $source
function Invoke-LockedCargo([string]$Name,[string[]]$CargoArgs) {
    $log="$work\$Name.log"
    Write-Host "Running $Name ($log)"
    $ErrorActionPreference='Continue'
    & "$rust\bin\cargo.exe" @CargoArgs 2>&1 | ForEach-Object { "$_" } | Out-File -LiteralPath $log -Encoding utf8
    if ($LASTEXITCODE -ne 0) {Get-Content -LiteralPath $log -Tail 26; throw "$Name failed"}
    Select-String -LiteralPath $log -Pattern 'test result:' | ForEach-Object {Write-Host $_.Line}
}
$flags=@('--offline','--locked','--release')
Invoke-LockedCargo 'build' (@('build')+$flags+@('-p','phoecord-cli','-p','phoecord-loader'))
Invoke-LockedCargo 'sigs' (@('test')+$flags+@('-p','phoecord-sigs','--features','file','--lib','--test','settings_101652','--','--include-ignored','--nocapture'))
if (!(Select-String -LiteralPath "$work\sigs.log" -SimpleMatch 'test settings_101652 ... ok')) {throw 'Missing settings regression test'}
Invoke-LockedCargo 'installer' (@('test')+$flags+@('-p','phoecord-installer','--lib','update::'))
Invoke-LockedCargo 'loader' (@('test')+$flags+@('-p','phoecord-loader','--lib'))
Invoke-LockedCargo 'sidebar' (@('test')+$flags+@('-p','phoecord-loader','--lib','settings_scan_101652','--','--ignored','--nocapture'))
if (!(Select-String -LiteralPath "$work\sidebar.log" -SimpleMatch 'settings_scan_101652 ... ok')) {throw 'Missing loader sidebar test'}
Invoke-LockedCargo 'cli' (@('test')+$flags+@('-p','phoecord-cli','--bin','phoecord'))
Copy-Item "$env:CARGO_TARGET_DIR\release\phoecord.exe" "$payload\phoecord.exe"
Copy-Item "$env:CARGO_TARGET_DIR\release\phoecord_loader.dll" "$payload\loader\version.dll"
Copy-Item "$source\signatures\*" "$payload\signatures"
Copy-Item "$source\LICENSE","$source\NOTICE" $payload
Copy-Item "$tools\inject-payload-stage\AsterCord.ico","$tools\inject-payload-stage\aster-migrate.exe" $payload
if ((Get-FileHash "$payload\aster-migrate.exe").Hash -ne '9417A276FE365F3BF3743399682FF74FFCFA434B9851DE53C4D22D92340AD896') {throw 'Unexpected migration helper'}
[IO.File]::WriteAllText("$payload\README.txt",([IO.File]::ReadAllText("$ac\inject-setup\README.txt").Replace('AsterCord 0.5.0  /',"AsterCord $Version  /")),$utf8)
$expected='DllMain GetFileVersionInfoA GetFileVersionInfoByHandle GetFileVersionInfoExA GetFileVersionInfoExW GetFileVersionInfoSizeA GetFileVersionInfoSizeExA GetFileVersionInfoSizeExW GetFileVersionInfoSizeW GetFileVersionInfoW VerFindFileA VerFindFileW VerInstallFileA VerInstallFileW VerLanguageNameA VerLanguageNameW VerQueryValueA VerQueryValueW'.Split(' ')
foreach($file in @("$payload\phoecord.exe","$payload\loader\version.dll")){
    $pe=& "$bin\objdump.exe" -p $file
    if ($LASTEXITCODE -ne 0 -or !($pe -match 'DLL Name:') -or ($pe -match 'DLL Name:.*(libgcc|libwinpthread|libstdc\+\+|libssp|libgomp|libatomic)')) {throw "PE dependency check failed $file"}
    if ($file.EndsWith('.dll')) {
        $actual=@($pe | ForEach-Object { if($_ -match '\+base\[\s*\d+\]\s+[0-9a-f]+\s+(\w+)\s*$'){$Matches[1]} })
        if ($actual.Count -ne 18 -or (Compare-Object $expected $actual -CaseSensitive)) {throw 'PE export check failed'}
        $actual | Set-Content "$work\exports.log"
        Write-Host '18/18 exports. No MinGW runtime dependencies.'
    }
}
$env:APPDATA="$work\Roaming"
$env:LOCALAPPDATA="$work\Local"
$ErrorActionPreference='Continue'
& "$payload\phoecord.exe" --lang en selftest 2>&1 | ForEach-Object {"$_"} | Out-File "$work\selftest.log" -Encoding utf8
$ErrorActionPreference='Stop'
if ($LASTEXITCODE -ne 0 -or !(Select-String -LiteralPath "$work\selftest.log" -SimpleMatch 'all checks passed') -or @(Select-String -LiteralPath "$work\selftest.log" -Pattern 'REST:|HELLO round-tripped').Count -ne 7) {throw "Selftest failed. See $work\selftest.log"}
$env:APPDATA=$save['APPDATA']
$env:LOCALAPPDATA=$save['LOCALAPPDATA']
$argsSetup=@{PayloadDirectory=$payload;WasmPackagesDir="$tools\wasm-packages-stage";Icon="$payload\AsterCord.ico";Output=$setup;Version=$Version;PreviewDirectory="$tools\ui-preview"}
& "$ac\inject-setup\build.ps1" @argsSetup -CheckOnly
& "$ac\inject-setup\build.ps1" @argsSetup
$exe="AsterCordInjectSetup-$Version.exe"
$zip="AsterCord-update-$Version-win-x64.zip"
Copy-Item "$setup\AsterCordInjectSetup.exe" "$assets\$exe"
[IO.File]::WriteAllText("$work\updater-manifest.json",(@{version=$Version;product='AsterCord'}|ConvertTo-Json -Compress),$utf8)
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive=[IO.Compression.ZipFile]::Open("$assets\$zip",'Create')
try {
    foreach($rel in @('phoecord.exe','loader/version.dll')+@(Get-ChildItem "$payload\signatures" -File | ForEach-Object {"signatures/$($_.Name)"})) {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,"$payload\$rel",$rel)|Out-Null
    }
    [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,"$work\updater-manifest.json",'updater-manifest.json')|Out-Null
} finally {$archive.Dispose()}
$lines=@($exe,$zip)|ForEach-Object { (Get-FileHash "$assets\$_").Hash.ToLowerInvariant()+'  '+$_ }
[IO.File]::WriteAllLines("$assets\SHA256SUMS",$lines,$utf8)
Copy-Item "$assets\SHA256SUMS" "$assets\SHA256SUMS.txt"
if($KeyPath){
    & $minisign -S -s $KeyPath -m "$assets\SHA256SUMS" -t "astercord $Version"
    if($LASTEXITCODE -ne 0){throw 'minisign signing failed'}
    & $minisign -V -p $pub -m "$assets\SHA256SUMS"
    if($LASTEXITCODE -ne 0){throw 'Signature did not verify with compiled public key'}
}
foreach($f in Get-ChildItem $assets -File){
    $prior=Join-Path $out $f.Name
    if(Test-Path -LiteralPath $prior){[IO.Directory]::CreateDirectory("$work\previous")|Out-Null; Copy-Item -LiteralPath $prior -Destination "$work\previous"}
}
if(!$KeyPath -and (Test-Path -LiteralPath "$out\SHA256SUMS.minisig")) {throw 'Refusing to mix unsigned output with a previous signature'}
Copy-Item "$assets\*" $out
$lines
Write-Host "Artifacts for tag v$Version in $assets. No upload performed."
} finally {
    Pop-Location
    foreach($n in $names){[Environment]::SetEnvironmentVariable($n,$save[$n])}
}
