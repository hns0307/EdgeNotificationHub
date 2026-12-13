param([string]$Compiler, [switch]$Baseline)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
if (!$Compiler) { $Compiler=(Get-Command ISCC.exe -ErrorAction Stop).Source }
$version=([version]([xml](Get-Content "$PSScriptRoot/AppxManifest.xml" -Raw)).Package.Identity.Version).ToString(3)
$stage=Join-Path $root ('packaging/obj/setup-' + [guid]::NewGuid().ToString('N'))
$output=Join-Path $root 'artifacts/release'
$options=@()
if($Baseline) { $output=Join-Path $output 'baseline'; $options+='/DBaseline' }
New-Item -ItemType Directory -Force -Path $output | Out-Null
$file=Join-Path $output "EdgeNotificationHub-$version-Setup-x64.exe"
if(Test-Path $file){throw "Existing output: $file"}
if(!(Test-Path "$root/packaging/Hub.iss")){throw "Setup script missing"}
dotnet publish "$root/src/EdgeNotificationHub" -c Release -r win-x64 --self-contained true -p:NuGetAudit=false -o $stage
if($LASTEXITCODE){throw 'Publish failed'}
if(!$Baseline){
    $symbols=Join-Path $root 'artifacts/symbols'
    New-Item -Type Directory -Force $symbols | Out-Null
    Get-ChildItem $stage -Filter *.pdb -File | Move-Item -Destination $symbols -Force
}
foreach($name in 'EdgeNotificationHub.exe','coreclr.dll','PresentationFramework.dll','e_sqlite3.dll','THIRD-PARTY-NOTICES.md','licenses/Inno-Setup.txt'){
    if(!(Test-Path -LiteralPath (Join-Path $stage $name) -PathType Leaf)){throw "Missing $name"}
}
$all=Get-ChildItem -LiteralPath $stage -Recurse -Force
if(Test-Path (Join-Path $stage 'tools/gh.exe')){throw 'Unexpected bundled CLI'}
if($all | Where-Object { ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $_.Name -match '(?i)\.(db|sqlite|pfx|p12|pem|key|env|log|cer)(-|$)|^(todoist\.project\.json|hosts\.yml|auth\.json|\.env)$' }){throw 'Unexpected local files'}
& $Compiler /Q "/DVersion=$version" "/DPayload=$stage" "/DDestination=$output" @options "$PSScriptRoot/Hub.iss"
if($LASTEXITCODE -or !(Test-Path $file)){throw 'Setup compilation failed'}
[pscustomobject]@{Commit=(git -C $root rev-parse HEAD);File=(Split-Path -Leaf $file);SHA256=(Get-FileHash $file).Hash;DownloadBytes=(Get-Item $file).Length;PayloadBytes=($all|Where-Object { !$_.PSIsContainer }|Measure-Object Length -Sum).Sum} | ConvertTo-Json | Tee-Object -FilePath "$file.json"
