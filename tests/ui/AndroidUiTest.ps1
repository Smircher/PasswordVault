<#
  End-to-end UI test for the Android app.

  Installs a SEPARATE test copy of the app (package local.passwordvault.uitest, label "PV UI test"), so the real
  Password Vault on the device and its data are never touched. Drives it with adb + uiautomator: it reads the screen,
  taps elements it found, and types only after checking the test app is in front.
  Vaults are stored on the device, so no cloud accounts are needed.
  Fingerprint unlock is tested only on an emulator (fingers are simulated with "adb emu finger").

  Build the test app first (debug, so the test can inspect its files):
    dotnet build src/PasswordVault.Mobile -f net10.0-android -c Debug -p:RuntimeIdentifier=android-arm64 `
      -p:EmbedAssembliesIntoApk=true -p:ApplicationId=local.passwordvault.uitest "-p:ApplicationTitle=PV UI test" -o artifacts/uitest-arm64
  (android-x86 for the x86 emulator.) Then:
    pwsh -File tests/ui/AndroidUiTest.ps1 -Device <serial from adb devices> -Apk <path to *-Signed.apk>
  Don't use the device while the test runs. Exit code 0 = all checks passed. The test app is uninstalled at the end
  unless -KeepApp is given.
#>
param(
    [Parameter(Mandatory)][string]$Device,
    [Parameter(Mandatory)][string]$Apk,
    [string]$Package = 'local.passwordvault.uitest',
    [switch]$KeepApp
)
$ErrorActionPreference = 'Stop'
$adbExe = Join-Path $env:LOCALAPPDATA 'Android\Sdk\platform-tools\adb.exe'
$Pw = 'correct-horse-battery-1'; $Pw2 = 'a-brand-new-master-pw'
$isEmulator = $Device -like 'emulator-*'
$script:pass = 0; $script:fail = 0

function Check([string]$what, [bool]$ok, [string]$detail = '') {
    if ($ok) { $script:pass++; Write-Host "  PASS  $what" -ForegroundColor Green }
    else { $script:fail++; Write-Host "  FAIL  $what $detail" -ForegroundColor Red }
}
function Adb { $out = & $adbExe -s $Device @args 2>&1; return $out }

# ---- reading the screen ---------------------------------------------------------------------------------------
function Screen {
    for ($i = 0; $i -lt 5; $i++) {
        $null = Adb shell uiautomator dump /sdcard/pvt.xml
        $raw = (Adb shell cat /sdcard/pvt.xml) -join "`n"
        if ($raw -match '<hierarchy') {
            $xml = [xml]$raw.Substring($raw.IndexOf('<?xml') -ge 0 ? $raw.IndexOf('<?xml') : $raw.IndexOf('<hierarchy'))
            return @($xml.SelectNodes('//node') | ForEach-Object {
                $b = [regex]::Match($_.bounds, '\[(\d+),(\d+)\]\[(\d+),(\d+)\]')
                [pscustomobject]@{
                    Text = $_.text; Desc = $_.'content-desc'; Hint = $_.hint; Class = $_.class; Pkg = $_.package; Password = ($_.password -eq 'true')
                    X = [int](([int]$b.Groups[1].Value + [int]$b.Groups[3].Value) / 2); Y = [int](([int]$b.Groups[2].Value + [int]$b.Groups[4].Value) / 2)
                    Top = [int]$b.Groups[2].Value
                }
            })
        }
        Start-Sleep -Milliseconds 500
    }
    throw 'Could not read the screen'
}
function Texts { @(Screen | ForEach-Object { $_.Text; $_.Desc } | Where-Object { $_ }) }
function Has([string]$pattern) { [bool](Texts | Where-Object { $_ -match $pattern }) }

function WaitFor([string]$pattern, [int]$seconds = 20) {
    $deadline = (Get-Date).AddSeconds($seconds)
    do { if (Has $pattern) { return $true }; Start-Sleep -Milliseconds 700 } while ((Get-Date) -lt $deadline)
    return $false
}
function Expect([string]$pattern, [string]$what, [int]$seconds = 20) {
    if (-not (WaitFor $pattern $seconds)) { throw "$what – '$pattern' did not appear. On screen: $((Texts) -join ' | ')" }
}

# ---- acting --------------------------------------------------------------------------------------------------
function KeyboardShown { [bool]((Adb shell dumpsys input_method) | Select-String 'mInputShown=true') }
function HideKeyboard { if (KeyboardShown) { $null = Adb shell input keyevent 4; Start-Sleep -Milliseconds 500 } }   # Back only closes the keyboard
function Foreground {
    $focus = (Adb shell dumpsys window) | Select-String 'mCurrentFocus|mFocusedApp' | Select-Object -First 2
    if (-not ($focus -match [regex]::Escape($Package))) { throw "The test app is not in front ($focus) – stopping before typing anything." }
}

function FindNode([string]$label, [switch]$Last, [string]$class = '') {
    $matches = @(Screen | Where-Object { ($_.Text -eq $label -or $_.Desc -eq $label) -and ($class -eq '' -or $_.Class -like "*$class") })
    if ($matches.Count -eq 0) { return $null }
    if ($Last) { return $matches[-1] } else { return $matches[0] }
}

# Taps the element with this exact text/description; scrolls down to find it if needed.
function Tap([string]$label, [switch]$Last, [int]$seconds = 15, [string]$class = '') {
    $deadline = (Get-Date).AddSeconds($seconds); $scrolls = 0
    HideKeyboard   # an open keyboard can cover the target, and a tap there would type a character instead
    do {
        $n = FindNode $label -Last:$Last -class $class
        if ($n) { $null = Adb shell input tap $n.X $n.Y; Start-Sleep -Milliseconds 700; return }
        if (KeyboardShown) { HideKeyboard }
        elseif ($scrolls -lt 4) { $null = Adb shell input swipe 500 1500 500 700 300; $scrolls++ }
        Start-Sleep -Milliseconds 600
    } while ((Get-Date) -lt $deadline)
    throw "Could not find '$label' to tap. On screen: $((Texts) -join ' | ')"
}

# Types into a text field, replacing what was there. The field is found by its placeholder ($hint; older Android
# versions only report it while the field is empty) or, with -Caption, as the first field below that caption label.
function TypeInto([string]$hint, [string]$value, [string]$Caption = '') {
    HideKeyboard   # an open keyboard can cover the field we are looking for
    $n = $null
    for ($i = 0; $i -lt 20 -and -not $n; $i++) {
        $nodes = Screen
        $n = $nodes | Where-Object { $_.Class -like '*EditText' -and ($_.Hint -eq $hint -or $_.Text -eq $hint) } | Select-Object -First 1
        if (-not $n -and $hint -eq 'Master password') {   # first password field on the unlock screen, even when filled
            $n = $nodes | Where-Object { $_.Class -like '*EditText' -and $_.Password } | Sort-Object Top | Select-Object -First 1
        }
        if (-not $n -and $Caption) {
            $cap = $nodes | Where-Object { $_.Text -eq $Caption -and $_.Class -like '*TextView' } | Select-Object -First 1
            if ($cap) { $n = $nodes | Where-Object { $_.Class -like '*EditText' -and $_.Top -gt $cap.Top } | Sort-Object Top | Select-Object -First 1 }
        }
        if (-not $n) { Start-Sleep -Milliseconds 500 }
    }
    if (-not $n) { throw "No text field '$hint'. On screen: $((Texts) -join ' | ')" }
    $null = Adb shell input tap $n.X $n.Y; Start-Sleep -Milliseconds 500
    Foreground
    $null = Adb shell input keyevent 123                       # move to end
    $null = Adb shell input keyevent @(1..40 | ForEach-Object { 67 })   # delete existing text
    $null = Adb shell input text ($value -replace ' ', '%s')
    Start-Sleep -Milliseconds 300
}

# Taps $label until $expect appears (a tap during a page transition can be swallowed).
function TapUntil([string]$label, [string]$expect, [int]$tries = 4, [switch]$Last) {
    for ($i = 0; $i -lt $tries; $i++) {
        Tap $label -Last:$Last
        if (WaitFor $expect 6) { return }
    }
    throw "Tapping '$label' never led to '$expect'. On screen: $((Texts) -join ' | ')"
}

function Finger { $null = Adb emu finger touch 1; Start-Sleep -Milliseconds 800; $null = Adb emu finger remove 1; Start-Sleep -Milliseconds 500 }

# Touches the simulated finger until $expect appears (a touch before the prompt is listening is ignored).
function FingerUntil([string]$expect, [int]$tries = 4) {
    Start-Sleep -Milliseconds 1200
    for ($i = 0; $i -lt $tries; $i++) { Finger; if (WaitFor $expect 6) { return $true } }
    return $false
}
function Menu([string]$item) { HideKeyboard; Tap 'More options'; Tap $item }
function DeclineFasterUnlock { if (WaitFor '^Faster unlock$' 4) { Tap 'Not now' } }
function Prefs { (Adb shell run-as $Package cat "shared_prefs/${Package}_preferences.xml") -join "`n" -replace '&quot;', '"' }
function VaultFiles { @(Adb shell run-as $Package ls files/vaults) | Where-Object { $_ -like '*.pwv' } }
function UnlockWith([string]$password) { HideKeyboard; TypeInto 'Master password' $password; Tap 'Unlock' -Last; }

# ---------------------------------------------------------------------------------------------------------------
Write-Host "Device: $Device $(if ($isEmulator) { '(emulator – fingerprint steps included)' } else { '(real device – fingerprint steps skipped)' })"
$null = Adb uninstall $Package
$inst = Adb install --user 0 -r $Apk
if (-not ($inst -match 'Success')) { throw "Install failed: $inst" }
$null = Adb shell monkey -p $Package -c android.intent.category.LAUNCHER 1

try {
    Write-Host "`n1. First run: add and create a vault"
    Expect 'Add your first vault' 'Welcome screen'
    Check 'first run shows "Add your first vault"' $true
    Tap 'Add your first vault'
    Tap 'Add vault' -Last
    Expect 'This phone only' 'Add vault page'
    TypeInto 'Vault name' 'Personal' -Caption 'Name'
    HideKeyboard
    Tap 'Add vault' -Last -class 'Button'
    Expect 'Create "Personal"' 'Create screen'
    Check 'new vault goes to the create screen' $true
    TypeInto 'Master password' $Pw
    TypeInto 'Confirm master password' $Pw
    HideKeyboard
    Tap 'Create vault'
    DeclineFasterUnlock
    Expect 'No entries yet' 'empty vault'
    Check 'vault created and opened' (Has '^Personal$')
    Check 'vault file written' ((VaultFiles).Count -eq 1)

    Write-Host "`n2. Entries and the delete confirmation"
    TapUntil 'Add' '^New entry$'
    TypeInto 'Title' 'Bank' -Caption 'Title'
    TypeInto 'Username or email' 'alice' -Caption 'Username'
    HideKeyboard
    Tap 'Save'
    Expect '^Bank$' 'entry in list'
    Check 'entry added' $true
    TapUntil 'Bank' 'Generate'
    Menu 'Delete'
    Expect '^Delete entry$' 'delete confirmation'
    Check 'delete asks with Delete / Cancel' ((Has '^Delete$') -and (Has '^Cancel$'))
    Tap 'Cancel'
    Tap 'Navigate up'
    Check 'Cancel keeps the entry' (WaitFor '^Bank$' 5)
    TapUntil 'Bank' 'Generate'
    Menu 'Delete'
    Expect '^Delete entry$' 'delete confirmation'
    Tap 'Delete' -Last
    Check 'Delete removes the entry' (WaitFor 'No entries yet' 10)
    TapUntil 'Add' '^New entry$'
    TypeInto 'Title' 'Email' -Caption 'Title'
    HideKeyboard
    Tap 'Save'
    Expect '^Email$' 'second entry'

    Write-Host "`n3. Copy vault as a backup only"
    $before = Prefs
    Menu 'Copy vault to another storage…'
    Expect 'Copy "Personal"' 'copy page'
    Tap 'Copy vault here'
    Expect 'Copy as a backup only' 'copy choice'
    Check 'copy offers "use the copy" and "backup only"' ((Has '^Copy and use the copy from now on$') -and (Has '^Copy as a backup only$'))
    Tap 'Copy as a backup only'
    Expect '^Backup saved$' 'backup result' 30
    Tap 'OK'
    Check 'backup file created' ((VaultFiles).Count -eq 2)
    $origPath = [regex]::Match($before, '"LocalPath":\s*"([^"]+)"').Groups[1].Value
    Check 'vault still uses the original' ((Prefs) -match [regex]::Escape($origPath))

    Write-Host "`n4. Copy vault and use the copy"
    Menu 'Copy vault to another storage…'
    Tap 'Copy vault here'
    Expect 'Copy and use the copy from now on' 'copy choice'
    Tap 'Copy and use the copy from now on'
    Expect '^Vault copied$' 'copy result' 30
    Tap 'OK'
    Check 'vault now uses the copy' (-not ((Prefs) -match [regex]::Escape($origPath)))
    Check 'original file left in place' ((VaultFiles) -contains (Split-Path $origPath -Leaf))

    Write-Host "`n5. Change master password"
    Menu 'Change master password'
    Expect 'Type it again' 'password prompt'
    TypeInto 'Password' $Pw2
    TypeInto 'Type it again' $Pw2
    HideKeyboard
    Tap 'OK'
    Expect 'Synced' 'password changed' 30

    Write-Host "`n6. Lock, wrong password, old password, new password"
    TapUntil 'Lock' 'Manage vaults'
    Check 'Lock returns to the unlock screen' $true
    UnlockWith 'not-the-password'
    Check 'wrong password is rejected' (WaitFor 'Wrong master password' 20)
    UnlockWith $Pw
    Check 'old master password no longer works' (WaitFor 'Wrong master password' 20)
    UnlockWith $Pw2
    Expect '^Email$' 'vault after password change' 30
    Check 'new password unlocks; entry kept after copy + password change' $true

    if ($isEmulator) {
        Write-Host "`n7. Fingerprint unlock (emulator)"
        Menu 'Fingerprint unlock…'
        Tap 'Turn on' -Last
        Expect 'Turn on fingerprint unlock' 'system fingerprint prompt'
        Check 'fingerprint unlock turned on' (FingerUntil 'Fingerprint unlock turned on')
        Tap 'Lock'
        Expect 'Manage vaults' 'unlock screen'
        Start-Sleep 3
        Check 'no fingerprint prompt after a manual Lock' (-not (Has 'Use master password'))
        TapUntil 'Unlock with fingerprint' 'Use master password'
        Check 'fingerprint opens the vault' (FingerUntil '^Email$')
    }

    Write-Host "`n8. Second vault and switching"
    Menu 'Switch vault'
    Expect 'Manage vaults' 'unlock screen'
    HideKeyboard
    Tap 'Manage vaults'
    Tap 'Add vault' -Last
    Expect 'This phone only' 'add vault page'
    TypeInto 'Vault name' 'Work' -Caption 'Name'
    HideKeyboard
    Tap 'Add vault' -Last -class 'Button'
    Expect 'Create "Work"' 'create screen'
    TypeInto 'Master password' $Pw
    TypeInto 'Confirm master password' $Pw
    HideKeyboard
    Tap 'Create vault'
    DeclineFasterUnlock
    Expect 'No entries yet' 'second vault'
    Check 'second vault created' (Has '^Work$')
    TapUntil 'Lock' 'Manage vaults'
    HideKeyboard
    Tap 'Work' -class 'EditText'          # the vault picker shows the selected vault
    Expect '^Personal$' 'vault list'
    Check 'vault list shows both vaults' ((Has '^Personal$') -and (Has '^Work$'))
    Tap 'Personal' -Last
    if ($isEmulator) {
        Check 'picking a vault with fingerprint unlock asks for the finger' (WaitFor 'Use master password' 15)
        $null = FingerUntil '^Email$'
    }
    else { UnlockWith $Pw2 }
    Check 'switching to the other vault opens it' (WaitFor '^Email$' 30)

    Write-Host "`n9. Remove a vault from this phone (file is kept)"
    $filesBefore = (VaultFiles).Count
    TapUntil 'Lock' 'Manage vaults'
    HideKeyboard
    Tap 'Manage vaults'
    Tap 'Work'
    Expect 'Remove from this phone' 'vault edit page'
    Tap 'Remove from this phone'
    Expect '^Remove vault$' 'remove confirmation'
    Check 'remove asks for confirmation' (Has '^Remove$')
    Tap 'Remove' -Last
    Expect '^Vaults$' 'manage page'
    Start-Sleep 1
    Check 'vault removed from the list' (-not (Has '^Work$'))
    Check 'vault file itself kept' ((VaultFiles).Count -eq $filesBefore)
}
catch {
    $script:fail++
    Write-Host "  FAIL  $($_.Exception.Message)" -ForegroundColor Red
    Write-Host "        at line $($_.InvocationInfo.ScriptLineNumber): $($_.InvocationInfo.Line.Trim())" -ForegroundColor DarkGray
}
finally {
    $null = Adb shell am force-stop $Package
    $null = Adb shell rm -f /sdcard/pvt.xml
    if (-not $KeepApp) { $null = Adb uninstall $Package; Write-Host "`nTest app uninstalled." }
}

Write-Host "`n$($script:pass) passed, $($script:fail) failed."
exit ([int]($script:fail -gt 0))





