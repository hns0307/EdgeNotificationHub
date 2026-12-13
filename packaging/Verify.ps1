param([string]$OutputRoot)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (!$OutputRoot) { $OutputRoot = Join-Path $root 'artifacts' }
$portable = Join-Path $OutputRoot 'win-x64'
$file = Join-Path $OutputRoot 'EdgeNotificationHub-0.5.3-x64-unsigned.msix'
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
    $caps = @($manifest.Package.Capabilities.ChildNodes | ForEach-Object { $_.GetAttribute('Name') } | Sort-Object)
    if (($caps -join ',') -cne 'runFullTrust,userNotificationListener') { throw 'Unexpected capabilities' }
    if ($zip.GetEntry('AppxSignature.p7x')) { throw 'Expected unsigned build' }
    if ($zip.GetEntry('tools/gh.exe')) { throw 'Unexpected bundled CLI' }
    foreach ($name in @('licenses/GitHub-CLI-LICENSE.txt','EdgeNotificationHub.exe','EdgeNotificationHub.dll','WinRT.Runtime.dll','Microsoft.Windows.SDK.NET.dll',
                         'THIRD-PARTY-NOTICES.md','Assets/Icon.png','Assets/Tile.png','Assets/Store.png','AppxBlockMap.xml')) {
        if (!$zip.GetEntry($name)) { throw "Missing $name" }
    }
    $count = 0
    foreach ($entry in $zip.Entries) {
        $name = [Uri]::UnescapeDataString($entry.FullName)
        if ($name -match '(^/|\\|\.\.|:|todoist\.project\.json$|\.db($|-)|\.pfx$|\.p12$|\.key$)') { throw "Unexpected entry $name" }
        if ($name -in @('AppxManifest.xml','AppxBlockMap.xml','[Content_Types].xml','Assets/Icon.png','Assets/Tile.png','Assets/Store.png')) { continue }
        $stream = $entry.Open()
        try { $hash = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash } finally { $stream.Dispose() }
        if ($hash -ne (Get-FileHash -LiteralPath (Join-Path $portable $name) -Algorithm SHA256).Hash) {
            throw "Mismatched file $name"
        }
        $count++
    }
    Write-Output "PASS unsigned MSIX manifest, capabilities, entry point, $count identical portable payload files"
} finally { $zip.Dispose() }
Get-FileHash -LiteralPath $file -Algorithm SHA256 | Format-List Hash,Path
