#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Executable,
    [string]$ScratchRoot='D:\Temp\pathweft-s13-s9-s11',
    [ValidateSet('full','drive','administrator','maintenance','performance-adoption','performance','performance-ui','performance-analysis','performance-timeline','performance-native','network','settings','games','downloads','office','office-extraction','office-reference','office-fallback','office-formats','photo-core','vector-core','fig-core','pdf-core','policies','formats','runtime','sizes','space','space-entry','space-refresh','space-ui','indexed-sizes','live-indexed-sizes','index-service','content-index','content-live','existing','pdf','ebook','modes','preview-selection','shortcuts','missing-tabs','browse-120','icons','menus','menus-ui','menus-properties','menus-shell','jump-lists','windows','transfers','transfer-progress','transfer-differences','transfers-clipboard','tools','browse','workflows-22','light-update','maintenance-packages','thermals','lights','automations','other-pcs')][string]$Scenario='full',
    [string]$MenuDesktop,
    [string]$FixtureSource,
    [string]$MediaInputs,
    # EBOOK-01: a library folder for the read-only eBook pass, passed explicitly rather than through the caller's environment.
    [string]$EbookLibrary,
    # Design review only: a folder the network scenario renders its screens into.
    [string]$NetworkCapture,
    # THERM: the published hardware service, run in console mode on a test pipe with a scratch data folder.
    [string]$HardwareService,
    # DL: the built downloads service (pathweft-downloadd.exe) for the downloads scenario.
    [string]$DownloadsService,
    # DL: optional comma-separated subset of downloads scenario parts (base, folders, links, hosts, mirrors, blocked, details, atonce, unpack, options, programs).
    [string]$DownloadsParts,
    # AMB: the light engine's test program (cargo test, lib) for the lights scenario; its lights and displays are pretended.
    [string]$LightsEngine,
    [switch]$WithoutMediaInfo
)
$ErrorActionPreference='Stop'
# Source-built renderer libraries run in Pathweft's own supervised worker. They
# are not registered Craft CLI/MCP application workloads or gate dependencies.
$scratch=[IO.Path]::GetFullPath($ScratchRoot)
if($scratch -notin @('D:\Temp\pathweft-s13-s9-s11','D:\Temp\pathweft-s16','D:\Temp\pathweft-transfer-progress','D:\Temp\pathweft-s18','D:\Temp\pathweft-s39','D:\Temp\pathweft-s40','D:\Temp\pathweft-s41-junction-fix','D:\Temp\pathweft-s44-maintenance','D:\Temp\pathweft-s106')){throw 'Exact registered task root required.'}
$run=Join-Path $scratch ('specialists-'+[guid]::NewGuid().ToString('N'))
$cleanup='C:/Users/darka/.agents/skills/transactional-cleanup/scripts/invoke_transactional_cleanup.py'
$profile=Join-Path $run 'profile'
$temp=Join-Path $run 'temp'
foreach($path in @($run,$profile,$temp)){[void][IO.Directory]::CreateDirectory($path)}
if($WithoutMediaInfo){
    if($Scenario -ne 'runtime' -or !$FixtureSource){throw 'Missing-runtime check needs its exact scenario and owned audio fixture.'}
    $copy=Join-Path $run 'app';[void][IO.Directory]::CreateDirectory($copy)
    foreach($file in Get-ChildItem -LiteralPath (Split-Path -Parent $Executable) -File){Copy-Item -LiteralPath $file.FullName -Destination $copy}
    $Executable=Join-Path $copy 'Pathweft.exe'
    $source=[IO.Path]::GetFullPath($FixtureSource)
    if($source -notmatch '^D:\\Temp\\pathweft-s13-s9-s11\\specialists-[a-f0-9]{32}$'){throw 'Owned audio fixture source required.'}
    Copy-Item -LiteralPath (Join-Path $source 'audio.wav') -Destination $run
}
$start=[Diagnostics.ProcessStartInfo]::new([IO.Path]::GetFullPath($Executable))
$start.ArgumentList.Add('--verify-s8-appearance='+$run)
if($Scenario -in @('menus','menus-properties','menus-shell','indexed-sizes','space-ui','performance-native','transfers-clipboard','tools','browse')){
    if(!$MenuDesktop -or !(Test-Path -LiteralPath $MenuDesktop)){throw 'Menu checks require the private native desktop launcher.'}
    $start.FileName=[IO.Path]::GetFullPath($MenuDesktop)
    $start.ArgumentList.Clear()
    $start.ArgumentList.Add([IO.Path]::GetFullPath($Executable))
    $start.ArgumentList.Add($run)
    if($Scenario -in @('menus-shell','indexed-sizes','space-ui','performance-native','tools','browse')){$start.ArgumentList.Add('--shell-only')}
}
$start.UseShellExecute=$false
$start.CreateNoWindow=$true
$start.WindowStyle='Hidden'
$start.Environment['PATHWEFT_PROFILE']=$profile
$start.Environment['PATHWEFT_TEST_HIDDEN']='1'
$start.Environment['PATHWEFT_VERIFY_SPECIALISTS13']='1'
$start.Environment['PATHWEFT_SPECIALIST_SCENARIO']=$Scenario
if($FixtureSource){$start.Environment['PATHWEFT_SPECIALIST_FIXTURE_SOURCE']=[IO.Path]::GetFullPath($FixtureSource)}
if($EbookLibrary){$start.Environment['PATHWEFT_EBOOK_LIBRARY']=$EbookLibrary}
if($NetworkCapture){$start.Environment['PATHWEFT_NETWORK_CAPTURE']=[IO.Path]::GetFullPath($NetworkCapture)}
if($MediaInputs){$start.Environment['PATHWEFT_SPECIALIST_MEDIA_INPUTS']=[IO.Path]::GetFullPath($MediaInputs)}
if($Scenario -eq 'browse'){$start.Environment['PATHWEFT_RCLONE']=(Get-Command rclone -CommandType Application -ErrorAction Stop|Select-Object -First 1).Source}
if($Scenario -eq 'performance-native'){$start.Environment['PATHWEFT_PERFORMANCE_LOAD']=Join-Path (Split-Path -Parent $MenuDesktop) 'PerformanceLoad.exe'}
if($Scenario -in 'thermals','lights'){
    if(!$HardwareService -or !(Test-Path -LiteralPath $HardwareService -PathType Leaf)){throw 'The published hardware service (pathweft-hardwared.exe) is required.'}
    $id=[guid]::NewGuid().ToString('N')
    $start.Environment['PATHWEFT_VERIFY_HARDWARE_EXE']=[IO.Path]::GetFullPath($HardwareService)
    $start.Environment['PATHWEFT_VERIFY_HARDWARE_PIPE']='Pathweft.Hardware.Verify.'+$id
    $start.Environment['PATHWEFT_VERIFY_THRM_PIPE']='THRM-Verify-'+$id
    $start.Environment['PATHWEFT_VERIFY_HARDWARE_DATA']=Join-Path $run 'hardware-data'
}
if($LightsEngine){$start.Environment['PATHWEFT_VERIFY_LIGHTS_EXE']=(Resolve-Path -LiteralPath $LightsEngine).Path}
if($Scenario -eq 'other-pcs'){
    if(!$HardwareService -or !(Test-Path -LiteralPath $HardwareService -PathType Leaf)){throw 'The published hardware service (pathweft-hardwared.exe) is required.'}
    $start.Environment['PATHWEFT_VERIFY_HARDWARE_EXE']=[IO.Path]::GetFullPath($HardwareService)
}
if($Scenario -eq 'downloads'){
    if(!$DownloadsService -or !(Test-Path -LiteralPath $DownloadsService -PathType Leaf)){throw 'The built downloads service (pathweft-downloadd.exe) is required.'}
    [IO.File]::WriteAllText((Join-Path $profile '.downloads-scenario-owned'),$run)
    $start.ArgumentList.Clear()
    $start.ArgumentList.Add('--verify-downloads')
    $start.ArgumentList.Add((Join-Path $run 'results.json'))
    $start.Environment['PATHWEFT_DOWNLOADD']=[IO.Path]::GetFullPath($DownloadsService)
    if($DownloadsParts){$start.Environment['PATHWEFT_DOWNLOADS_PARTS']=$DownloadsParts}
}
if($Scenario -eq 'existing'){
    if(!$MediaInputs){throw 'Actual SDR/audio/DV fixture inventory required.'}
    $start.Environment['PATHWEFT_MEDIA113_INPUTS']=[IO.Path]::GetFullPath($MediaInputs)
    $start.Environment['PATHWEFT_VERIFY_DEPS117']='1'
}
$start.Environment['PATHWEFT_SPECIALIST_INPUTS']=Join-Path $PSScriptRoot '../.local/evidence/2026-11-04-specialists/inputs'
$start.Environment['TEMP']=$temp
$start.Environment['TMP']=$temp
[IO.File]::WriteAllLines((Join-Path $profile 'settings.txt'),@('theme.native=1','theme.mode=dark','animations=0','tray=0','wine=0','taskbarsearch=0','lastseen=1.1.17',"tabs.Left=$run","tabs.Right=$run"))
Write-Output ('Fixture: '+$run)
$process=[Diagnostics.Process]::Start($start)
$process.WaitForExit()
$receiptPath=Join-Path $run 'results.json'
if(!(Test-Path -LiteralPath $receiptPath)){throw "Original verification process $($process.Id) exited $($process.ExitCode) without a receipt: $run"}
$receipt=Get-Content -LiteralPath $receiptPath -Raw | ConvertFrom-Json
$expectedPid=$process.Id
if($Scenario -in @('menus','menus-properties','menus-shell','indexed-sizes','space-ui','performance-native','transfers-clipboard','tools','browse')){
    $desktop=Get-Content (Join-Path $run 'desktop-receipt.json') -Raw|ConvertFrom-Json
    if(!$desktop.jobEmpty -or $desktop.exitCode -ne $process.ExitCode){throw 'Private native desktop tree is not verified empty.'}
    $expectedPid=$desktop.childPid
}
if($receipt.pid -ne $expectedPid -or $receipt.result -ne $process.ExitCode){throw 'Original process and verification receipt differ.'}
if($Scenario -in @('existing','icons','office','office-extraction','office-reference','office-fallback','office-formats','photo-core','vector-core','fig-core','pdf-core','modes','menus','menus-ui','menus-properties','menus-shell','jump-lists','windows','transfers')){
    @{pid=$receipt.pid;result=$receipt.result;checks=$receipt.checks.Count;failures=@($receipt.checks|Where-Object {$_.passed -eq $false -or $_.failure});receipt=$receiptPath}|ConvertTo-Json -Depth 10
}else{$receipt | ConvertTo-Json -Depth 10}
Write-Output ('Fixture: '+$run)
# A passing run's fixture is spent; remove it (a failed run keeps it for diagnosis).
if($process.ExitCode -eq 0){
    $env:TEMP=$env:TMP=$scratch
    & python -I $cleanup remove --path $run --evidence "Hidden $Scenario verification passed; its fixture and scratch profile are spent." | Out-Null
    if($LASTEXITCODE -ne 0){Write-Warning "Could not remove $run; remove it with transactional-cleanup."}
}
exit $process.ExitCode
