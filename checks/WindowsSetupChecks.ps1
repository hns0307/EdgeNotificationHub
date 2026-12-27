# Exercise only the ephemeral current user on GitHub's clean Windows runner.
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Requires a disposable GitHub-hosted Windows runner' }
$app = Join-Path $env:LOCALAPPDATA 'Programs/EdgeNotificationHub'
$exe = Join-Path $app 'EdgeNotificationHub.exe'
$link = Join-Path ([Environment]::GetFolderPath('Programs')) 'Edge Notification Hub (Desktop).lnk'
$layout = Join-Path $env:LOCALAPPDATA 'EdgeNotificationHub/layout.db'
$uninstall = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{A46C101B-DDF8-4F1C-B7BA-182B7E2B6476}_is1'
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$startupName = 'EdgeNotificationHub.Desktop.A46C101B'
$startupCommand = '"' + $exe + '" --startup'
function Get-HubLoginEntry {
    if (Test-Path $run) {
        (Get-Item $run).GetValue($startupName, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
    }
}
if ((Test-Path $app) -or (Test-Path $layout) -or (Test-Path $link) -or (Test-Path $uninstall) -or $null -ne (Get-HubLoginEntry)) {
    throw 'Existing installation or user data'
}
function Measure-HubInventory([string]$phase) {
    # Measure installed file lengths, not filesystem allocation or working set.
    $installedFiles = @(Get-ChildItem -LiteralPath $app -File -Force -Recurse)
    $bytes = ($installedFiles | Measure-Object Length -Sum).Sum
    if ($phase -eq 'upgrade') { "Installed bytes=$bytes" }
    "MEASURE Inventory phase=$phase bytes=$bytes count=$($installedFiles.Count)"
    $extraCopies = 0
    [long]$repeatedBytes = 0
    foreach ($sizeGroup in ($installedFiles | Group-Object Length)) {
        if ($sizeGroup.Count -lt 2) { continue }
        $hashGroups = $sizeGroup.Group | Group-Object -Property { (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
        foreach ($copies in $hashGroups) {
            if ($copies.Count -lt 2) { continue }
            $names = ($copies.Group | ForEach-Object { [IO.Path]::GetRelativePath($app, $_.FullName) }) -join ','
            "MEASURE Duplicate phase=$phase bytes=$($copies.Group[0].Length) files=$names"
            $extraCopies += $copies.Count - 1
            $repeatedBytes += ($copies.Count - 1) * $copies.Group[0].Length
        }
    }
    if ($phase -ne 'upgrade') { return }
    $symbols = @($installedFiles | Where-Object Extension -eq '.pdb')
    $largest = ($installedFiles | Sort-Object Length -Descending | Select-Object -First 5 |
        ForEach-Object { "$($_.Name)=$($_.Length)" }) -join ','
    "MEASURE Installed files=$($installedFiles.Count) duplicate_copies=$extraCopies duplicate_bytes=$repeatedBytes pdb_files=$($symbols.Count)"
    "MEASURE Largest $largest"
}
function Invoke-Setup([string]$file) {
    $process = Start-Process -FilePath $file -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -PassThru -Wait
    if ($process.ExitCode -ne 0) { throw "Setup failed with exit code $($process.ExitCode)" }
}
function Test-StartMenu([string]$version, [switch]$StartupEnabled) {
    $expected = if ($StartupEnabled) { $startupCommand }
    if ((Get-ItemProperty $uninstall).DisplayVersion -ne $version -or $expected -cne (Get-HubLoginEntry)) {
        throw 'Unexpected installer or login registration'
    }
    $shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut($link)
    if ($shortcut.TargetPath -ne $exe -or $shortcut.Arguments -or $shortcut.WorkingDirectory -ne $app) {
        throw 'Start menu shortcut must launch the installed EXE directly'
    }
    if ([Reflection.AssemblyName]::GetAssemblyName("$app/EdgeNotificationHub.dll").Version.ToString(3) -ne $version) {
        throw 'Installed application version mismatch'
    }
    # One observation per actual shortcut launch. The installer and version
    # check can warm the OS cache. Never treat this as a cold-start threshold.
    $launchWatch = [Diagnostics.Stopwatch]::StartNew()
    Start-Process -FilePath $link
    for ($i = 0; $i -lt 80; $i++) {
        Start-Sleep -Milliseconds 250
        $hub = Get-Process -Name EdgeNotificationHub -ErrorAction SilentlyContinue |
            Where-Object { $_.Path -eq $exe -and $_.MainWindowTitle -eq 'Edge Notification Hub' }
        if ($hub -and (Test-Path $layout)) { break }
    }
    if (!$hub -or !$hub.WaitForInputIdle(15000) -or !(Test-Path $layout)) { throw "Start menu launch failed for $version" }
    $launchWatch.Stop()
    "MEASURE StartMenu version=$version idle_ms=$($launchWatch.ElapsedMilliseconds) poll_ms=250"
    if ($hub.Modules.FileName -notcontains (Join-Path $app 'coreclr.dll')) { throw 'The bundled runtime was not loaded' }
    if ($StartupEnabled) {
        & powershell.exe -NoProfile -NonInteractive -File "$PSScriptRoot/WindowsLoginToggle.ps1" -HubProcessId $hub.Id
        if ($LASTEXITCODE -ne 0 -or (Get-HubLoginEntry) -cne $startupCommand) {
            throw 'Installed login preference round trip failed'
        }
    }
    # Get-Process attaches by PID. Hold a process handle before closing, so the exit
    # status is still queryable after the last window and the process disappear.
    $null = $hub.Handle
    if (!$hub.CloseMainWindow()) { throw "Could not request close for $version" }
    if (!$hub.WaitForExit(15000)) { throw "Timeout closing $version" }
    if ($hub.ExitCode -ne 0) { throw "Hub $version exited with code [$($hub.ExitCode)]" }
    "PASS Start menu launch $version with private runtime"
}
$old = Get-Item './artifacts/previous/artifacts/release/EdgeNotificationHub-0.5.4-Setup-x64.exe'
$new = Get-Item './artifacts/release/EdgeNotificationHub-*-Setup-x64.exe'
if ($new.Count -ne 1) { throw 'Expected one candidate installer' }
$metadata = Get-Content -LiteralPath "$($new.FullName).json" -Raw | ConvertFrom-Json
$commit = git rev-parse HEAD
if ($LASTEXITCODE -or $metadata.Commit -cne $commit -or $metadata.Dirty -isnot [bool] -or $metadata.Dirty) {
    throw 'Installer must identify this clean checkout'
}
$info = $new.VersionInfo
$version = "$($info.FileMajorPart).$($info.FileMinorPart).$($info.FileBuildPart)"
if ($metadata.Version -ne $version -or $new.Name -cne "EdgeNotificationHub-$version-Setup-x64.exe" -or
    $metadata.File -cne $new.Name -or $metadata.DownloadBytes -ne $new.Length -or
    $metadata.SHA256 -ne (Get-FileHash -Algorithm SHA256 -LiteralPath $new.FullName).Hash) {
    throw 'Installer version, filename, size or SHA-256 mismatch'
}
"PASS #32 $($new.Name) commit=$commit SHA256=$($metadata.SHA256)"
Invoke-Setup $old.FullName
Measure-HubInventory 'previous'
Test-StartMenu '0.5.4'
# Use a synthetic layout to exercise upgrade preservation without a desktop session or credentials.
@'
import json, sqlite3, sys
with sqlite3.connect(sys.argv[1]) as db:
    row = db.execute("SELECT json FROM layout WHERE id=1").fetchone()
    doc = json.loads(row[0])
    doc["Sections"][0]["Name"] = "Upgrade fixture"
    doc["Theme"] = {"Mode": 2, "Accent": "#128F53"}
    doc["Hotkey"] = {"Modifiers": 0, "Key": 125}
    doc["Updates"] = {"Automatic": False}
    db.execute("UPDATE layout SET json=? WHERE id=1", (json.dumps(doc),))
'@ | python - $layout
if ($LASTEXITCODE) { throw 'Could not prepare isolated layout' }
$before = (Get-FileHash $layout).Hash
# Seed only the installer's own opt-in command in the disposable runner. The
# normal WPF switch is tested separately without changing a desktop profile.
if (!(Test-Path $run)) { New-Item -Path $run | Out-Null }
New-ItemProperty -LiteralPath $run -Name $startupName -Value $startupCommand -PropertyType String | Out-Null
Invoke-Setup $new.FullName
if ((Get-HubLoginEntry) -cne $startupCommand) { throw 'Upgrade lost or changed the selected login command' }
if ((Get-FileHash $layout).Hash -ne $before) { throw 'Upgrade changed user data' }
if ((Get-FileHash "$app/EdgeNotificationHub.dll").Hash -ne $metadata.AppSHA256) { throw 'Upgrade did not replace the binary' }
# Simulate invoking that verified command. This does not exercise a real sign-in.
$login = Start-Process $exe -ArgumentList '--startup' -PassThru
if (!$login.WaitForInputIdle(15000)) { throw 'Login launch did not initialize' }
$second = Start-Process $exe -ArgumentList '--startup' -PassThru
if (!$second.WaitForExit(10000) -or $second.ExitCode -ne 0) { throw 'Duplicate startup did not exit' }
$login.Refresh()
if ($login.HasExited -or $login.MainWindowHandle -ne [IntPtr]::Zero) { throw 'Login launch did not stay hidden' }
Test-StartMenu $metadata.Version -StartupEnabled
if (!$login.WaitForExit(5000)) { throw 'Manual activation did not reuse the login process' }
'PASS simulated login launch, duplicate suppression and manual activation'
@'
import json, sqlite3, sys
with sqlite3.connect(sys.argv[1]) as db:
    doc = json.loads(db.execute("SELECT json FROM layout WHERE id=1").fetchone()[0])
    assert doc["Sections"][0]["Name"] == "Upgrade fixture"
    assert doc["Theme"] == {"Mode": 2, "Accent": "#128F53"}
    assert doc["Hotkey"] == {"Modifiers": 0, "Key": 125}
'@ | python - $layout
if ($LASTEXITCODE) { throw 'Profile lost settings after relaunch' }
Measure-HubInventory 'upgrade'
$before = (Get-FileHash $layout).Hash
Invoke-Setup (Get-Item "$app/unins*.exe").FullName
if ((Test-Path $app) -or (Test-Path $link) -or (Test-Path $uninstall) -or $null -ne (Get-HubLoginEntry) -or
    (Get-FileHash $layout).Hash -ne $before) { throw 'Unexpected state after uninstall' }
'PASS current-user upgrade, default startup off, unchanged profile and uninstall cleanup'
'PASS #40 opted-in login command survived upgrade and was removed by uninstall'

# The same registry name is not proof of ownership. Never execute the sentinel.
if ($null -ne (Get-HubLoginEntry)) { throw 'Expected a clean startup slot' }
$foreign = '"'+ $exe + '" --startup --foreign-fixture'
New-ItemProperty -LiteralPath $run -Name $startupName -Value $foreign -PropertyType String | Out-Null
try {
    Invoke-Setup $new.FullName
    Measure-HubInventory 'clean'
    if ((Get-HubLoginEntry) -cne $foreign) { throw 'Reinstall changed the foreign startup command' }
    Invoke-Setup (Get-Item "$app/unins*.exe").FullName
    if ((Get-HubLoginEntry) -cne $foreign -or (Test-Path $app) -or (Test-Path $link) -or
        (Test-Path $uninstall) -or (Get-FileHash $layout).Hash -ne $before) {
        throw 'Uninstall should preserve the foreign startup command and synthetic profile'
    }
    'PASS #40 reinstall and uninstall preserve same-name foreign command and profile'
}
finally {
    if ((Get-HubLoginEntry) -ceq $foreign) { Remove-ItemProperty -LiteralPath $run -Name $startupName }
}
