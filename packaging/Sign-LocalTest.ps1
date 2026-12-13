using namespace System.Security.Cryptography
using namespace System.Security.Cryptography.X509Certificates

# PowerShell 7 on Windows. Creates only a signed test copy and the public certificate.
# Does not change Windows trust, install packages or retain a signing key.
param([string]$OutputRoot)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (!$OutputRoot) { $OutputRoot = Join-Path $root 'artifacts' }
$unsigned = Join-Path $OutputRoot 'EdgeNotificationHub-0.5.3-x64-unsigned.msix'
& (Join-Path $PSScriptRoot 'Verify.ps1') -OutputRoot $OutputRoot
$sdk = dotnet msbuild (Join-Path $PSScriptRoot 'Tools.proj') -getProperty:PkgMicrosoft_Windows_SDK_BuildTools
$tool = Join-Path $sdk 'bin/10.0.26100.0/x64/signtool.exe'
if (!(Test-Path -LiteralPath $tool)) { throw 'SignTool missing' }
$output = New-Item -ItemType Directory -Path (Join-Path $root ('artifacts/test-' + (Get-Date -Format 'yyyyMMdd-HHmmss')))
$target = Join-Path $output.FullName 'EdgeNotificationHub-test-x64.msix'
$public = Join-Path $output.FullName 'EdgeNotificationHub-test.cer'
$temp = Join-Path $output.FullName ([Guid]::NewGuid().ToString('N') + '.pfx')
$key = [RSA]::Create(3072)
try {
    $request = [CertificateRequest]::new('CN=EdgeNotificationHub', $key, [HashAlgorithmName]::SHA256, [RSASignaturePadding]::Pkcs1)
    $oids = [OidCollection]::new()
    [void]$oids.Add([Oid]::new('1.3.6.1.5.5.7.3.3'))
    $request.CertificateExtensions.Add([X509EnhancedKeyUsageExtension]::new($oids, $true))
    $request.CertificateExtensions.Add([X509BasicConstraintsExtension]::new($false,$false,0,$true))
    $request.CertificateExtensions.Add([X509KeyUsageExtension]::new([X509KeyUsageFlags]::DigitalSignature,$true))
    $now = [DateTimeOffset]::UtcNow
    $cert = $request.CreateSelfSigned($now.AddMinutes(-10), $now.AddDays(90))
    $password = [Convert]::ToHexString([RandomNumberGenerator]::GetBytes(32))
    [IO.File]::WriteAllBytes($temp, $cert.Export([X509ContentType]::Pfx, $password))
    Copy-Item -LiteralPath $unsigned -Destination $target
    & $tool sign /fd SHA256 /f $temp /p $password $target
    if ($LASTEXITCODE) { throw 'SignTool signing failed' }
    [IO.File]::WriteAllBytes($public, $cert.Export([X509ContentType]::Cert))
    "Test certificate: $($cert.Thumbprint) expires $($cert.NotAfter.ToString('u'))"
    "Directory: $output"
    (Get-FileHash -LiteralPath $target).Hash
}
finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force }
    if ($cert) { $cert.Dispose() }
    $key.Dispose()
    $password = $null
}
