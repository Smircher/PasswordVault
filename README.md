<img src="assets/icon-256.png" alt="Password Vault icon" width="96" align="right">

# Password Vault

A password and secret manager for **Windows and Android**. It stores your vault in **GitHub, Dropbox or Google Drive**, or in a local file. Everything is encrypted on your computer before upload, so the cloud provider only ever holds an encrypted blob (zero-knowledge).

## Features

- Entries with title, username, password, URL, category and notes, plus search
- Password generator (cryptographically random, configurable length/symbols) and a strength meter
- Sync with GitHub or Dropbox (Google Drive is hidden for now, see below). Edits made on two computers are **merged per entry** (newest edit wins, deletions sync too)
- **Multiple vaults** – as many as you like, on any mix of storage, including several on one account or in one repository. Each has its own master password.
- **Copy a vault** to another storage (e.g. GitHub → Dropbox): copied and verified, then either used from there from now on or kept as a backup. The original is never changed
- Works offline from an encrypted local copy, and uploads pending changes when you're back online
- Copied secrets are kept out of Windows clipboard history and cloud clipboard, and are cleared after 20 s
- Auto-lock after 5 minutes of inactivity and when Windows is locked
- **Quick unlock**: Windows Hello (face, fingerprint or PIN) on PC, fingerprint or face on Android. Optional; the master password is still asked for every 14 days.
- You can change the master password. Other devices are asked for the new one, and their unsynced edits are kept

## Quick unlock (Windows Hello / fingerprint / face)

After you unlock with your master password once, the app offers quick unlock. It never stores the master password. It stores the vault's *encryption key*, wrapped by a key that only the device's secure hardware can use after you verify:

- **Android:** an AES key in the Android Keystore (hardware-backed where available) that needs a strong biometric for every use. Adding or removing a fingerprint or face on the phone permanently invalidates it, so a newly added biometric can't open the vault.
- **Windows:** a Windows Hello key in the TPM signs a fixed challenge after Hello confirms it's you. The signature is turned (HKDF) into the key that unwraps the vault key, and the stored record is also DPAPI-protected.

Quick unlock turns itself off when the master password changes (on any device), and asks for the master password again every 14 days. You can switch it on or off from the vault menu.

## Security design

| Piece | Choice |
|---|---|
| Key derivation | **Argon2id**, 64 MiB memory, 3 passes, 4 lanes, 16-byte random salt |
| Encryption | **AES-256-GCM** with a fresh 96-bit nonce on every save |
| Integrity | The KDF parameters and format header are authenticated as GCM associated data, so tampering or a parameter downgrade fails to decrypt. Out-of-range parameters are refused before use. |
| Master password | Never stored or sent anywhere. Only the derived key is kept in memory, and it is wiped on lock. |
| Cloud credentials | Stored in `%APPDATA%\PasswordVault\settings.json`, encrypted with Windows DPAPI for your Windows account. They give access to the *encrypted* file only. |
| Offline copy | `%LOCALAPPDATA%\PasswordVault\cache\` contains only ciphertext |
| Provider scope | GitHub: fine-grained token for one repo · Dropbox: "App folder" access · Google: `drive.file` (sees only files this app created) |

**Limits you should know about**
- If you forget the master password, the vault cannot be recovered. That is by design.
- The strength of the whole system rests on the master password. Anyone who gets the vault file can try to guess it offline, and Argon2id makes each guess slow. Use 4–6 random words or 16+ random characters.
- .NET strings can't be reliably wiped from memory, so decrypted entries stay in process memory while the vault is unlocked. Malware running as you can read them. No password manager defends against a compromised machine.
- Google Drive has no atomic "write only if unchanged", so the version is checked right before upload. Two devices saving in the same split second could still race, which is very unlikely.

## Build & run

Requires the .NET 10 SDK.

```powershell
dotnet test
```

```powershell
dotnet run --project src/PasswordVault.App
```

End-to-end UI test of the Windows app (first run, vaults, entries, every popup, copy vault, lock/switch, change password). It runs the app against a throwaway data folder and drives only the app's own windows through UI Automation, with no keyboard or mouse input to other programs:

```powershell
pwsh -File tests/ui/WindowsUiTest.ps1
```

End-to-end UI test of the Android app on an emulator or a phone with USB/wireless debugging. It installs a **separate** test copy ("PV UI test", package `local.passwordvault.uitest`), so the real app and its data are never touched, drives it with `adb` + `uiautomator`, and uninstalls it afterwards. Fingerprint unlock is included on emulators (simulated fingers). Don't use the device while it runs.

```powershell
dotnet build src/PasswordVault.Mobile -f net10.0-android -c Debug -p:RuntimeIdentifier=android-arm64 -p:EmbedAssembliesIntoApk=true -p:ApplicationId=local.passwordvault.uitest "-p:ApplicationTitle=PV UI test" -o artifacts/uitest-arm64
```

```powershell
pwsh -File tests/ui/AndroidUiTest.ps1 -Device <serial from adb devices> -Apk artifacts/uitest-arm64/local.passwordvault.uitest-Signed.apk
```

(Use `android-x86` / `android-x64` instead of `android-arm64` for an emulator.)

To make a single standalone `.exe` (no .NET install needed on the target PC, ~110 MB) in `publish\`:

```powershell
dotnet publish src/PasswordVault.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

Set the environment variable `PASSWORDVAULT_HOME` to a folder to keep settings and the offline cache there instead of in your profile (portable use / testing).

## Connecting a cloud provider

The app separates **accounts** from **vaults**:

- **Connect an account once** – *Manage vaults → Connect account*. The account is saved as soon as the connection succeeds.
- **Add any number of vaults** on it – *Manage vaults → Add vault*: pick the account and a location (repository + file path, Dropbox path, or Drive file name). Use a different path or file name for each vault. To open a vault you made on another device, add it with the same account type and location.
- **Copy a vault** – unlock it, then *Vault ▾ → Copy vault to another storage…* (Windows) or *⋮ → Copy vault to another storage…* (Android). The vault is copied to the new place and read back and decrypted to prove the copy is good. You then choose **Copy and use the copy from now on** (the app switches to the new place) or **Copy as a backup only** (you keep using the vault where it is; open the backup later with *Add vault*, same location and master password). The original file is never changed or deleted.
- Removing a vault or account from a device never deletes anything from the cloud.

Version 0.1.0 settings are upgraded automatically into one account plus a vault called "My vault" – nothing to do.

The steps below are also shown, with links, on the account screen in both apps.

### GitHub (simplest)
1. Create a **private** repository, e.g. `my-vault`. The app warns you if it's public.
2. Create a [fine-grained personal access token](https://github.com/settings/personal-access-tokens/new): *Only select repositories* → `my-vault`, *Repository permissions → Contents: Read and write*. Give it an expiry you're comfortable with.
3. In the app, enter the owner, repository, file path (default `vault.pwv`), branch and the token.

Each save is a commit, so GitHub also gives you a version history of the encrypted file.

### Dropbox
1. [Create a Dropbox app](https://www.dropbox.com/developers/apps/create): *Scoped access* → *App folder*.
2. Under **Permissions**, tick `files.content.read` and `files.content.write`, then click Submit.
3. Copy the **App key** into Password Vault and click **Connect Dropbox…**. Approve access in the browser, then paste the code Dropbox shows. No app secret is needed (the app uses OAuth PKCE).

### Google Drive (hidden for now)

> Google Drive is currently **not offered** in the apps: setting up your own Google Cloud OAuth app proved too hard for most people. The code is still in the project, and Google Drive may return as a simple "Sign in with Google" later. The steps below are kept for reference.
1. In [Google Cloud Console](https://console.cloud.google.com/), create a project and enable the **Google Drive API**.
2. Under **OAuth consent screen**, set it up as *External*, add the scope `.../auth/drive.file`, and **publish the app** (set it to *In production*). `drive.file` is a non-sensitive scope, so Google doesn't require verification. Apps left in *Testing* get refresh tokens that **expire after 7 days**.
3. Under **Credentials**, create an **OAuth client ID** of type **Desktop app**.
4. Enter the client ID and secret in Password Vault and click **Connect Google Drive…**. Sign in in the browser, and the app receives the result on a temporary `127.0.0.1` port.

## Android app

The Android app (`src/PasswordVault.Mobile`, .NET MAUI) shares the same encryption, sync and cloud code with the PC app. **Point both at the same storage location** (same repository + path, same Dropbox app key + path, or same Google client + file name) and they share one vault, merging edits from either side.

**Install on your phone**
1. Copy `artifacts/android/PasswordVault-android-arm64.apk` to the phone, or run `adb install artifacts/android/PasswordVault-android-arm64.apk` with USB debugging on.
2. Allow "Install unknown apps" for the app you open it with.
3. Open Password Vault, tap **Manage vaults**, connect the same kind of account as on your PC, then **Add vault** with the same location and unlock it with its master password.

Use **Copy** on a row to copy the password, or tap an entry to view and edit it. Pull down to sync.

**Phone-specific protections**
- Cloud tokens are kept in Android SecureStorage, whose key lives in the Android Keystore.
- The app locks after 30 s in the background and wipes the key from memory.
- Screenshots, screen recording and the Recents thumbnail are blocked (release builds only, so debug builds can be screenshotted during development).
- Copied passwords are flagged as sensitive, so Android 13+ hides them in the clipboard preview, and they are cleared after 20 s.
- The app is excluded from Android cloud backup and device-to-device transfer.
- Password fields turn off keyboard spell-check and prediction.

**Build it yourself**

```powershell
dotnet build src/PasswordVault.Mobile -t:InstallAndroidDependencies -f net10.0-android "-p:AndroidSdkDirectory=$env:LOCALAPPDATA\Android\Sdk" -p:AcceptAndroidSDKLicenses=true
```

```powershell
dotnet publish src/PasswordVault.Mobile -f net10.0-android -c Release -p:AndroidPackageFormat=apk -p:RuntimeIdentifier=android-arm64 "-p:AndroidSdkDirectory=$env:LOCALAPPDATA\Android\Sdk"
```

The APK is written to `src/PasswordVault.Mobile/bin/Release/net10.0-android/android-arm64/publish/`. It is signed with the local *debug* key, which is fine for installing on your own phone. To publish on Google Play, or to make sure future updates install over it, create your own signing key and pass `-p:AndroidKeyStore=true -p:AndroidSigningKeyStore=… -p:AndroidSigningKeyAlias=…` (see Microsoft's ".NET MAUI Android publish" docs).

**Notes**
- Unlocking takes a few seconds on a phone. That's the deliberately slow Argon2id key derivation, using the same parameters as on the PC.
- For **Google Drive** on the phone, the sign-in uses the same "Desktop app" OAuth client and a `127.0.0.1` redirect handled inside the app. This is the least-tested path (see *Status* below). GitHub and Dropbox use the same sign-in steps as on the PC.

## Status

| Area | Tested |
|---|---|
| Crypto, tamper detection, merge, multi-device sync, offline mode, quick-unlock key handling | Automated tests (52) |
| GitHub / Dropbox adapters | Against simulated HTTP responses only |
| Windows app | Run by hand: create, unlock, wrong password, add entry |
| Android app | Emulator (Android 11): setup, create, wrong password, unlock, add entry, lock, 30 s auto-lock, light and dark theme |
| Android fingerprint unlock | Emulator with simulated fingerprints: enable, unlock, wrong finger rejected, fallback to password, turned off when a new fingerprint is enrolled |
| Android release build on a real phone | Galaxy S25 Ultra (Android 17) |
| PC ⇄ phone format | A vault created on Android decrypts with the PC code |
| Windows Hello unlock | **Not yet** – builds, not yet run with a real Hello prompt |
| Fingerprint unlock on a real phone | Works on a Galaxy S25 Ultra |
| GitHub storage with a real account | Works (tested on Android) |
| Dropbox with a real account | Works: connecting and creating a vault tested on a real phone. Connecting now asks Dropbox for the file permissions and refuses a connection without them, explaining the fix |
| Multiple vaults, switching, copying a vault (switch over), upgrade from 0.1.0 | Android emulator and Windows (vaults stored on the device); copy logic, including backup-only, also covered by automated tests. Upgrade also run on a real phone |
| Fingerprint prompt only on app start / auto-lock / choosing a vault (not after Lock or Switch vault) | Android emulator |
| Copying a vault between real cloud accounts; backup-only copy in the apps | **Not yet** |
| Google Drive | Hidden for now – setup too complex |

This project has **not** had an independent security audit. Review the code before trusting it with important secrets.

## Keyboard shortcuts (Windows)

| Key | Action |
|---|---|
| Ctrl+F | Search (Enter / ↓ jumps to the first result) |
| Ctrl+N | Add entry |
| Enter | Edit selected |
| Del | Delete selected |
| Ctrl+C | Copy password |
| Ctrl+B | Copy username |
| F5 | Sync now |
| Ctrl+L | Lock |

## Project layout

```
src/PasswordVault.Core     crypto, vault format, merge, sync engine, storage providers (no UI)
  Crypto/                  VaultCrypto (Argon2id + AES-GCM), PasswordGenerator
  Storage/                 IVaultStorage, GitHub/Dropbox/GoogleDrive/LocalFile, OAuth helpers
  Sync/                    VaultSession (unlock, save, conflict merge, offline), VaultMerger
src/PasswordVault.App      Windows app (WinForms), DPAPI-protected settings
src/PasswordVault.Mobile   Android app (.NET MAUI), Keystore-protected settings
tests/PasswordVault.Tests  crypto, tamper detection, merge, multi-device sync, offline, provider HTTP stubs
```

## Changelog

See [CHANGELOG.md](CHANGELOG.md).

## Disclaimer

**Use Password Vault at your own risk.** By using it you accept the following:

- **No warranty.** The software is provided "as is", without warranty of any kind, as stated in the [MIT license](LICENSE). It has not been independently security-audited.
- **Third-party storage.** GitHub, Dropbox and Google Drive are operated by their own companies. The authors of Password Vault do not run, control or have any affiliation with them, and are not responsible for their security, availability, data breaches, account suspensions, policy changes or loss of data stored with them.
- **Your responsibility.** You are responsible for choosing a strong master password, for keeping it secret, for securing your storage accounts and access tokens, and for the security of the devices you use Password Vault on. Encryption protects the vault only as well as the master password does: anyone who obtains the vault file can try to guess it offline.
- **No recovery.** If you forget your master password, your vault cannot be recovered by anyone. Keep your own backups.
- **No liability.** To the maximum extent permitted by applicable law, the authors and contributors are not liable for any damages or losses of any kind, including leaked, stolen, exposed or lost passwords or other secrets, unauthorised access to your accounts, or loss of data, whether caused by the software, a storage provider, your devices or anyone else.

GitHub, Dropbox and Google Drive are trademarks of their respective owners. Password Vault is not endorsed by or affiliated with them.

## License

[MIT](LICENSE). The bundled Open Sans fonts (Android app) are under the SIL Open Font License.
