# Changelog

All notable changes to Password Vault. Versions before 1.0 are pre-releases.

## [0.2.0] – 2026-11-30

### Added
- **Multiple vaults.** Keep as many vaults as you like, on any mix of storage – several on one account or in one GitHub repository (use a different file path for each). Each vault has its own master password. Pick the vault on the unlock screen; one vault is open at a time.
- **Accounts.** Connect GitHub or Dropbox once under *Manage vaults*, then add any number of vaults on that account. An account is saved the moment the connection succeeds.
- **Copy vault to another storage** (e.g. GitHub → Dropbox). The copy is read back and decrypted to prove it is intact; then choose **Copy and use the copy from now on** or **Copy as a backup only**. The original file is never changed or deleted, and an existing file is never overwritten.
- **Switch vault** in the vault menu (Android ⋮ / Windows *Vault ▾*).
- **Fingerprint / Windows Hello unlock per vault**, with its own 14-day master-password reminder.
- Dropbox connections are checked when connecting: the app asks Dropbox for the file permissions it needs and refuses a connection without them, explaining the fix.
- Clear, actionable Dropbox error messages (missing app permission, revoked connection, bad path, full Dropbox, rate limit).
- Step-by-step setup guides on the account screens, with links to the right web pages; a short liability notice on the setup screens.
- App icon on Android (launcher, splash, unlock screen) and Windows (exe, taskbar, windows).
- Android light and dark theme support.
- End-to-end UI tests for both apps (`tests/ui/`), plus 52 automated unit tests.

### Changed
- Settings from 0.1.0 are upgraded automatically into one account plus a vault called "My vault", keeping your connection, unsynced offline edits and fingerprint / Windows Hello unlock.
- Fingerprint / Windows Hello now prompts automatically only when the app starts, after it locked itself, or when you pick a vault – not after you press **Lock** or **Switch vault**.
- Windows: all popups are the app's own windows instead of Windows message boxes.
- **Google Drive is hidden for now.** Setting up your own Google Cloud OAuth app proved too hard; it may return as a simple "Sign in with Google". (Existing Google Drive accounts keep working.)

### Fixed
- **Dropbox:** connecting did not switch the app to Dropbox – the connection was only kept if you also pressed *Save* at the bottom of the page.
- **Dropbox:** creating a vault failed with a misleading "access was revoked" message when the Dropbox app's permissions had been submitted after connecting.
- After locking, the fingerprint prompt immediately reopened for the same vault, so another vault could only be picked after dismissing it.
- An upgraded vault re-offered fingerprint unlock even though you had already answered.
- Windows: the Unlock/Create button announced the wrong label to screen readers.

## [0.1.0] – 2026-11-30

First public pre-release.

- Password manager for Windows and Android; vault encrypted on the device with Argon2id + AES-256-GCM before syncing.
- Sync with GitHub (private repo), Dropbox or Google Drive, or a local file; per-entry merge across devices; offline use.
- Fingerprint unlock (Android) and Windows Hello unlock (Windows).
- Password generator, search, auto-lock, clipboard cleared after 20 s and kept out of clipboard history, screenshots blocked on Android.
