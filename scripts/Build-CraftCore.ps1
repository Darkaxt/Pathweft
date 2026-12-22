[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('wordcraft','deckcraft','gridcraft','photocraft','vectorcraft','figcraft','pdfcraft')][string]$Engine,
    # Prepare stages the bridge and prints the cargo command, folder and environment
    # to run through the Rust build gate, which starts only cargo itself. Complete
    # checks the finished build against the pinned lock and writes its receipt.
    [Parameter(Mandatory)][ValidateSet('Prepare','Complete')][string]$Phase,
    [ValidateSet('Build','Test','Fixtures')][string]$Operation='Build',
    [string]$ScratchRoot='D:\Temp\pathweft-s16\craft-cores',
    [string]$CacheRoot='D:\BuildCache\Pathweft',
    [string]$Manifest,
    [string]$ArchivesRoot='D:\BuildCache\Pathweft\office\sources',
    [string]$FixtureRoot
)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$scratch=[IO.Path]::GetFullPath($ScratchRoot)
if($scratch -notin @('D:\Temp\pathweft-s13-s9-s11\craft-cores','D:\Temp\pathweft-s16\craft-cores')){throw 'Use the registered native compiler root.'}
if(!$Manifest){$Manifest=Join-Path $root 'vendor/Office/runtime-manifest.json'}
$Manifest=[IO.Path]::GetFullPath($Manifest)
$donor=Join-Path $scratch "sources/$Engine"
$bridge=Join-Path $donor 'apps/pathweft-office-bridge'
$target=Join-Path $scratch 'target/native'
if(!(Test-Path -LiteralPath (Join-Path $donor 'Cargo.lock'))){throw 'Prepare the hash-verified pinned donor source first.'}
$stamp=Join-Path $bridge 'pathweft-build-inputs.txt'
# fixtures.rs is a separate example that writes test files; it is not part of the library.
function Get-InputFiles {@((Join-Path $bridge 'Cargo.toml'))+@(Get-ChildItem -LiteralPath (Join-Path $bridge 'src') -File|Where-Object Name -ne 'fixtures.rs'|Sort-Object Name|ForEach-Object FullName)}
function Get-InputHashes {@(Get-InputFiles|ForEach-Object{(Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash}) -join ':'}

function Get-Patches {
    # Only Prepare edits: a completed build must have been made with the edits.
    $check=@(if($Phase -eq 'Complete'){'--check'})
    $json=& python -B (Join-Path $PSScriptRoot 'Apply-CraftSourcePatches.py') --engine $Engine --source $donor @check
    if($LASTEXITCODE){throw 'A reviewed source edit does not fit the pinned source.'}
    return ,@($json|ConvertFrom-Json)
}

if($Phase -eq 'Prepare'){
    [void](Get-Patches)
    [void][IO.Directory]::CreateDirectory((Join-Path $bridge 'src'))
    Copy-Item -LiteralPath (Join-Path $root "native/office/$Engine/Cargo.toml") -Destination $bridge
    foreach($folder in @("native/office/$Engine/src",'native/office/common')){
        foreach($source in Get-ChildItem -LiteralPath (Join-Path $root $folder) -Filter '*.rs' -File){Copy-Item -LiteralPath $source.FullName -Destination (Join-Path $bridge 'src')}
    }
    if(!(Test-Path -LiteralPath $stamp) -or [IO.File]::ReadAllText($stamp) -ne (Get-InputHashes)){
        # Copy-Item preserves source timestamps. An edit made while an earlier build
        # runs may therefore predate that build's final Cargo fingerprint. Changed
        # staged inputs must be newer than that fingerprint before invoking Cargo.
        foreach($file in Get-InputFiles){[IO.File]::SetLastWriteTimeUtc($file,[DateTime]::UtcNow)}
    }
    $fonts=Join-Path $scratch "fonts/$Engine"
    if(!(Test-Path -LiteralPath (Join-Path $fonts 'fonts/manifest.txt'))){throw 'Prepare the exact release-pinned Craft font source first.'}
    $temp=Join-Path $scratch 'temp';[void][IO.Directory]::CreateDirectory($temp)
    $toolchains=Join-Path $CacheRoot 'rustup-craft'
    $compiler=Join-Path $toolchains 'toolchains/1.100.0-x86_64-pc-windows-msvc/bin'
    $vs=& 'C:/Program Files (x86)/Microsoft Visual Studio/Installer/vswhere.exe' -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if(!$vs){throw 'Windows native toolchain is unavailable.'}
    $vc=Join-Path $vs ('VC/Tools/MSVC/'+(Get-Content (Join-Path $vs 'VC/Auxiliary/Build/Microsoft.VCToolsVersion.default.txt') -Raw).Trim())
    $sdk='C:/Program Files (x86)/Windows Kits/10';$sdkVersion='10.0.26100.0'
    $environment=[ordered]@{
        RUSTUP_HOME=$toolchains
        CARGO_HOME=Join-Path $CacheRoot 'cargo'
        # One serial compiler tree lets the bridges reuse identical pinned
        # dependencies instead of recompiling and retaining a copy for each.
        CARGO_TARGET_DIR=$target
        TEMP=$temp
        TMP=$temp
        CRAFT_FONTS_DIR=$fonts
        CRAFT_FONTS_REQUIRED='1'
        RUSTC=Join-Path $compiler 'rustc.exe'
        PATH=(Join-Path $vc 'bin/Hostx64/x64')+';'+$compiler+';'+$env:PATH
        LIB=(Join-Path $vc 'lib/x64')+';'+(Join-Path $sdk "Lib/$sdkVersion/um/x64")+';'+(Join-Path $sdk "Lib/$sdkVersion/ucrt/x64")
        INCLUDE=(Join-Path $vc 'include')+';'+(Join-Path $sdk "Include/$sdkVersion/um")+';'+(Join-Path $sdk "Include/$sdkVersion/ucrt")+';'+(Join-Path $sdk "Include/$sdkVersion/shared")
    }
    if($Engine -eq 'vectorcraft'){
        # Desktop VectorCraft reads its fonts from a folder beside the program, else from
        # this build's own folder. A preview core has neither once delivered: compile every
        # face in, and leave the build folder's path out.
        $environment.VECTORCRAFT_EMBED_FONTS='1'
        $environment.VECTORCRAFT_PACKAGED='1'
    }
    # The pinned upstream workspace, lock and patches govern its dependencies.
    # Only the Pathweft bridge is selected; no donor UI, CLI or MCP is built.
    $package=@('--release','--package',"pathweft-$Engine",'--manifest-path',(Join-Path $bridge 'Cargo.toml'))
    $command=@(Join-Path $compiler 'cargo.exe')
    if($Operation -eq 'Fixtures'){
        if(!$FixtureRoot){throw 'Exact fixture output is required.'}
        $command+=@('run')+$package+@('--example','pathweft-fixtures','--',[IO.Path]::GetFullPath($FixtureRoot))
    }else{$command+=@($Operation.ToLowerInvariant())+$package}
    @{engine=$Engine;operation=$Operation;command=$command;cwd=$donor;environment=$environment}|ConvertTo-Json -Depth 4
    return
}

& python -B (Join-Path $PSScriptRoot 'Verify-CraftCoreLock.py') --engine $Engine --scratch-root $scratch --manifest $Manifest --archives-root $ArchivesRoot
if($LASTEXITCODE -ne 0){throw 'The native bridge changed pinned upstream dependencies.'}
$patches=Get-Patches
$inputHashes=Get-InputHashes
$dll=Join-Path $target ('release/pathweft_'+$Engine+'.dll')
$newest=Get-InputFiles|ForEach-Object{[IO.File]::GetLastWriteTimeUtc($_)}|Sort-Object|Select-Object -Last 1
if([IO.File]::GetLastWriteTimeUtc($dll) -lt $newest){throw 'The library is older than its bridge source.'}
& python -B (Join-Path $PSScriptRoot 'Verify-CraftCorePaths.py') --library $dll --root $scratch --root $CacheRoot
if($LASTEXITCODE -ne 0){throw 'The library would open files of this build.'}
[IO.File]::WriteAllText($stamp,$inputHashes)
$receipt=@{engine=$Engine;operation=$Operation;dll=$dll;bytes=(Get-Item -LiteralPath $dll).Length;sha256=(Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash.ToLowerInvariant();inputHashes=$inputHashes;source=(@((Get-Content -LiteralPath $Manifest -Raw|ConvertFrom-Json).apps)|Where-Object id -eq $Engine).sourceCommit;sourcePatches=$patches}
$receipts=Join-Path $scratch 'receipts';[void][IO.Directory]::CreateDirectory($receipts)
$receipt|ConvertTo-Json -Depth 4|Set-Content -LiteralPath (Join-Path $receipts "$Engine-$Operation.json") -Encoding utf8
$receipt|ConvertTo-Json -Depth 4
