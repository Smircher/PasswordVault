<#
  End-to-end UI test for the Windows app.

  Runs a fresh copy of the app against a throwaway data folder (PASSWORDVAULT_HOME) and drives ONLY that
  process's windows through Windows UI Automation: no keystrokes or mouse input go to whatever has focus.
  Vaults are stored as local files, so no cloud accounts are needed. Windows Hello is not exercised
  (its prompt is a system dialog); the "Faster unlock" offer is declined if it appears.

  Usage (from the repository root, after building):
    pwsh -File tests/ui/WindowsUiTest.ps1
    pwsh -File tests/ui/WindowsUiTest.ps1 -Exe path\to\PasswordVault.App.exe
  Exit code 0 = all checks passed.
#>
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\..\src\PasswordVault.App\bin\Debug\net10.0-windows10.0.19041.0\PasswordVault.App.exe'),
    [string]$DataDir = (Join-Path ([IO.Path]::GetTempPath()) "pwvault-uitest-$(Get-Date -Format yyyyMMdd-HHmmss)")
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$AE = [System.Windows.Automation.AutomationElement]; $TS = [System.Windows.Automation.TreeScope]; $CT = [System.Windows.Automation.ControlType]
$Pw = 'correct-horse-battery-1'; $Pw2 = 'a-brand-new-master-pw'
$script:pass = 0; $script:fail = 0

function Check([string]$what, [bool]$ok, [string]$detail = '') {
    if ($ok) { $script:pass++; Write-Host "  PASS  $what" -ForegroundColor Green }
    else { $script:fail++; Write-Host "  FAIL  $what $detail" -ForegroundColor Red }
}

function Prop($name, $value) { New-Object System.Windows.Automation.PropertyCondition($AE::"${name}Property", $value) }

# A window of the app under test (top-level or owned), by title wildcard.
function Win([string]$title, [int]$seconds = 15) {
    $deadline = (Get-Date).AddSeconds($seconds)
    do {
        foreach ($top in $AE::RootElement.FindAll($TS::Children, (Prop ProcessId $script:proc.Id))) {
            if ($top.Current.Name -like $title) { return $top }
            foreach ($w in $top.FindAll($TS::Descendants, (Prop ControlType $CT::Window))) { if ($w.Current.Name -like $title) { return $w } }
        }
        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $deadline)
    throw "Window '$title' did not appear"
}

function TryWin([string]$title, [int]$seconds = 3) { try { Win $title $seconds } catch { $null } }

function WaitGone($window, [int]$seconds = 15) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) { try { $null = $window.Current.Name; Start-Sleep -Milliseconds 250 } catch { return $true } }
    return $false
}

function ById($root, [string]$id) {
    for ($i = 0; $i -lt 40; $i++) { $e = $root.FindFirst($TS::Descendants, (Prop AutomationId $id)); if ($e) { return $e }; Start-Sleep -Milliseconds 250 }
    throw "Element '$id' not found in '$($root.Current.Name)'"
}

function ByName($root, [string]$name, $type = $CT::Button) {
    $cond = New-Object System.Windows.Automation.AndCondition((Prop Name $name), (Prop ControlType $type))
    for ($i = 0; $i -lt 40; $i++) { $e = $root.FindFirst($TS::Descendants, $cond); if ($e) { return $e }; Start-Sleep -Milliseconds 250 }
    throw "$($type.ProgrammaticName) '$name' not found in '$($root.Current.Name)'"
}

function Click($e) { $e.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
function SetText($e, [string]$text) { $e.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($text) }
function TextOf($e) { try { $e.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value } catch { $e.Current.Name } }
function Names($root, $type) { @($root.FindAll($TS::Descendants, (Prop ControlType $type)) | ForEach-Object { $_.Current.Name }) }

function Choose($combo, [string]$item) {
    $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    Start-Sleep -Milliseconds 300
    $combo.FindFirst($TS::Descendants, (Prop Name $item)).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
    Start-Sleep -Milliseconds 500
}

function Menu($main, [string]$item) {
    $vaultMenu = $null
    for ($i = 0; $i -lt 40 -and -not $vaultMenu; $i++) { $vaultMenu = $main.FindFirst($TS::Descendants, (Prop Name 'Vault ▾')); if (-not $vaultMenu) { Start-Sleep -Milliseconds 250 } }
    $vaultMenu.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()   # a ToolStrip drop-down, whatever control type it reports
    Start-Sleep -Milliseconds 400
    Click (ByName $AE::RootElement $item $CT::MenuItem)
}

function DeclineHelloOffer { if ($o = TryWin 'Faster unlock' 4) { Click (ByName $o 'Not now'); $null = WaitGone $o } }

function Unlock([string]$password) {
    $u = Win 'Password Vault'
    SetText (ById $u 'MasterPassword') $password
    Click (ByName $u 'Unlock')
}

function AddEntry($main, [string]$title, [string]$user) {
    Click (ByName $main '➕ Add')
    $e = Win 'Add entry'
    SetText (ById $e 'EntryTitle') $title
    SetText (ById $e 'EntryUsername') $user
    Click (ByName $e 'Save')
    $null = WaitGone $e
    Start-Sleep -Milliseconds 800
}

function EntryTitles($main) { Names (ById $main 'Entries') $CT::ListItem }

function Settings { Get-Content (Join-Path $DataDir 'settings.json') -Raw | ConvertFrom-Json }

# ---------------------------------------------------------------------------------------------------------------
if (-not (Test-Path $Exe)) { throw "App not found at $Exe – build it first (dotnet build src/PasswordVault.App)." }
New-Item -ItemType Directory -Force $DataDir | Out-Null
$vaults = Join-Path $DataDir 'vaults'
Write-Host "Data folder: $DataDir"
$env:PASSWORDVAULT_HOME = $DataDir
$script:proc = Start-Process $Exe -PassThru
Remove-Item Env:PASSWORDVAULT_HOME

try {
    Write-Host "`n1. First run: add and create a vault"
    $welcome = Win 'Welcome*'
    Check 'first run opens Manage vaults' $true
    Click (ByName $welcome 'Add vault…')
    $add = Win 'Add vault'
    SetText (ById $add 'VaultName') 'Personal'
    SetText (ById $add 'LocalPath') (Join-Path $vaults 'personal.pwv')
    Click (ByName $add 'Add vault')
    $null = WaitGone $add
    $unlock = Win 'Password Vault'
    Check 'unlock screen offers to create the new vault' ((TextOf (ById $unlock 'Hint')) -like 'No vault file there yet*')
    SetText (ById $unlock 'MasterPassword') $Pw
    SetText (ById $unlock 'ConfirmPassword') $Pw
    Click (ByName $unlock 'Create')
    DeclineHelloOffer
    $main = Win 'Personal – Password Vault' 30
    Check 'vault created and opened' $true
    Check 'vault file written' (Test-Path (Join-Path $vaults 'personal.pwv'))

    Write-Host "`n2. Entries and the delete confirmation"
    AddEntry $main 'Bank' 'alice'
    Check 'entry added' ((EntryTitles $main) -contains 'Bank')
    (ById $main 'Entries').FindFirst($TS::Descendants, (Prop Name 'Bank')).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Click (ByName $main '🗑 Delete')
    $confirm = Win 'Delete entry'
    Check 'delete asks with Delete / Cancel buttons' (((Names $confirm $CT::Button) -contains 'Delete') -and ((Names $confirm $CT::Button) -contains 'Cancel'))
    Click (ByName $confirm 'Cancel'); $null = WaitGone $confirm; Start-Sleep -Milliseconds 500
    Check 'Cancel keeps the entry' ((EntryTitles $main) -contains 'Bank')
    Click (ByName $main '🗑 Delete')
    $confirm = Win 'Delete entry'
    Click (ByName $confirm 'Delete'); $null = WaitGone $confirm; Start-Sleep -Milliseconds 800
    Check 'Delete removes the entry' (-not ((EntryTitles $main) -contains 'Bank'))
    AddEntry $main 'Email' 'alice@example.com'

    Write-Host "`n3. Copy vault as a backup only"
    Menu $main 'Copy vault to another storage…'
    $copy = Win 'Copy "Personal"'
    SetText (ById $copy 'LocalPath') (Join-Path $vaults 'personal-backup.pwv')
    Click (ByName $copy 'Copy vault here')
    $choice = Win 'Copy vault'
    $buttons = Names $choice $CT::Button
    Check 'copy offers "use the copy" and "backup only"' ((($buttons | Where-Object { $_ -like '*use the copy*' }).Count -eq 1) -and ($buttons -contains 'Copy as a backup only'))
    Click (ByName $choice 'Copy as a backup only')
    $done = Win 'Backup saved' 30
    Click (ByName $done 'OK'); $null = WaitGone $done
    Check 'backup file created' (Test-Path (Join-Path $vaults 'personal-backup.pwv'))
    Check 'vault still uses the original' ((Settings).Profiles.Vaults[0].LocalPath -like '*personal.pwv')

    Write-Host "`n4. Copying onto an existing file is refused"
    Menu $main 'Copy vault to another storage…'
    $copy = Win 'Copy "Personal"'
    SetText (ById $copy 'LocalPath') (Join-Path $vaults 'personal-backup.pwv')
    Click (ByName $copy 'Copy vault here')
    Start-Sleep 2
    Check 'existing file is not overwritten' ((TextOf (ById $copy 'Status')) -like '*already a vault file*')
    Click (ByName $copy 'Cancel'); $null = WaitGone $copy

    Write-Host "`n5. Copy vault and use the copy"
    Menu $main 'Copy vault to another storage…'
    $copy = Win 'Copy "Personal"'
    SetText (ById $copy 'LocalPath') (Join-Path $vaults 'personal-moved.pwv')
    Click (ByName $copy 'Copy vault here')
    $choice = Win 'Copy vault'
    Click ($choice.FindFirst($TS::Descendants, (New-Object System.Windows.Automation.AndCondition((Prop ControlType $CT::Button), (Prop Name 'Copy and use the copy from now on')))))
    $done = Win 'Vault copied' 30
    Click (ByName $done 'OK'); $null = WaitGone $done
    Check 'vault now uses the copy' ((Settings).Profiles.Vaults[0].LocalPath -like '*personal-moved.pwv')
    Check 'original file left in place' (Test-Path (Join-Path $vaults 'personal.pwv'))

    Write-Host "`n6. Change master password (app prompt windows)"
    Menu $main 'Change master password…'
    $p = Win 'Change master password'
    SetText ($p.FindFirst($TS::Descendants, (Prop ControlType $CT::Edit))) $Pw2
    Click (ByName $p 'OK'); $null = WaitGone $p
    $p = Win 'Change master password'
    SetText ($p.FindFirst($TS::Descendants, (Prop ControlType $CT::Edit))) $Pw2
    Click (ByName $p 'OK'); $null = WaitGone $p
    Start-Sleep 4

    Write-Host "`n7. Lock, wrong password, unlock with the new password"
    Click (ByName $main '🔒 Lock')
    $null = WaitGone $main
    $unlock = Win 'Password Vault'
    Check 'Lock returns to the unlock screen' $true
    Unlock 'not-the-password'
    Start-Sleep 5
    Check 'wrong password is rejected' ((TextOf (ById $unlock 'Hint')) -eq 'Wrong master password.')
    Unlock $Pw
    Start-Sleep 5
    Check 'old master password no longer works' ((TextOf (ById $unlock 'Hint')) -eq 'Wrong master password.')
    Unlock $Pw2
    DeclineHelloOffer
    $main = Win 'Personal – Password Vault' 30
    Check 'new master password unlocks; entry kept after copy + password change' ((EntryTitles $main) -contains 'Email')

    Write-Host "`n8. Second vault and switching"
    Menu $main 'Switch vault…'
    $null = WaitGone $main
    $unlock = Win 'Password Vault'
    Click (ByName $unlock 'Manage vaults…')
    $manage = Win 'Manage vaults'
    Click (ByName $manage 'Add vault…')
    $add = Win 'Add vault'
    SetText (ById $add 'VaultName') 'Work'
    SetText (ById $add 'LocalPath') (Join-Path $vaults 'work.pwv')
    Click (ByName $add 'Add vault')
    $null = WaitGone $add; $null = WaitGone $manage
    $unlock = Win 'Password Vault'
    SetText (ById $unlock 'MasterPassword') $Pw
    SetText (ById $unlock 'ConfirmPassword') $Pw
    Click (ByName $unlock 'Create')
    DeclineHelloOffer
    $main = Win 'Work – Password Vault' 30
    Check 'second vault created' ((EntryTitles $main).Count -eq 0)
    Click (ByName $main '🔒 Lock'); $null = WaitGone $main
    $unlock = Win 'Password Vault'
    $list = ById $unlock 'VaultList'
    $list.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand(); Start-Sleep -Milliseconds 300
    $items = Names $list $CT::ListItem
    $list.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
    Check 'vault list shows both vaults' (($items -contains 'Personal') -and ($items -contains 'Work'))
    Choose $list 'Personal'
    Unlock $Pw2
    DeclineHelloOffer
    $main = Win 'Personal – Password Vault' 30
    Check 'switching to the other vault opens it' ((EntryTitles $main) -contains 'Email')

    Write-Host "`n9. Remove a vault from this PC (file is kept)"
    Click (ByName $main '🔒 Lock'); $null = WaitGone $main
    $unlock = Win 'Password Vault'
    Click (ByName $unlock 'Manage vaults…')
    $manage = Win 'Manage vaults'
    (ById $manage 'Vaults').FindFirst($TS::Descendants, (Prop Name 'Work')).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Click (ByName $manage 'Edit / remove…')
    $edit = Win 'Work'
    Click (ByName $edit 'Remove from this PC…')
    $confirm = Win 'Remove vault'
    Check 'remove asks for confirmation' ((Names $confirm $CT::Button) -contains 'Remove')
    Click (ByName $confirm 'Remove'); $null = WaitGone $confirm; $null = WaitGone $edit
    Start-Sleep 1
    Check 'vault removed from the list' (-not ((Names (ById $manage 'Vaults') $CT::ListItem) -contains 'Work'))
    Check 'vault file itself kept' (Test-Path (Join-Path $vaults 'work.pwv'))
    Click (ByName $manage 'Close'); $null = WaitGone $manage

    Write-Host "`n10. Quit"
    $unlock = Win 'Password Vault'
    Click (ByName $unlock 'Quit')
    Check 'app exits' ($script:proc.WaitForExit(10000))
}
catch {
    $script:fail++
    Write-Host "  FAIL  $($_.Exception.Message)" -ForegroundColor Red
    Write-Host "        at line $($_.InvocationInfo.ScriptLineNumber): $($_.InvocationInfo.Line.Trim())" -ForegroundColor DarkGray
}
finally {
    if (-not $script:proc.HasExited) { Stop-Process -Id $script:proc.Id -Force }
}

Write-Host "`n$($script:pass) passed, $($script:fail) failed. Data folder kept for inspection: $DataDir"
exit ([int]($script:fail -gt 0))

