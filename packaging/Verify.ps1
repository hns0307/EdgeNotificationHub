param([string]$OutputRoot, [switch]$PassThru)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (!$OutputRoot) { $OutputRoot = Join-Path $root 'artifacts' }
$portable = Join-Path $OutputRoot 'win-x64'
$file = Join-Path $OutputRoot 'EdgeNotificationHub-0.5.5-x64-unsigned.msix'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($file)
try {
    $reader = [IO.StreamReader]::new($zip.GetEntry('AppxManifest.xml').Open())
    try { [xml]$manifest = $reader.ReadToEnd() } finally { $reader.Dispose() }
    $app = $manifest.Package.Applications.Application
    $identity = $manifest.Package.Identity
    if ($identity.Name -cne 'EdgeNotificationHub.Desktop' -or $identity.ProcessorArchitecture -ne 'x64' -or
        $app.Executable -ne 'EdgeNotificationHub.exe' -or $app.EntryPoint -ne 'Windows.FullTrustApplication') {
        throw 'Unexpected application identity or entry point'
    }
    $login = $app.Extensions.Extension
    if ($login.Category -ne 'windows.startupTask' -or $login.Executable -ne $app.Executable -or
        $login.StartupTask.TaskId -ne 'EdgeHubLogin' -or $login.StartupTask.Enabled -cne 'false' -or
        $login.GetAttribute('Parameters','http://schemas.microsoft.com/appx/manifest/uap/windows10/10') -ne '--startup') {
        throw 'Unexpected startup registration'
    }
    $caps = @($manifest.Package.Capabilities.ChildNodes | ForEach-Object { $_.GetAttribute('Name') } | Sort-Object)
    if (($caps -join ',') -cne 'runFullTrust,userNotificationListener') { throw 'Unexpected capabilities' }
    if ($zip.GetEntry('AppxSignature.p7x')) { throw 'Expected unsigned build' }
    if ($zip.GetEntry('tools/gh.exe')) { throw 'Unexpected bundled CLI' }
    foreach ($name in @('licenses/GitHub-CLI-LICENSE.txt','EdgeNotificationHub.exe','EdgeNotificationHub.dll','WinRT.Runtime.dll','Microsoft.Windows.SDK.NET.dll',
                         'THIRD-PARTY-NOTICES.md','Assets/Icon.png','Assets/Tile.png','Assets/Store.png','AppxBlockMap.xml')) {
        if (!$zip.GetEntry($name)) { throw "Missing $name" }
    }
    # Match both directions. Only files verified against the fresh MSIX can enter the portable ZIP.
    $remaining = [Collections.Generic.Dictionary[string,IO.FileInfo]]::new([StringComparer]::OrdinalIgnoreCase)
    $portable = (Get-Item -LiteralPath $portable).FullName
    foreach ($item in Get-ChildItem -LiteralPath $portable -Force -Recurse) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected link $item" }
        if (!$item.PSIsContainer) {
            $relative = [IO.Path]::GetRelativePath($portable, $item.FullName).Replace('\','/')
            $remaining.Add($relative, $item)
        }
    }
    $verified = [Collections.Generic.List[IO.FileInfo]]::new()
    foreach ($entry in $zip.Entries) {
        $name = [Uri]::UnescapeDataString($entry.FullName)
        if ($name -match '(^/|\\|\.\.|:|todoist\.project\.json$|\.db($|-)|\.pfx$|\.p12$|\.key$)') { throw "Unexpected entry $name" }
        if ($name -in @('AppxManifest.xml','AppxBlockMap.xml','[Content_Types].xml','Assets/Icon.png','Assets/Tile.png','Assets/Store.png')) { continue }
        if (!$remaining.ContainsKey($name)) { throw "Missing or duplicate portable file $name" }
        $stream = $entry.Open()
        try { $hash = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash } finally { $stream.Dispose() }
        if ($hash -ne (Get-FileHash -LiteralPath $remaining[$name].FullName -Algorithm SHA256).Hash) {
            throw "Mismatched file $name"
        }
        $verified.Add($remaining[$name])
        [void]$remaining.Remove($name)
    }
    if ($remaining.Count) { throw "Unexpected portable files: $($remaining.Keys -join ', '). Choose a fresh -OutputRoot." }
    & (Join-Path $PSScriptRoot 'Assert-PublishPayload.ps1') -Directory $portable
    if ($PassThru) { return $verified }
    $count = $verified.Count
    Write-Output "PASS unsigned MSIX manifest, capabilities, entry point, $count identical portable payload files"
} finally { $zip.Dispose() }
Get-FileHash -LiteralPath $file -Algorithm SHA256 | Format-List Hash,Path
