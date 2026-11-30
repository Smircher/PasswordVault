# Builds the release files from the current checkout:
#   artifacts/release/PasswordVault-<version>-android-arm64.apk   (signed with the release key)
#   artifacts/release/PasswordVault-<version>-win-x64.exe         (self-contained, single file)
#   artifacts/release/SHA256SUMS.txt
# Asks for the signing key password; it is only passed to the build through an environment variable of this process.
param(
    [Parameter(Mandatory)][string]$Version,
    [string]$KeyStore = (Join-Path $env:USERPROFILE '.passwordvault-signing\passwordvault-release.p12'),
    [string]$Alias = 'passwordvault',
    [string]$AndroidSdk = (Join-Path $env:LOCALAPPDATA 'Android\Sdk')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

if (-not (Test-Path $KeyStore)) { throw "Release key not found at $KeyStore. Run tools\create-release-key.ps1 first." }
if (git status --porcelain) { throw 'The working tree has uncommitted changes. Commit them first so the release matches the source.' }

$out = Join-Path $root 'artifacts\release'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Force $out | Out-Null

$secure = Read-Host -AsSecureString 'Release key password'
$bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
try {
    $env:PV_SIGNING_PASS = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)

    Write-Host "`nBuilding signed Android APK $Version ..." -ForegroundColor Cyan
    dotnet publish src/PasswordVault.Mobile -f net10.0-android -c Release `
        -p:AndroidPackageFormat=apk -p:RuntimeIdentifier=android-arm64 `
        "-p:AndroidSdkDirectory=$AndroidSdk" `
        -p:AndroidKeyStore=true "-p:AndroidSigningKeyStore=$KeyStore" "-p:AndroidSigningKeyAlias=$Alias" `
        -p:AndroidSigningStorePass=env:PV_SIGNING_PASS -p:AndroidSigningKeyPass=env:PV_SIGNING_PASS
    if ($LASTEXITCODE -ne 0) { throw 'Android build failed (wrong key password?).' }
}
finally {
    Remove-Item Env:PV_SIGNING_PASS -ErrorAction SilentlyContinue
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
}

$apk = Get-ChildItem 'src\PasswordVault.Mobile\bin\Release\net10.0-android\android-arm64\publish' -Filter '*-Signed.apk' | Select-Object -First 1
Copy-Item $apk.FullName (Join-Path $out "PasswordVault-$Version-android-arm64.apk")

Write-Host "`nBuilding Windows exe $Version ..." -ForegroundColor Cyan
$winOut = Join-Path $root 'artifacts\win-publish'
if (Test-Path $winOut) { Remove-Item $winOut -Recurse -Force }
dotnet publish src/PasswordVault.App -c Release -r win-x64 --self-contained `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o $winOut
if ($LASTEXITCODE -ne 0) { throw 'Windows build failed.' }
Copy-Item (Join-Path $winOut 'PasswordVault.App.exe') (Join-Path $out "PasswordVault-$Version-win-x64.exe")

Push-Location $out
Get-ChildItem -File | Where-Object Name -ne 'SHA256SUMS.txt' | ForEach-Object {
    '{0}  {1}' -f (Get-FileHash $_.Name -Algorithm SHA256).Hash.ToLower(), $_.Name
} | Set-Content 'SHA256SUMS.txt' -Encoding ascii
Pop-Location

Write-Host "`nRelease files:" -ForegroundColor Green
Get-ChildItem $out | ForEach-Object { '  {0,-45} {1,8:N1} MB' -f $_.Name, ($_.Length / 1MB) }
