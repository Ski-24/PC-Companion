# Run after publishing PCCompanion.exe and building the Stream Deck plugin.
# A provider-backed code signing key in CurrentUser\My may require its own approval.
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^[a-fA-F0-9]{40}$')]
    [string]$Thumbprint,
    [Parameter(Mandatory)]
    [ValidatePattern('^https?://[a-zA-Z0-9.-]+(:[0-9]+)?(/[a-zA-Z0-9._/-]*)?$')]
    [string]$TimestampUrl,
    [string]$SignTool = 'signtool.exe',
    [string]$Compiler = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$cert = Get-ChildItem -Path Cert:\CurrentUser\My -CodeSigningCert |
    Where-Object { $_.Thumbprint -eq $Thumbprint -and $_.HasPrivateKey }
if (-not $cert -or $cert.NotAfter -le (Get-Date) -or $cert.NotBefore -gt (Get-Date) -or -not $cert.Verify()) {
    throw 'A valid, trusted code signing certificate with a private key is required in CurrentUser\My.'
}
$signPath = (Get-Command $SignTool -CommandType Application).Source
$compilerPath = (Get-Command $Compiler -CommandType Application).Source
$root = Split-Path -Parent $PSScriptRoot
$app = Join-Path $root 'publish\PCCompanion.exe'
$plugin = Join-Path $root 'StreamDeckPlugin\com.abdulla.pccompanion.sdPlugin\bin\plugin.js'
$project = [xml](Get-Content -LiteralPath (Join-Path $root 'App\PCCompanion\PCCompanion.csproj') -Raw)
$version = $project.Project.PropertyGroup.Version
$script = Join-Path $PSScriptRoot 'PCCompanion.iss'
$installer = Join-Path $PSScriptRoot "Output\PCCompanion-Setup-$version.exe"
if (-not (Test-Path -LiteralPath $plugin -PathType Leaf)) { throw 'Build the Stream Deck plugin before signing.' }
if ((Get-Item -LiteralPath $app).VersionInfo.FileVersion -ne "$version.0" -or
    -not (Select-String -LiteralPath $script -Pattern ('^#define\s+MyAppVersion\s+"' + [regex]::Escape($version) + '"') -Quiet)) {
    throw 'App, project and installer versions must match.'
}

function Assert-ReleaseSignature([string]$FilePath) {
    & $signPath verify /pa /tw $FilePath
    if ($LASTEXITCODE -ne 0) { throw "Signature verification failed for $FilePath" }
    $signature = Get-AuthenticodeSignature -LiteralPath $FilePath
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Thumbprint -ne $Thumbprint -or
        -not $signature.TimeStamperCertificate) {
        throw "Expected a trusted, timestamped signature from the selected publisher on $FilePath"
    }
}

# /sha1 selects the certificate by thumbprint. Both signature and timestamp use SHA-256.
& $signPath sign /sha1 $Thumbprint /fd SHA256 /tr $TimestampUrl /td SHA256 $app
if ($LASTEXITCODE -ne 0) { throw 'App signing failed.' }
Assert-ReleaseSignature $app

# Inno signs the uninstaller and temporary setup copies during compilation.
$definition = '/SPCCompanionSign=$q' + $signPath.Replace('$','$$') + '$q sign /sha1 ' +
    $Thumbprint + ' /fd SHA256 /tr ' + $TimestampUrl + ' /td SHA256 $f'
& $compilerPath /DSignRelease $definition $script
if ($LASTEXITCODE -ne 0) { throw 'Signed installer compilation failed.' }
Assert-ReleaseSignature $installer
Get-FileHash -LiteralPath $installer -Algorithm SHA256
