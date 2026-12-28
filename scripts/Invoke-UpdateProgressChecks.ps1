[CmdletBinding()]
# DownloadsService: a built pathweft-downloadd.exe for the package; PreviousDownloadsService: an earlier build, the one that runs during the update.
param([string]$RunRoot='D:/Temp/pathweft-s8-delivery/update-native',[string]$Compiler='D:/Tools/InnoSetup/6.7.4/ISCC.exe',[Parameter(Mandatory)][string]$DownloadsService,[Parameter(Mandatory)][string]$PreviousDownloadsService)
$ErrorActionPreference='Stop'
$repo=Split-Path -Parent $PSScriptRoot
$run=[IO.Path]::GetFullPath($RunRoot)
if($run -notmatch '^D:\\Temp\\pathweft-s8-delivery\\update-native(?:-[a-f0-9]+)?$' -or (Test-Path $run)){throw 'Use a new exact owned native-update verification root.'}
$id='{84E8B650-1350-4C15-A1CE-FC2FD3575895}'
$registration='Software\Microsoft\Windows\CurrentVersion\Uninstall\'+$id+'_is1'
$baseline=[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($registration)
if($baseline){$baseline.Dispose();throw 'Preserve an existing verification installer identity.'}
[void][IO.Directory]::CreateDirectory($run)
$env:TEMP=$env:TMP=Join-Path $run 'temp';[void][IO.Directory]::CreateDirectory($env:TEMP)
& (Join-Path $PSScriptRoot 'Build-ShellRouter.ps1') -OutputRoot (Join-Path $run 'native') -ProgressReceiver
if($LASTEXITCODE -ne 0){throw 'Installer fixture compilation failed.'}
$payload=Join-Path $run 'payload';$delivery=Join-Path $run 'delivery'
foreach($path in @($payload,$delivery)){[void][IO.Directory]::CreateDirectory($path)}
Copy-Item (Join-Path $run 'native/x64/InstallerProgressReceiver.exe') (Join-Path $payload 'Pathweft.exe')
foreach($arch in @('x64','x86')){Copy-Item (Join-Path $run ('native/'+$arch+'/PathweftShell.dll')) (Join-Path $payload ('PathweftShell-'+$arch+'.dll'))}
# CORE-42: the integration module is an update module, replaced only when it changed.
$payloadModule=Join-Path $payload 'services\integration';[void][IO.Directory]::CreateDirectory($payloadModule)
foreach($arch in @('x64','x86')){Copy-Item (Join-Path $run ('native/'+$arch+'/PathweftShell.dll')) (Join-Path $payloadModule ('PathweftShell-'+$arch+'.dll'))}
Copy-Item (Join-Path $run 'native/x64/pathweft-integration.exe') (Join-Path $payloadModule 'pathweft-integration.exe')
# SHELL-06: this process holds an installed handler loaded, as Explorer or a browser would.
Add-Type -Namespace Fixture -Name Loader -MemberDefinition '[DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] public static extern IntPtr LoadLibraryW(string path); [DllImport("kernel32.dll")] public static extern bool FreeLibrary(IntPtr module);'
$bytes=New-Object byte[] (1024*1024);[Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
[IO.File]::WriteAllBytes((Join-Path $payload 'deployed.bin'),$bytes)
# UPDATE-06: a file copied before deployed.bin, a library a program holds loaded, and the downloads service
[IO.File]::WriteAllBytes((Join-Path $payload 'a-first.bin'),$bytes[0..4095])
Copy-Item (Join-Path $payload 'PathweftShell-x86.dll') (Join-Path $payload 'Held.dll')
$payloadDownloads=Join-Path $payload 'services\downloads';[void][IO.Directory]::CreateDirectory($payloadDownloads)
Copy-Item -LiteralPath $DownloadsService -Destination (Join-Path $payloadDownloads 'pathweft-downloadd.exe')
if((Get-FileHash $DownloadsService).Hash -eq (Get-FileHash $PreviousDownloadsService).Hash){throw 'The previous downloads service must be another build.'}
& $Compiler '/DAppVersion=1.1.14' ('/DAppIdGuid='+$id) '/DProgressVerification' ('/DPublishRoot='+$payload) ('/DDeliveryRoot='+$delivery) (Join-Path $repo 'installer/Pathweft.iss') /Q
if($LASTEXITCODE -ne 0){throw 'Actual progress-enabled installer did not compile.'}
Add-Type -Path (Join-Path $repo 'tests/UpdateProgressObserver.cs')
$setup=Join-Path $delivery 'Pathweft-1.1.14-setup.exe'
$checks=New-Object Collections.Generic.List[object]
function Check([bool]$value,[string]$criterion){$checks.Add(@{criterion=$criterion;passed=$value});if(!$value){throw $criterion}}
foreach($case in @(@{name='dark100';scale=100;back=0x141414;ink=0xF6EEE8;accent=0xAA8050},@{name='light100';scale=100;back=0xF3F3F3;ink=0x202020;accent=0x805020},@{name='dark150';scale=150;back=0x141414;ink=0xF6EEE8;accent=0xAA8050},@{name='light150';scale=150;back=0xF3F3F3;ink=0x202020;accent=0x805020},@{name='failed-prepare';scale=100;back=0x141414;ink=0xF6EEE8;accent=0xAA8050},@{name='failed-copy';scale=100;back=0x141414;ink=0xF6EEE8;accent=0xAA8050},@{name='downloads-running';scale=100;back=0x141414;ink=0xF6EEE8;accent=0xAA8050})){
    $folder=Join-Path $run $case.name;$destination=Join-Path $folder 'installed'
    [void][IO.Directory]::CreateDirectory($destination)
    Copy-Item (Join-Path $payload 'Pathweft.exe') (Join-Path $destination 'Pathweft.exe')
    $held=[IntPtr]::Zero;$heldModule=[IntPtr]::Zero;$heldLibrary=[IntPtr]::Zero;$locked=$null;$service=$null;$starter=$null
    if($case.name -eq 'dark100'){
        # CORE-42: an unchanged integration module, its handler loaded by a caller, is left in place.
        [void][IO.Directory]::CreateDirectory((Join-Path $destination 'services'))
        Copy-Item -LiteralPath $payloadModule -Destination (Join-Path $destination 'services\integration') -Recurse
        $heldModule=[Fixture.Loader]::LoadLibraryW((Join-Path $destination 'services\integration\PathweftShell-x64.dll'))
        Check ($heldModule -ne [IntPtr]::Zero) 'The fixture holds the installed integration module handler loaded'
        Copy-Item (Join-Path $payload 'PathweftShell-x64.dll') (Join-Path $destination 'PathweftShell-x64.dll')
        foreach($arch in @('x64','x86')){Copy-Item (Join-Path $payload ('PathweftShell-'+$arch+'.dll')) (Join-Path $destination ('PathweftShell-1.1.13-'+$arch+'.dll'))}
        $held=[Fixture.Loader]::LoadLibraryW((Join-Path $destination 'PathweftShell-x64.dll'))
        Check ($held -ne [IntPtr]::Zero) 'The fixture holds the previous handler loaded before the update'
        try{Remove-Item -LiteralPath (Join-Path $destination 'PathweftShell-x64.dll') -ErrorAction Stop;$replaceable=$true}catch{$replaceable=$false}
        Check (!$replaceable) 'A loaded handler cannot be deleted in place'
    }
    if($case.name -eq 'dark100'){
        Copy-Item (Join-Path $payload 'PathweftShell-x64.dll') (Join-Path $destination 'Held.dll')
        $heldLibrary=[Fixture.Loader]::LoadLibraryW((Join-Path $destination 'Held.dll'))
        Check ($heldLibrary -ne [IntPtr]::Zero) 'The fixture holds an application library loaded before the update'
    }
    $previous=@{}
    if($case.name -eq 'failed-copy'){
        # UPDATE-06: the copy fails half way, at a file nothing may touch; what came before it has been replaced already
        foreach($name in @('a-first.bin','PathweftShell-x64.dll','PathweftShell-x86.dll','services\integration\PathweftShell-x64.dll','services\downloads\pathweft-downloadd.exe','deployed.bin')){
            $file=Join-Path $destination $name;[void][IO.Directory]::CreateDirectory((Split-Path $file))
            if($name -like '*downloadd.exe'){Copy-Item -LiteralPath $PreviousDownloadsService -Destination $file}else{[IO.File]::WriteAllText($file,'previous '+$name)}
            $previous[$name]=(Get-FileHash $file).Hash
        }
        $locked=[IO.File]::Open((Join-Path $destination 'deployed.bin'),'Open','Read','None')
    }
    if($case.name -eq 'downloads-running'){
        # UPDATE-06: the service runs and something starts it again and again, as a program that asks for a download does
        $serviceFile=Join-Path $destination 'services\downloads\pathweft-downloadd.exe';[void][IO.Directory]::CreateDirectory((Split-Path $serviceFile))
        Copy-Item -LiteralPath $PreviousDownloadsService -Destination $serviceFile
        $serviceProfile=Join-Path $folder 'profile';[void][IO.Directory]::CreateDirectory((Join-Path $serviceProfile 'downloads'))
        [IO.File]::WriteAllText((Join-Path $serviceProfile 'downloads\enabled.txt'),'1')
        [IO.File]::WriteAllText((Join-Path $serviceProfile 'downloads\settings.json'),'{"hosts":{"dailyUpdate":false},"clicknload":{"enabled":false}}')
        $service=Start-Process -FilePath $serviceFile -ArgumentList @('run','--profile',$serviceProfile) -WindowStyle Hidden -PassThru
        Check (!$service.WaitForExit(3000)) 'The fixture runs the previous downloads service'
        $starting=[hashtable]::Synchronized(@{run=$true;tries=0;refused=0})
        $starter=Start-ThreadJob -ArgumentList $starting,$serviceFile,$serviceProfile -ScriptBlock {
            param($state,$file,$profile)
            while($state.run){
                $info=[Diagnostics.ProcessStartInfo]::new($file);$info.UseShellExecute=$false;$info.CreateNoWindow=$true
                foreach($arg in @('run','--profile',$profile)){$info.ArgumentList.Add($arg)}
                $state.tries++;try{[Diagnostics.Process]::Start($info).Dispose()}catch{$state.refused++}
                [Threading.Thread]::Sleep(100)
            }
        }
    }
    if($case.name -eq 'failed-prepare'){[IO.File]::WriteAllText((Join-Path $destination 'prepare-fail.flag'),'Deliberate fixture-only preparation refusal.')}
    $eventName='Local\Pathweft-Progress114-'+[guid]::NewGuid().ToString('N')
    $observer=[UpdateProgressObserver]::new($eventName)
    $report=Join-Path $folder 'phase.txt';$phases=New-Object Collections.Generic.List[object]
    $start=[Diagnostics.ProcessStartInfo]::new($setup);$start.UseShellExecute=$false;$start.CreateNoWindow=$true;$start.WindowStyle='Hidden'
    $muted=if($case.name.StartsWith('light')){0x565656}else{0xAEAEAE}
    $track=if($case.name.StartsWith('light')){0xDADADA}else{0x2C2C2C}
    foreach($arg in @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/NOICONS','/TASKS=','/RESTARTAPP=1',('/DIR='+$destination),('/LOG='+(Join-Path $folder 'setup.log')),('/TESTREPORT='+$report),('/TESTEVENT='+$eventName),('/TESTSCALE='+$case.scale),('/UPDATEBACK='+$case.back),('/UPDATEINK='+$case.ink),('/UPDATEMUTED='+$muted),('/UPDATEACCENT='+$case.accent),('/UPDATETRACK='+$track))){$start.ArgumentList.Add($arg)}
    $failure=$null;$foreground=[UpdateProgressObserver]::GetForegroundWindow();$installed=$false
    try{
        $observer.Start($start)
        while($observer.Wait() -eq 0){
            try{
                $lines=[IO.File]::ReadAllLines($report)
                $phase=$lines[0];$handle=[long]$lines[1];$percent=[int]$lines[2]
                $owner=[UpdateProgressObserver]::Owner($handle)
                [UpdateProgressObserver]::Capture($handle,(Join-Path $folder ('frame-'+$phases.Count+'.bmp')))
                $phases.Add(@{phase=$phase;percent=$percent;owner=$owner;heading=$lines[3];status=$lines[4];detail=$lines[5];back=[long]$lines[6];accent=[long]$lines[7];width=[int]$lines[8];height=[int]$lines[9]})
                Check ($owner -gt 0 -and [long]$lines[6] -eq $case.back -and [long]$lines[7] -eq $case.accent) ('Actual installer owns the '+$case.name+' themed progress phase: '+$phase)
                $currentForeground=[UpdateProgressObserver]::GetForegroundWindow()
                Check ([UpdateProgressObserver]::Owner($currentForeground.ToInt64()) -ne $owner -and [UpdateProgressObserver]::Owner($currentForeground.ToInt64()) -ne $observer.Process.Id) ('Hidden native '+$case.name+' phase performs no foreground takeover: '+$phase)
            }catch{if(!$failure){$failure=$_}}
            finally{[void]$observer.Continue.Set()}
        }
        $observer.Process.WaitForExit();$code=$observer.Process.ExitCode
        $phases|ConvertTo-Json -Depth 5|Set-Content (Join-Path $folder 'phases.json')
        if($failure){throw $failure}
        if($case.name -eq 'failed-prepare'){
            Check ($code -ne 0 -and @($phases|Where-Object phase -eq 'Update could not finish').Count -eq 1 -and !@($phases|Where-Object phase -eq 'Update installed').Count) 'Real failed installer preparation reports failure without a success phase'
            Check (!(Test-Path (Join-Path $destination 'deployed.bin'))) 'Failed preparation replaces no application payload'
        }elseif($case.name -eq 'failed-copy'){
            Check ($code -ne 0 -and @($phases|Where-Object phase -eq 'Update could not finish').Count -eq 1 -and !@($phases|Where-Object phase -eq 'Update installed').Count) 'An update whose copy fails reports the failure'
            $locked.Dispose();$locked=$null
            $setupLog=Get-Content -LiteralPath (Join-Path $folder 'setup.log') -Raw
            Check ($setupLog.Contains('-- File entry --') -and $setupLog.Contains((Join-Path $destination 'a-first.bin'))) 'The failed update had already replaced files when it stopped'
            $wrong=@($previous.Keys|Where-Object{$file=Join-Path $destination $_;!(Test-Path -LiteralPath $file) -or (Get-FileHash $file).Hash -ne $previous[$_]})
            Check ($wrong.Count -eq 0) ('A failed update puts every previous file back, the shell handlers included'+$(if($wrong){': not '+($wrong -join ', ')}))
            Check (!@(Get-ChildItem -LiteralPath $destination -Filter '*.old' -File -Recurse).Count) 'A failed update leaves no renamed file behind'
        }else{
            if($starter){
                $starting.run=$false;[void](Wait-Job $starter)
                Check ($starting.tries -gt 5 -and $starting.refused -gt 0) ('Something tried to start the downloads service throughout the update ('+$starting.tries+' times, '+$starting.refused+' refused)')
                Check ($service.WaitForExit(1000)) 'The update stops the running downloads service through its renamed program'
                Check ((Get-FileHash $serviceFile).Hash -eq (Get-FileHash $DownloadsService).Hash) 'The update replaces the downloads service although it is started again and again'
                Check (@($phases|Where-Object phase -eq 'Stopping downloads').Count -eq 1) 'The update says that it stops the downloads'
            }
            Check ($code -eq 0) ('Actual '+$case.name+' deployment and restart dispatch finish successfully')
            $installed=$true
            $percentages=@($phases|Where-Object phase -eq 'Installing files'|ForEach-Object percent)
            Check ($percentages.Count -ge 2 -and $percentages[-1] -eq 100 -and @($phases|Where-Object phase -eq 'Restoring integration').Count -eq 1 -and @($phases|Where-Object phase -eq 'Opening Pathweft').Count -eq 1) ('Actual '+$case.name+' installer callbacks report file progress, integration and reopen phases')
            Check ((Get-FileHash (Join-Path $destination 'deployed.bin')).Hash -eq (Get-FileHash (Join-Path $payload 'deployed.bin')).Hash) ('Actual '+$case.name+' deployment preserves source payload bytes')
            $calls=Get-Content (Join-Path $destination 'calls.txt')
            Check (@($calls|Where-Object{$_ -eq '--desktop-launch --resume-agent '}).Count -eq 1 -and @($calls|Where-Object{$_ -eq '--desktop-launch '}).Count -eq 1) ('Actual '+$case.name+' deployment invokes helper restoration and reopening once')
            foreach($arch in @('x64','x86')){Check ((Get-FileHash (Join-Path $destination ('PathweftShell-'+$arch+'.dll'))).Hash -eq (Get-FileHash (Join-Path $payload ('PathweftShell-'+$arch+'.dll'))).Hash) ('Actual '+$case.name+' deployment installs the fixed-name '+$arch+' handler')}
            foreach($name in @('PathweftShell-x64.dll','PathweftShell-x86.dll','pathweft-integration.exe')){Check ((Get-FileHash (Join-Path $destination ('services\integration\'+$name))).Hash -eq (Get-FileHash (Join-Path $payloadModule $name)).Hash) ('Actual '+$case.name+' deployment has the integration module '+$name)}
            $setupLog=Get-Content -LiteralPath (Join-Path $folder 'setup.log') -Raw
            if($heldModule -ne [IntPtr]::Zero){
                Check ($setupLog.Contains('The integration module is unchanged; it is left in place.') -and !@(Get-ChildItem -LiteralPath (Join-Path $destination 'services\integration') -Filter '*.old').Count) 'An update leaves the unchanged integration module, loaded by its caller, in place'
                Check (@((Get-Process -Id $PID).Modules|Where-Object{$_.BaseAddress -eq $heldModule -and $_.FileName -eq (Join-Path $destination 'services\integration\PathweftShell-x64.dll')}).Count -eq 1) 'The caller keeps the integration module handler loaded under its own name'
            }else{
                Check ($setupLog.Contains('The integration module changed; its files are replaced.')) ('Actual '+$case.name+' deployment installs the missing integration module')
            }
            if($heldLibrary -ne [IntPtr]::Zero){
                Check ((Get-FileHash (Join-Path $destination 'Held.dll')).Hash -eq (Get-FileHash (Join-Path $payload 'Held.dll')).Hash -and @(Get-ChildItem -LiteralPath $destination -Filter 'Held.dll.*.old').Count -eq 1) 'An application library in use is set aside and replaced'
            }else{
                Check (!@(Get-ChildItem -LiteralPath $destination -Filter '*.old' -File -Recurse).Count) ('Actual '+$case.name+' deployment deletes the files it replaced')
            }
            if($held -ne [IntPtr]::Zero){
                $aside=@(Get-ChildItem -LiteralPath $destination -Filter 'PathweftShell-x64.dll.*.old')
                Check ($aside.Count -eq 1) 'The update moved the held handler aside instead of failing or closing its caller'
                Check (!@(Get-ChildItem -LiteralPath $destination -Filter 'PathweftShell-1.1.13-*').Count) 'The update removed the per-version handlers of the earlier release'
                # Windows keeps reporting a loaded module under the name it was loaded from.
                Check (@((Get-Process -Id $PID).Modules|Where-Object{$_.BaseAddress -eq $held}).Count -eq 1) 'The caller keeps its handler loaded through the update'
                try{Remove-Item -LiteralPath $aside[0].FullName -ErrorAction Stop;$freed=$true}catch{$freed=$false}
                Check (!$freed) 'The moved copy is the one the caller still has loaded'
            }
        }
    }finally{
        $observer.Dispose()
        if($locked){$locked.Dispose()}
        if($starter){$starting.run=$false;[void](Wait-Job $starter);Remove-Job $starter;$service.Dispose()}
        if($heldLibrary -ne [IntPtr]::Zero){[void][Fixture.Loader]::FreeLibrary($heldLibrary)}
        if($held -ne [IntPtr]::Zero){[void][Fixture.Loader]::FreeLibrary($held)}
        if($heldModule -ne [IntPtr]::Zero){[void][Fixture.Loader]::FreeLibrary($heldModule)}
        $key=[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($registration)
        try{$installed=$null -ne $key;if($key -and $key.GetValue('InstallLocation').TrimEnd('\') -ne $destination){throw 'Test installation ownership changed; preserve it.'}}finally{if($key){$key.Dispose()}}
        if($installed){
            $uninstall=Start-Process -FilePath (Join-Path $destination 'unins000.exe') -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART') -WindowStyle Hidden -PassThru
            $uninstall.WaitForExit();if($uninstall.ExitCode -ne 0){throw 'Owned fixture uninstall did not complete.'};$uninstall.Dispose()
            Check (!@(Get-ChildItem -LiteralPath $destination -Filter '*.old' -File -Recurse -ErrorAction SilentlyContinue).Count) ('Uninstalling '+$case.name+' leaves no renamed file')
            Check (!@(Get-ChildItem -LiteralPath $destination -Filter 'PathweftShell-*' -ErrorAction SilentlyContinue).Count) ('Uninstalling '+$case.name+' leaves no handler file')
            Check (!@(Get-ChildItem -LiteralPath (Join-Path $destination 'services') -File -Recurse -ErrorAction SilentlyContinue).Count) ('Uninstalling '+$case.name+' leaves no integration module file')
        }
    }
}
# LIGHT-04: the light update of a fixture release, built by the release script from the base's
# file list and run with the actual installer over an actual full installation of that base.
function Write-FixtureManifest([string]$root,[string]$version){
    $files=@(Get-ChildItem -LiteralPath $root -File -Recurse|Where-Object Name -NE 'release-manifest.json'|Sort-Object FullName|ForEach-Object{[ordered]@{path=[IO.Path]::GetRelativePath($root,$_.FullName).Replace('\','/');bytes=$_.Length;sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash}})
    [ordered]@{product='Pathweft';version=$version;files=$files}|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $root 'release-manifest.json') -Encoding utf8
}
function Write-FixtureBytes([string]$path){$data=New-Object byte[] (256*1024);[Security.Cryptography.RandomNumberGenerator]::Fill($data);[void][IO.Directory]::CreateDirectory((Split-Path $path));[IO.File]::WriteAllBytes($path,$data)}
function Invoke-FixtureSetup([string]$file,[string]$destination,[string]$log){
    $process=Start-Process -FilePath $file -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/NOICONS','/TASKS=','/RESTARTAPP=1',('/DIR='+$destination),('/LOG='+$log)) -WindowStyle Hidden -PassThru
    $process.WaitForExit();$code=$process.ExitCode;$process.Dispose();$code
}
$lightBase=Join-Path $run 'light-base';$lightNext=Join-Path $run 'light-next'
$baseDelivery=Join-Path $run 'light-base-delivery';$lightDelivery=Join-Path $run 'light-delivery'
foreach($path in @($lightBase,$baseDelivery,$lightDelivery)){[void][IO.Directory]::CreateDirectory($path)}
foreach($name in @('Pathweft.exe','PathweftShell-x64.dll','PathweftShell-x86.dll')){Copy-Item (Join-Path $payload $name) (Join-Path $lightBase $name)}
foreach($name in @('kept.bin','changed.bin','removed.bin','data\nested.bin')){Write-FixtureBytes (Join-Path $lightBase $name)}
Write-FixtureManifest $lightBase '1.1.13'
Copy-Item -LiteralPath $lightBase -Destination $lightNext -Recurse
Write-FixtureBytes (Join-Path $lightNext 'changed.bin');Remove-Item -LiteralPath (Join-Path $lightNext 'removed.bin');Write-FixtureBytes (Join-Path $lightNext 'data\added.bin')
Write-FixtureManifest $lightNext '1.1.14'
# LIGHT-05: an earlier release the update also covers, a skipped release away: kept.bin was different, old.bin was shipped
$lightOld=Join-Path $run 'light-old'
Copy-Item -LiteralPath $lightBase -Destination $lightOld -Recurse
Write-FixtureBytes (Join-Path $lightOld 'kept.bin');Write-FixtureBytes (Join-Path $lightOld 'old.bin')
Write-FixtureManifest $lightOld '1.1.12'
foreach($fixture in @(@('1.1.13',$lightBase),@('1.1.12',$lightOld))){
    & $Compiler ('/DAppVersion='+$fixture[0]) ('/DAppIdGuid='+$id) '/DProgressVerification' ('/DPublishRoot='+$fixture[1]) ('/DDeliveryRoot='+$baseDelivery) (Join-Path $repo 'installer/Pathweft.iss') /Q
    if($LASTEXITCODE -ne 0){throw 'The light base fixture installer did not compile.'}
}
$light=& (Join-Path $PSScriptRoot 'New-LightUpdate.ps1') -BaseManifest @((Join-Path $lightBase 'release-manifest.json'),(Join-Path $lightOld 'release-manifest.json')) -PublishRoot $lightNext -DeliveryRoot $lightDelivery -Scratch (Join-Path $run 'light-stage') -Compiler $Compiler -Define @('ProgressVerification',('AppIdGuid='+$id))
Check ($light.changed -eq 3 -and $light.removed -eq 2 -and $light.base -eq '1.1.13' -and $light.installer -eq 'Pathweft-1.1.14-update.exe') 'The light update holds only the files changed since either release and removes the ones either shipped'
Check ((@($light.bases|ForEach-Object version) -join ',') -eq '1.1.13,1.1.12') 'The light update lists every release it updates, newest first'
$lightSetup=Join-Path $lightDelivery 'Pathweft-1.1.14-update.exe'
$described=Get-Content -LiteralPath (Join-Path $lightDelivery 'Pathweft-1.1.14-update.json') -Raw|ConvertFrom-Json
Check ($described.sha256 -eq (Get-FileHash $lightSetup).Hash.ToLowerInvariant() -and $described.baseManifestSha256 -eq (Get-FileHash (Join-Path $lightBase 'release-manifest.json')).Hash.ToLowerInvariant()) 'The light update description names its package and base file list'
$nextFiles=@((Get-Content -LiteralPath (Join-Path $lightNext 'release-manifest.json') -Raw|ConvertFrom-Json).files)
foreach($case in @('light-applies','light-earlier-base','light-changed-file','light-failed-copy')){
    $folder=Join-Path $run $case;$destination=Join-Path $folder 'installed';[void][IO.Directory]::CreateDirectory($folder)
    $installed=$false
    try{
        $baseVersion=if($case -eq 'light-earlier-base'){'1.1.12'}else{'1.1.13'}
        $code=Invoke-FixtureSetup (Join-Path $baseDelivery "Pathweft-$baseVersion-setup.exe") $destination (Join-Path $folder 'base.log');$installed=$true
        Check ($code -eq 0) ($case+': the full base release installs')
        Remove-Item -LiteralPath (Join-Path $destination 'calls.txt')
        # LIGHT-05: the installer checks the files it leaves alone (kept.bin is in the package, since 1.1.12's differs)
        if($case -eq 'light-changed-file'){Write-FixtureBytes (Join-Path $destination 'data\nested.bin')}
        $before=@{};foreach($name in @('changed.bin','removed.bin','release-manifest.json')){$before[$name]=(Get-FileHash (Join-Path $destination $name)).Hash}
        $locked=if($case -eq 'light-failed-copy'){[IO.File]::Open((Join-Path $destination 'changed.bin'),'Open','Read','None')}
        try{$code=Invoke-FixtureSetup $lightSetup $destination (Join-Path $folder 'light.log')}finally{if($locked){$locked.Dispose()}}
        $calls=@(Get-Content (Join-Path $destination 'calls.txt'))
        if($case -in @('light-applies','light-earlier-base')){
            Check ($code -eq 0) ($case+': the light update installs over '+$baseVersion)
            Check (!@($nextFiles|Where-Object{(Get-FileHash -LiteralPath (Join-Path $destination $_.path)).Hash -ne $_.sha256}).Count) ($case+': after the light update every file is the new release one')
            Check ((Get-FileHash (Join-Path $destination 'release-manifest.json')).Hash -eq (Get-FileHash (Join-Path $lightNext 'release-manifest.json')).Hash -and !(Test-Path (Join-Path $destination 'removed.bin')) -and !(Test-Path (Join-Path $destination 'old.bin'))) ($case+': the light update writes the new file list and deletes the files the release no longer ships')
            $key=[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($registration)
            try{Check ($key.GetValue('DisplayVersion') -eq '1.1.14') ($case+': the installation is registered as the new version')}finally{$key.Dispose()}
            Check (@($calls|Where-Object{$_ -eq '--desktop-launch '}).Count -eq 1 -and !@($calls|Where-Object{$_ -like '*--full-update*'}).Count) ($case+': the light update reopens Pathweft normally')
            Check (!@(Get-ChildItem -LiteralPath $destination -Filter '*.old' -File -Recurse).Count) ($case+': the light update deletes the files it replaced')
        }elseif($case -eq 'light-failed-copy'){
            Check ($code -ne 0) ($case+': a light update whose copy fails reports it')
            $wrong=@((Get-Content -LiteralPath (Join-Path $lightBase 'release-manifest.json') -Raw|ConvertFrom-Json).files|Where-Object{$file=Join-Path $destination $_.path;!(Test-Path -LiteralPath $file) -or (Get-FileHash -LiteralPath $file).Hash -ne $_.sha256})
            Check ($wrong.Count -eq 0 -and !@(Get-ChildItem -LiteralPath $destination -Filter '*.old' -File -Recurse).Count) ($case+': the previous version is whole again, the files the release no longer ships included')
        }else{
            Check ($code -ne 0) ($case+': the light update refuses an installation that is not its base')
            Check (!@($before.Keys|Where-Object{(Get-FileHash (Join-Path $destination $_)).Hash -ne $before[$_]}).Count -and !(Test-Path (Join-Path $destination 'data\added.bin'))) ($case+': the refused light update changes nothing')
            Check (@($calls|Where-Object{$_ -eq '--desktop-launch --full-update '}).Count -eq 1 -and !@($calls|Where-Object{$_ -like '--prepare-update*'}).Count) ($case+': Pathweft reopens to install the full update')
            Check ((Get-Content -LiteralPath (Join-Path $folder 'light.log') -Raw) -match 'Light update not used') ($case+': the setup log names the differing file')
        }
    }finally{
        $key=[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($registration)
        try{if($key -and $key.GetValue('InstallLocation').TrimEnd('\') -ne $destination){throw 'Test installation ownership changed; preserve it.'};$installed=$null -ne $key}finally{if($key){$key.Dispose()}}
        if($installed){
            $uninstall=Start-Process -FilePath (Join-Path $destination 'unins000.exe') -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART') -WindowStyle Hidden -PassThru
            $uninstall.WaitForExit();if($uninstall.ExitCode -ne 0){throw 'Owned fixture uninstall did not complete.'};$uninstall.Dispose()
            Check (!@(@($nextFiles.path)+'removed.bin'+'old.bin'|Where-Object{Test-Path (Join-Path $destination $_)}).Count) ($case+': uninstalling removes the files of every release')
        }
    }
}
$remaining=[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($registration)
try{Check ($null -eq $remaining) 'The actual test uninstaller removes only its distinct installation identity'}finally{if($remaining){$remaining.Dispose()}}
$checks|ConvertTo-Json -Depth 5|Set-Content (Join-Path $run 'checks.json')
Write-Output ('Native progress verification passed: '+$run)
