# Creates the Android release signing key (one time only).
# The key is stored OUTSIDE the repository. Back it up together with its password:
# every future Android update must be signed with this same key, or users will have to uninstall first.
param(
    [string]$KeyStore = (Join-Path $env:USERPROFILE '.passwordvault-signing\passwordvault-release.p12'),
    [string]$Alias = 'passwordvault'
)
$ErrorActionPreference = 'Stop'

if (Test-Path $KeyStore) {
    Write-Host "A release key already exists at $KeyStore - not overwriting it." -ForegroundColor Yellow
    exit 1
}

$keytool = Join-Path $env:JAVA_HOME 'bin\keytool.exe'
if (-not (Test-Path $keytool)) { $keytool = 'keytool' }

New-Item -ItemType Directory -Force (Split-Path $KeyStore) | Out-Null

Write-Host ''
Write-Host 'Creating the Password Vault release signing key.' -ForegroundColor Cyan
Write-Host 'keytool will ask you to choose a password (at least 6 characters) and to type it again.'
Write-Host 'Store the password in a safe place - it cannot be recovered.'
Write-Host ''

# The certificate name is public: it is embedded in every APK signed with this key.
& $keytool -genkeypair -v -storetype PKCS12 -keystore $KeyStore -alias $Alias `
    -keyalg RSA -keysize 4096 -validity 10000 `
    -dname 'CN=Password Vault, O=Smircher'
if ($LASTEXITCODE -ne 0) { throw 'keytool failed - no key was created.' }

Write-Host ''
Write-Host "Done. Key saved to: $KeyStore" -ForegroundColor Green
Write-Host 'Back up this file and its password (for example in your password manager).' -ForegroundColor Green
