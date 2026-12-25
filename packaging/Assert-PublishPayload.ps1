# Shared by Setup, MSIX and ZIP. A fresh publish can still contain unintended
# files (for example untracked files matched by licenses\* in the project).
param([Parameter(Mandatory)][string]$Directory)
$ErrorActionPreference = 'Stop'
$root = (Get-Item -LiteralPath $Directory).FullName
$items = Get-ChildItem -LiteralPath $root -Recurse -Force
if ($items | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }) {
    throw 'Unexpected link in published payload'
}
$required = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($name in 'EdgeNotificationHub.exe','EdgeNotificationHub.dll','EdgeNotificationHub.deps.json',
          'EdgeNotificationHub.runtimeconfig.json','coreclr.dll','PresentationFramework.dll','e_sqlite3.dll',
          'WinRT.Runtime.dll','Microsoft.Windows.SDK.NET.dll','THIRD-PARTY-NOTICES.md','todoist.project.example.json') {
    [void]$required.Add($name)
}
$notices = Get-Content -LiteralPath "$PSScriptRoot/../THIRD-PARTY-NOTICES.md" -Raw
foreach ($link in [regex]::Matches($notices, '\((licenses/[^)]+)\)')) {
    [void]$required.Add($link.Groups[1].Value)
}
$deps = Get-Content -LiteralPath "$root/EdgeNotificationHub.deps.json" -Raw | ConvertFrom-Json -AsHashtable
$target = $deps.runtimeTarget.name
if ($target -notlike '*/win-x64' -or !$deps.targets[$target]) { throw 'Missing win-x64 dependency manifest' }
foreach ($library in $deps.targets[$target].Values) {
    foreach ($kind in 'runtime','native') {
        foreach ($path in $library[$kind].Keys) {
            $leaf = [IO.Path]::GetFileName($path)
            if ($leaf -notlike '*.dll' -and $leaf -ne 'createdump.exe') { throw "Unexpected binary: $leaf" }
            [void]$required.Add($leaf)
        }
    }
}
foreach ($item in $items) {
    if ($item.PSIsContainer) { continue }
    $relative = [IO.Path]::GetRelativePath($root, $item.FullName).Replace('\','/')
    if ($relative -eq 'EdgeNotificationHub.pdb' -or $relative -match '^[a-z]{2,3}(-[a-z]+)?/[^/]+\.resources\.dll$') { continue }
    if (!$required.Remove($relative)) { throw "Unexpected publish file: $relative" }
}
if ($required.Count) { throw "Missing publish files: $($required -join ', ')" }

# The example is a permitted filename, but a configured copy must never ship.
# Count JSON properties before lookup so duplicate keys cannot hide private values.
$example = $null
try {
    $example = [Text.Json.JsonDocument]::Parse([IO.File]::ReadAllText("$root/todoist.project.example.json"))
    $obj = $example.RootElement
    $valid = @($obj.EnumerateObject()).Count -eq 2 -and
        $obj.GetProperty('projectId').ValueEquals('') -and
        $obj.GetProperty('repository').ValueEquals('OWNER/REPO')
} catch {
    $valid = $false
} finally {
    if ($null -ne $example) { $example.Dispose() }
}
if (!$valid) { throw 'Invalid Todoist example. Keep only the empty projectId and OWNER/REPO placeholders.' }
