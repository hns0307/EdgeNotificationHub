$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dir = Join-Path $root '.nuget\gh-2.107.0'
$exe = Join-Path $dir 'gh.exe'
$expected = '76F889FFBBAE5EA459B92E11208BCF1D88A60F915655B5C39100E4033D900CF3'
if (!(Test-Path -LiteralPath $exe)) {
    New-Item -Path $dir -ItemType Directory -Force | Out-Null
    $zip = Join-Path $dir 'gh.zip'
    Invoke-WebRequest 'https://github.com/cli/cli/releases/download/v2.107.0/gh_2.107.0_windows_amd64.zip' -OutFile $zip
    if ((Get-FileHash $zip).Hash -ne 'c3614688f33174151507c695fecdcf6cb66455106a6c6bcd765d6b1ef71c2135') { throw 'Unexpected GitHub CLI archive' }
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    try { [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry('bin/gh.exe'), $exe) }
    finally { $archive.Dispose() }
}
if ((Get-FileHash $exe).Hash -ne $expected) { throw 'Unexpected GitHub CLI executable' }
