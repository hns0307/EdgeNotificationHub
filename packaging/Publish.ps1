param([string]$OutputRoot, [switch]$Baseline)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$tools = Join-Path $PSScriptRoot 'Tools.proj'
dotnet restore $tools --locked-mode -p:NuGetAudit=false
if ($LASTEXITCODE) { throw 'Restore failed' }
$sdk = dotnet msbuild $tools -getProperty:PkgMicrosoft_Windows_SDK_BuildTools
$makeAppx = Join-Path $sdk 'bin\10.0.26100.0\x64\makeappx.exe'
if (!(Test-Path -LiteralPath $makeAppx)) { throw 'MakeAppx not found' }

# Only publish output from this invocation enters the MSIX. No profiles or extra user files.
$stage = Join-Path $PSScriptRoot ('obj\stage-' + [Guid]::NewGuid().ToString('N'))
if (!$OutputRoot) { $OutputRoot = Join-Path $root 'artifacts' }
$portable = Join-Path $OutputRoot 'win-x64'
$package = Join-Path $OutputRoot 'EdgeNotificationHub-0.5.5-x64-unsigned.msix'
if ((Test-Path -LiteralPath $package) -or (Test-Path -LiteralPath $portable)) {
    throw 'Release output already exists. Choose a fresh -OutputRoot.'
}
dotnet publish (Join-Path $root 'src\EdgeNotificationHub') -c Release -r win-x64 --self-contained true -p:NuGetAudit=false -o $stage
if ($LASTEXITCODE) { throw 'Publish failed' }
if (!$Baseline) {
    $symbols = Join-Path $OutputRoot 'symbols'
    New-Item -ItemType Directory -Force -Path $symbols | Out-Null
    Get-ChildItem $stage -File -Filter '*.pdb' | Move-Item -Destination $symbols -Force
}
& (Join-Path $PSScriptRoot 'Assert-PublishPayload.ps1') -Directory $stage
New-Item -ItemType Directory -Force -Path $portable | Out-Null
Get-ChildItem -LiteralPath $stage | Copy-Item -Destination $portable -Recurse -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'AppxManifest.xml') -Destination $stage
$assets = New-Item -ItemType Directory -Path (Join-Path $stage 'Assets')
Add-Type -AssemblyName System.Drawing
foreach ($entry in @{ Store=50; Tile=150; Icon=44 }.GetEnumerator()) {
    $size = $entry.Value
    $bmp = [Drawing.Bitmap]::new($size, $size)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $ink = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#BDF38B'))
    try {
        $g.Clear([Drawing.ColorTranslator]::FromHtml('#121C19'))
        $g.ScaleTransform(($size / 44.0), ($size / 44.0))
        $g.FillRectangle($ink, 8, 8, 4, 28)
        $g.FillRectangle($ink, 16, 8, 20, 7)
        $g.FillRectangle($ink, 16, 19, 16, 6)
        $g.FillRectangle($ink, 16, 29, 20, 7)
        $bmp.Save((Join-Path $assets.FullName ($entry.Key + '.png')), [Drawing.Imaging.ImageFormat]::Png)
    } finally { $ink.Dispose(); $g.Dispose(); $bmp.Dispose() }
}
& $makeAppx pack /d $stage /p $package /no
if ($LASTEXITCODE) { throw 'MakeAppx pack failed' }
Write-Output $package
& (Join-Path $PSScriptRoot 'Verify.ps1') -OutputRoot $OutputRoot
