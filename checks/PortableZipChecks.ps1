# PowerShell 7. Fixture ZIP exercises the packaging checks without MakeAppx or a signing key.
$ErrorActionPreference = 'Stop'
$packaging = Join-Path $PSScriptRoot '../packaging'
$tmp = [IO.Directory]::CreateTempSubdirectory('HubZip-').FullName
$app = Join-Path $tmp 'win-x64'
$target = Join-Path $tmp 'test.zip'
$package = Join-Path $tmp 'EdgeNotificationHub-0.5.5-x64-unsigned.msix'
function Build-TestPackage {
    if (Test-Path -LiteralPath $package) { Remove-Item -LiteralPath $package }
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, $package)
}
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
    New-Item -Type Directory -Path $stage | Out-Null
    Copy-Item "$packaging/../licenses" $stage -Recurse
    foreach ($name in 'EdgeNotificationHub.exe','EdgeNotificationHub.dll','WinRT.Runtime.dll',
        'Microsoft.Windows.SDK.NET.dll','THIRD-PARTY-NOTICES.md',
        'coreclr.dll','PresentationFramework.dll','e_sqlite3.dll','EdgeNotificationHub.runtimeconfig.json','library.dll') {
        Set-Content -LiteralPath "$stage/$name" -Value $name
    }
    Set-Content -LiteralPath "$stage/EdgeNotificationHub.deps.json" -Value '{
        "runtimeTarget":{"name":"mock/win-x64"},
        "targets":{"mock/win-x64":{"lib":{"runtime":{"lib/library.dll":{}}}}}
    }'
    # Deliberately use different formatting from the checkout to identify the ZIP's source.
    $example = 'todoist.project.example.json'
    $template = '{"repository":"OWNER/REPO","projectId":""}'
    Set-Content -LiteralPath "$stage/$example" -Value $template -NoNewline
    Copy-Item $stage $app -Recurse
    Copy-Item "$packaging/AppxManifest.xml" $stage
    New-Item -Type Directory -Path "$stage/Assets" | Out-Null
    foreach ($name in 'Assets/Icon.png','Assets/Tile.png','Assets/Store.png','AppxBlockMap.xml') {
        Set-Content -LiteralPath "$stage/$name" -Value $name
    }
    # A matching pair is insufficient if the publish step included user files
    # or omitted dependencies in both formats.
    foreach ($invalid in @(
        '{"projectId":"synthetic-project","repository":"OWNER/REPO"}',
        '{"projectId":"","repository":"sample/private"}',
        '{"projectId":"","repository":"OWNER/REPO","token":"fixture"}',
        '{"projectId":"fixture","projectId":"","repository":"OWNER/REPO"}',
        '{"projectId":null,"repository":"OWNER/REPO"}',
        '{"projectId":""}',
        '{invalid'
    )) {
        Set-Content -LiteralPath "$stage/$example" -Value $invalid
        Copy-Item -LiteralPath "$stage/$example" -Destination "$app/$example" -Force
        Build-TestPackage
        Assert-Rejected 'Invalid Todoist example'
    }
    Set-Content -LiteralPath "$stage/$example" -Value $template -NoNewline
    Copy-Item -LiteralPath "$stage/$example" -Destination "$app/$example" -Force
    foreach ($extra in 'github.dpapi','licenses/local.txt','EdgeNotificationHub.Checks.dll','layout.sqlite3') {
        Set-Content "$app/$extra" 'fixture'
        Copy-Item "$app/$extra" "$stage/$extra"
        Build-TestPackage
        Assert-Rejected "Unexpected publish file: $extra"
        Remove-Item "$app/$extra","$stage/$extra"
    }
    foreach ($missing in 'licenses/Inno-Setup.txt','coreclr.dll','library.dll') {
        Move-Item "$stage/$missing" "$tmp/removed"
        Remove-Item "$app/$missing"
        Build-TestPackage
        Assert-Rejected "Missing publish files: $missing"
        Copy-Item "$tmp/removed" "$app/$missing"
        Move-Item "$tmp/removed" "$stage/$missing"
    }
    Build-TestPackage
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
        if ($zip.GetEntry("App/$example")) { throw 'Duplicate portable example' }
        $stream = $zip.GetEntry($example).Open()
        try { $hash = (Get-FileHash -InputStream $stream).Hash } finally { $stream.Dispose() }
        if ($hash -ne (Get-FileHash -LiteralPath "$app/$example").Hash) {
            throw 'ZIP did not use the verified Todoist example'
        }
        $guide = [IO.StreamReader]::new($zip.GetEntry('使用说明.txt').Open())
        try { $instructions = $guide.ReadToEnd() } finally { $guide.Dispose() }
        if (!$instructions.Contains('双击 App\EdgeNotificationHub.exe') -or !$zip.GetEntry('App/EdgeNotificationHub.exe') -or
            !$zip.GetEntry('App/coreclr.dll') -or !$zip.GetEntry('App/PresentationFramework.dll') -or !$zip.GetEntry('启动 Hub.cmd')) {
            throw 'Expected direct EXE instructions, self-contained desktop runtime and compatible launcher'
        }
        if (!$zip.GetEntry("App/$dll") -or !$zip.GetEntry('文档与许可/licenses/GitHub-CLI-LICENSE.txt')) {
            throw 'Verified payload or license missing'
        }
    } finally { $zip.Dispose() }
    'PASS only the verified, unconfigured Todoist template enters the portable ZIP'
    'PASS #34 portable EXE, private runtime and optional compatibility launcher'
    'PASS payload and portable ZIP reject private files, missing runtime, dependencies, licenses and mismatched files'

    # Simulate the Setup metadata, without compiling or running any installer.
    $baseline = New-Item -ItemType Directory -Path "$tmp/baseline"
    $installer = "$tmp/EdgeNotificationHub-fixture-Setup-x64.exe"
    Set-Content $installer 'fixture'
    $meta = @{ PayloadBytes=456; Commit='fixture'; Dirty=$false; SHA256=(Get-FileHash $installer).Hash; AppSHA256=(Get-FileHash "$app/$dll").Hash }
    $meta | ConvertTo-Json | Set-Content "$installer.json"
    Move-Item $target "$tmp/EdgeNotificationHub-fixture-win-x64-simple.zip"
    Copy-Item "$tmp/EdgeNotificationHub-*" $baseline.FullName
    $measure = Join-Path $packaging 'Measure-Release.ps1'
    & $measure -Root $tmp | Out-Null
    $report = Join-Path $tmp 'size-summary.md'
    foreach ($change in 'Commit','AppSHA256','Dirty') {
        $different = $meta.Clone()
        $different[$change] = if ($change -eq 'Dirty') { $true } else { 'different' }
        $different | ConvertTo-Json | Set-Content "$installer.json"
        try { & $measure -Root $tmp -SummaryPath $report | Out-Null }
        catch {
            if ($_.Exception.Message.StartsWith('Cannot compare different')) { continue }
            throw
        }
        finally { $meta | ConvertTo-Json | Set-Content -LiteralPath "$installer.json" }
        throw "Comparison accepted inconsistent $change"
    }
    'PASS release comparison rejects different commits or application binaries'

    # Both Setup builds must identify the application they contain. An installer
    # checksum alone cannot be compared with the DLL in the portable ZIP and MSIX.
    foreach ($file in "$installer.json", (Join-Path $baseline.FullName (Split-Path -Leaf "$installer.json"))) {
        foreach ($value in 'missing', $null, '', 'not-a-hash') {
            $incomplete = $meta.Clone()
            if ($value -eq 'missing') { $incomplete.Remove('AppSHA256') }
            else { $incomplete.AppSHA256 = $value }
            $incomplete | ConvertTo-Json | Set-Content -LiteralPath $file
            try { & $measure -Root $tmp | Out-Null }
            catch {
                if ($_.Exception.Message.StartsWith('Cannot compare different')) { continue }
                throw
            }
            finally { $meta | ConvertTo-Json | Set-Content -LiteralPath $file }
            throw 'Comparison accepted missing or invalid Setup application identity'
        }
    }
    & $measure -Root $tmp | Out-Null
    if(Test-Path -LiteralPath $report){throw 'Partial comparison published a summary'}
    $before = (Get-Item $installer).Length
    $new = $meta.Clone()
    $new.PayloadBytes = 0
    $new | ConvertTo-Json | Set-Content "$installer.json"
    try { & $measure -Root $tmp -SummaryPath $report | Out-Null }
    catch { if(!$_.Exception.Message.StartsWith('Expected a positive Setup')){throw} }
    if(Test-Path -LiteralPath $report){throw 'Missing payload was reported as zero'}
    Add-Content -LiteralPath $installer -Value 'larger'
    $after = (Get-Item $installer).Length
    $new.PayloadBytes = 789
    $new.SHA256 = (Get-FileHash $installer).Hash
    $new | ConvertTo-Json | Set-Content "$installer.json"
    'Prior checks' | Set-Content $report
    & $measure -Root $tmp -SummaryPath $report | Out-Null
    $lines = Get-Content $report
    if($lines[0] -ne 'Prior checks' -or $lines -notcontains "| Setup | $before | $after | $($before-$after) | 456 | 789 |" -or
        ($lines -match '^\| (ZIP|MSIX) \| [0-9]+ \| [0-9]+ \| 0 \|').Count -ne 2){
        throw 'Expected append-only size summary, signed Setup delta and unchanged ZIP/MSIX'
    }
    'PASS #34 complete release size summary with signed download changes and separate payloads'
    'PASS both Setup variants require an application hash and recover with complete metadata'
} finally { Remove-Item -LiteralPath $tmp -Recurse -Force }
