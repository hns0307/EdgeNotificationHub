# Run after WindowsSetupChecks.ps1 and the same-commit ZIP comparison.
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or !$env:RUNNER_TEMP) {
    throw 'Requires a disposable GitHub-hosted Windows runner'
}
$layout = Join-Path $env:LOCALAPPDATA 'EdgeNotificationHub/layout.db'
$installed = Join-Path $env:LOCALAPPDATA 'Programs/EdgeNotificationHub'
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
function Assert-PortableIsolation {
    if ((Test-Path $installed) -or (Get-Process EdgeNotificationHub -ErrorAction SilentlyContinue) -or
        ((Test-Path $run) -and $null -ne (Get-Item $run).GetValue('EdgeNotificationHub.Desktop.A46C101B'))) {
        throw 'Unexpected installed Hub, running instance or login entry'
    }
}
function Test-Fixture([string]$phase) {
    @'
import json, pathlib, sqlite3, sys
db = pathlib.Path(sys.argv[1]).resolve(strict=True)
with sqlite3.connect(db.as_uri() + "?mode=ro", uri=True) as conn:
    doc = json.loads(conn.execute("SELECT json FROM layout WHERE id=1").fetchone()[0])
    if (doc["Sections"][0]["Name"] != "Upgrade fixture" or doc["Updates"]["Automatic"]
            or doc["Theme"] != {"Mode":2, "Accent":"#128F53"}
            or doc["Hotkey"] != {"Modifiers":0, "Key":125}):
        raise SystemExit("Expected the isolated upgrade profile")
    if sys.argv[2] != "before":
        if doc.get("HideToastPreviews") is not True or doc.get("RemoveOnRead") is not False:
            raise SystemExit("Pending privacy preferences were not preserved")
'@ | python - $layout $phase
    if ($LASTEXITCODE) { throw "Portable profile check failed: $phase" }
}

Assert-PortableIsolation
Test-Fixture 'before'
$zip = @(Get-ChildItem './artifacts/release/*-win-x64-simple.zip' -File)
if ($zip.Count -ne 1) { throw 'Expected one current portable archive' }
$root = Join-Path $env:RUNNER_TEMP ("portable-" + [guid]::NewGuid().ToString('N'))
$directory = Join-Path $root '解压 Hub'
[IO.Compression.ZipFile]::ExtractToDirectory($zip[0].FullName, $directory)
$markers = @("$layout.edgehub-hide-previews.pending", "$layout.edgehub-no-read-removal.pending")
foreach ($marker in $markers) { [IO.File]::Open($marker, 'CreateNew', 'Write').Dispose() }

foreach ($phase in 'extracted','relocated') {
    if ($phase -eq 'relocated') {
        $destination = Join-Path $root 'Moved Hub'
        Move-Item -LiteralPath $directory -Destination $destination
        $directory = $destination
    }
    $app = Join-Path $directory 'App'
    $exe = Join-Path $app 'EdgeNotificationHub.exe'
    $hub = Start-Process -FilePath $exe -WorkingDirectory $app -PassThru
    try {
        if (!$hub.WaitForInputIdle(15000)) { throw 'Portable UI did not initialize' }
        for ($i = 0; $i -lt 80; $i++) {
            $hub.Refresh()
            if ($hub.HasExited) { throw 'Portable EXE exited early' }
            if ($hub.MainWindowTitle -eq 'Edge Notification Hub' -and !(Test-Path -LiteralPath $markers | Where-Object { $_ })) { break }
            Start-Sleep -Milliseconds 250
        }
        if ($hub.MainWindowTitle -ne 'Edge Notification Hub' -or $hub.Path -ne $exe -or
            (Test-Path -LiteralPath $markers | Where-Object { $_ })) { throw 'Missing portable window or pending preference' }
        $modules = $hub.Modules.FileName
        foreach ($dll in 'coreclr.dll','e_sqlite3.dll') {
            if ($modules -notcontains (Join-Path $app $dll)) { throw "Missing private $dll" }
        }
        if (!$hub.CloseMainWindow() -or !$hub.WaitForExit(15000) -or $hub.ExitCode -ne 0) {
            throw 'Portable window did not close normally'
        }
    }
    finally {
        if (!$hub.HasExited) { $hub.Kill(); $hub.WaitForExit(5000) | Out-Null }
        $hub.Dispose()
    }
    Assert-PortableIsolation
    Test-Fixture $phase
    "PASS #34 portable $phase EXE, private CoreCLR and SQLite, upgrade profile and privacy choices"
}
