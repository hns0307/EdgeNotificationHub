# UI Automation is loaded by Windows PowerShell on the disposable Setup runner.
param([Parameter(Mandatory)][int]$HubProcessId)
$ErrorActionPreference = 'Stop'
if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:GITHUB_ACTIONS -ne 'true') {
    throw 'Requires the disposable GitHub-hosted Windows Setup job'
}
$hub = Get-Process -Id $HubProcessId
$exe = Join-Path $env:LOCALAPPDATA 'Programs\EdgeNotificationHub\EdgeNotificationHub.exe'
if ($hub.Path -ne $exe -or $hub.MainWindowHandle -eq [IntPtr]::Zero) { throw 'Unexpected installed Hub window' }
$command = '"' + $exe + '" --startup'
function Read-StartupCommand {
    $run = Get-Item -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    $run.GetValue('EdgeNotificationHub.Desktop.A46C101B', $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
}
if ((Read-StartupCommand) -cne $command) { throw 'Expected the synthetic upgraded command' }

Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$window = [System.Windows.Automation.AutomationElement]::FromHandle($hub.MainWindowHandle)
if ($window.Current.ProcessId -ne $HubProcessId) { throw 'Window owner changed' }
function Find-EnabledControl([string]$name) {
    $match = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $name)
    for ($i = 0; $i -lt 60; $i++) {
        $control = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $match)
        if ($control -and $control.Current.IsEnabled -and $control.Current.ProcessId -eq $HubProcessId) {
            return $control
        }
        Start-Sleep -Milliseconds 100
    }
    throw "Could not find enabled Hub control $name"
}
$settings = Find-EnabledControl 'SettingsButton'
$settings.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
$login = Find-EnabledControl 'LoginToggle'
$toggle = $login.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
function Assert-LoginState([string]$state, $expected) {
    for ($i = 0; $i -lt 50; $i++) {
        if ($login.Current.IsEnabled -and $toggle.Current.ToggleState.ToString() -eq $state -and
            (Read-StartupCommand) -ceq $expected) { return }
        Start-Sleep -Milliseconds 100
    }
    throw "Installed WPF switch and current-user command did not both reach $state"
}
Assert-LoginState 'On' $command
$toggle.Toggle()
Assert-LoginState 'Off' $null
$toggle.Toggle()
Assert-LoginState 'On' $command
'PASS #40 installed WPF Settings LoginToggle and current-user command on/off/on'
