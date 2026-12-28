<# LIGHT-01/LIGHT-04/LIGHT-05: build the light update of a release from the release-manifest.json
   files of the releases it updates (the previous one, or several). It contains only the files
   that differ from any of them or are new, deletes the ones any of them had and this release no
   longer ships, and before changing anything checks that every installed file it leaves alone is
   already this release's (installer/Pathweft.iss, LightBase). No publication; staging stays in
   the caller's scratch folder. #>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string[]]$BaseManifest,
    [Parameter(Mandatory)][string]$PublishRoot,
    [Parameter(Mandatory)][string]$DeliveryRoot,
    [Parameter(Mandatory)][string]$Scratch,
    [string]$Compiler='D:\Tools\InnoSetup\6.7.4\ISCC.exe',
    [string]$Script=(Join-Path (Split-Path $PSScriptRoot) 'installer/Pathweft.iss'),
    [string[]]$Define=@(),
    [switch]$RequirePreviousRelease,
    # LIGHT-06: the package for the releases the normal one leaves out
    [switch]$Older,
    # only say which releases it would update and how large the files are
    [switch]$Plan
)
$ErrorActionPreference='Stop'
function Read-Manifest([string]$path){
    $text=[IO.File]::ReadAllText($path).TrimStart([char]0xFEFF)
    $manifest=$text|ConvertFrom-Json
    $files=@{}
    foreach($file in $manifest.files){$files[$file.path.Replace('/','\')]=$file}
    [pscustomobject]@{version=$manifest.version;files=$files;sha256=(Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash}
}
$publish=[IO.Path]::GetFullPath($PublishRoot)
$next=Read-Manifest (Join-Path $publish 'release-manifest.json')
$version=$next.version
# newest first; a release's own manifest or a newer one among the bases is left out
$seen=[Collections.Generic.HashSet[string]]::new();$bases=@($BaseManifest|ForEach-Object{Read-Manifest $_}|Where-Object{[version]$_.version -lt [version]$version}|Sort-Object {[version]$_.version} -Descending|Where-Object{$seen.Add($_.version)})
if($bases.Count -eq 0){throw "No base older than $version."}
# LIGHT-05: the previous published release must be a base, or its users get the full installer instead of the light update.
$repo=Split-Path $PSScriptRoot
if($RequirePreviousRelease){
    $published=@(git -C $repo tag --list 'v*' 2>$null|ForEach-Object{$_.Substring(1)}|Where-Object{$_ -match '^\d+\.\d+\.\d+$' -and [version]$_ -lt [version]$version}|Sort-Object {[version]$_} -Descending)
    if($published.Count -and !($bases|Where-Object{$_.version -eq $published[0]})){throw "The previous release $($published[0]) has no base manifest; its users would download the full installer instead of the light update."}
}
# LIGHT-06: a base brings every file that changed since it. One release with a new LibreOffice or new preview engines made every later
# package carry them, for as long as an older release was listed. So the normal package updates the newest releases only for as long
# as that keeps it small; the ones before them, twenty in all, get the package named update-older.
$bases=@($bases|Select-Object -First 20)
$union=[Collections.Generic.HashSet[string]]::new();[long]$size=0;[long]$first=0;$recent=0
foreach($b in $bases){
    foreach($path in $next.files.Keys){if((!$b.files.ContainsKey($path) -or $b.files[$path].sha256 -ne $next.files[$path].sha256) -and $union.Add($path)){$size+=[long]$next.files[$path].bytes}}
    if($recent -eq 0){$first=$size}elseif($size -gt [Math]::Max(1.25*$first,$first+64MB)){break}
    $recent++
}
$bases=@(if($Older){$bases|Select-Object -Skip $recent}else{$bases|Select-Object -First $recent})
if($Plan){[pscustomobject]@{version=$version;bases=@($bases|ForEach-Object version)};return}
if($bases.Count -eq 0){return} # every listed release is in the normal package
$name="Pathweft-$version-update"+$(if($Older){'-older'})
$base=$bases[0]
$scratchRoot=[IO.Path]::GetFullPath($Scratch)
$stage=Join-Path $scratchRoot 'light-files'
if(Test-Path -LiteralPath $stage){throw "Light staging already exists: $stage"}
[void][IO.Directory]::CreateDirectory($stage)

$changed=[Collections.Generic.List[string]]::new()
foreach($path in $next.files.Keys){foreach($b in $bases){if(!$b.files.ContainsKey($path) -or $b.files[$path].sha256 -ne $next.files[$path].sha256){$changed.Add($path);break}}}
$changed=@($changed|Sort-Object)
$removed=@($bases|ForEach-Object{$_.files.Keys}|Where-Object{!$next.files.ContainsKey($_)}|Sort-Object -Unique)
foreach($path in $changed + 'release-manifest.json'){
    $target=Join-Path $stage $path
    [void][IO.Directory]::CreateDirectory((Split-Path $target))
    Copy-Item -LiteralPath (Join-Path $publish $path) -Destination $target
}

# LIGHT-04 logical check: each base plus this package plus the deletions is exactly the new release
$stagedHash=@{}
foreach($path in $changed){$stagedHash[$path]=(Get-FileHash -LiteralPath (Join-Path $stage $path) -Algorithm SHA256).Hash}
foreach($b in $bases){foreach($path in $next.files.Keys){
    $hash=if($stagedHash.ContainsKey($path)){$stagedHash[$path]}elseif($b.files.ContainsKey($path)){$b.files[$path].sha256}else{$null}
    if($hash -ne $next.files[$path].sha256){throw "The light update would leave $path different from $version when updating $($b.version)."}
}}
foreach($path in $removed){if($next.files.ContainsKey($path) -or (Test-Path -LiteralPath (Join-Path $stage $path))){throw "Removed file is still shipped: $path"}}
if((Get-FileHash -LiteralPath (Join-Path $stage 'release-manifest.json') -Algorithm SHA256).Hash -ne $next.sha256){throw 'The staged file list differs from the release.'}

# Lists for the installer: "<sha256> <relative path>": LIGHT-05, the files it leaves alone, which must already be
# this release's, then the files it writes, checked after
$utf8=[Text.UTF8Encoding]::new($true)
$check=Join-Path $scratchRoot 'light-base.txt'
$verify=Join-Path $scratchRoot 'light-new.txt'
$removal=Join-Path $scratchRoot 'light-removed.iss'
[IO.File]::WriteAllLines($check,[string[]]@($next.files.Keys|Where-Object{!$stagedHash.ContainsKey($_)}|Sort-Object|ForEach-Object{$next.files[$_].sha256+' '+$_}),$utf8)
[IO.File]::WriteAllLines($verify,[string[]](@($changed|ForEach-Object{$next.files[$_].sha256+' '+$_})+($next.sha256+' release-manifest.json')),$utf8)
[IO.File]::WriteAllLines($removal,[string[]](@('; files Pathweft '+(@($bases|ForEach-Object version) -join ', ')+' had and '+$version+' no longer ships')+@($removed|ForEach-Object{'Type: files; Name: "{app}\'+$_+'"; BeforeInstall: SetRemovedAside('''+$_.Replace("'","''")+''')'})),$utf8)

$arguments=@("/DAppVersion=$version","/DPublishRoot=$publish","/DDeliveryRoot=$DeliveryRoot","/DLightBase=$($base.version)","/DLightRoot=$stage","/DLightCheck=$check","/DLightVerify=$verify","/DLightRemoved=$removal","/DLightName=$name")+@($Define|ForEach-Object{"/D$_"})
& $Compiler @arguments $Script /Q
if($LASTEXITCODE -ne 0){throw 'Light update compilation failed.'}
$package=Get-Item -LiteralPath (Join-Path $DeliveryRoot "$name.exe")
# base/baseManifestSha256: the newest base, as updaters before LIGHT-05 read it; bases: every release it updates
$description=[ordered]@{version=$version;base=$base.version;baseManifestSha256=$base.sha256.ToLowerInvariant();bases=@($bases|ForEach-Object{[ordered]@{version=$_.version;manifestSha256=$_.sha256.ToLowerInvariant()}});installer="$name.exe";bytes=$package.Length;sha256=(Get-FileHash -LiteralPath $package.FullName -Algorithm SHA256).Hash.ToLowerInvariant();changed=$changed.Count;removed=$removed.Count}
$description|ConvertTo-Json -Depth 4|Set-Content -LiteralPath (Join-Path $DeliveryRoot "$name.json") -Encoding utf8
[pscustomobject]$description
