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
& (Join-Path $PSScriptRoot 'Assert-PublishPayload.ps1') -Directory $stage
$appVersion=[Reflection.AssemblyName]::GetAssemblyName((Join-Path $stage 'EdgeNotificationHub.dll')).Version.ToString(3)
if($appVersion -ne $version){throw "Setup version $version differs from application $appVersion"}
$commit=git -C $root rev-parse HEAD
if($LASTEXITCODE){throw 'Could not identify the source commit'}
$changes=git -C $root status --porcelain
if($LASTEXITCODE){throw 'Could not check the source tree'}
& $Compiler /Q "/DVersion=$version" "/DPayload=$stage" "/DDestination=$output" @options "$PSScriptRoot/Hub.iss"
if($LASTEXITCODE -or !(Test-Path $file)){throw 'Setup compilation failed'}
[pscustomobject]@{
    Version=$version
    Commit=$commit
    Dirty=[bool]$changes
    File=(Split-Path -Leaf $file)
    SHA256=(Get-FileHash $file).Hash
    AppSHA256=(Get-FileHash -LiteralPath (Join-Path $stage 'EdgeNotificationHub.dll')).Hash
    DownloadBytes=(Get-Item $file).Length
    PayloadBytes=(Get-ChildItem -LiteralPath $stage -File -Recurse -Force | Measure-Object Length -Sum).Sum
} | ConvertTo-Json | Tee-Object -FilePath "$file.json"
