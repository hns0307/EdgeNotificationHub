# PowerShell 7. Fixture ZIP exercises the packaging checks without MakeAppx or a signing key.
$ErrorActionPreference = 'Stop'
$packaging = Join-Path $PSScriptRoot '../packaging'
$tmp = [IO.Directory]::CreateTempSubdirectory('HubZip-').FullName
$app = Join-Path $tmp 'win-x64'
$target = Join-Path $tmp 'test.zip'
function Build-TestZip {
    & (Join-Path $packaging 'New-SimplePortableZip.ps1') -OutputRoot $tmp -OutputZip $target | Out-Null
}
function Assert-Rejected([string]$message) {
    try { Build-TestZip }
    catch {
        if ($_.Exception.Message.Contains($message) -and !(Test-Path $target)) { return }
        throw
    }
    throw "Expected failure matching $message"
}
try {
    $stage = Join-Path $tmp 'stage'
    New-Item -Type Directory -Path "$stage/licenses" -Force | Out-Null
    foreach ($name in 'EdgeNotificationHub.exe','EdgeNotificationHub.dll','WinRT.Runtime.dll',
        'Microsoft.Windows.SDK.NET.dll','licenses/GitHub-CLI-LICENSE.txt','THIRD-PARTY-NOTICES.md') {
        Set-Content -LiteralPath "$stage/$name" -Value $name
    }
    Copy-Item $stage $app -Recurse
    Copy-Item "$packaging/AppxManifest.xml" $stage
    New-Item -Type Directory -Path "$stage/Assets" | Out-Null
    foreach ($name in 'Assets/Icon.png','Assets/Tile.png','Assets/Store.png','AppxBlockMap.xml') {
        Set-Content -LiteralPath "$stage/$name" -Value $name
    }
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, "$tmp/EdgeNotificationHub-0.5.3-x64-unsigned.msix")
    foreach ($extra in 'notes.txt','obsolete.dll') {
        Set-Content "$app/$extra" 'local'
        Assert-Rejected "Unexpected portable files: $extra"
        Remove-Item "$app/$extra"
    }
    $dll = 'EdgeNotificationHub.dll'
    Remove-Item "$app/$dll"
    Assert-Rejected "Missing or duplicate portable file $dll"
    Set-Content "$app/$dll" 'changed'
    Assert-Rejected "Mismatched file $dll"
    Copy-Item "$stage/$dll" "$app/$dll" -Force
    Build-TestZip
    $zip = [IO.Compression.ZipFile]::OpenRead($target)
    try {
        if (!$zip.GetEntry("App/$dll") -or !$zip.GetEntry('文档与许可/licenses/GitHub-CLI-LICENSE.txt')) {
            throw 'Verified payload or license missing'
        }
    } finally { $zip.Dispose() }
    'PASS portable ZIP rejects extra, missing and changed files and includes verified payload'
} finally { Remove-Item -LiteralPath $tmp -Recurse -Force }
