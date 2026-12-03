# Adds a folder to, or removes it from, the user PATH. The installer runs this; the uninstaller removes the entry again.
# It reads and writes the raw registry value, so entries such as %USERPROFILE%\bin stay unexpanded.
param(
    [Parameter(Mandatory)][ValidateSet('Add', 'Remove')][string]$Action,
    [Parameter(Mandatory)][string]$Folder
)
$ErrorActionPreference = 'Stop'
$key = Get-Item -LiteralPath 'HKCU:\Environment'
$current = $key.GetValue('Path', '', 'DoNotExpandEnvironmentNames')
$kind = if ($null -eq $key.GetValue('Path')) { 'ExpandString' } else { $key.GetValueKind('Path') }
$target = $Folder.TrimEnd('\')
$entries = @($current -split ';' | Where-Object { $_ -and $_.TrimEnd('\') -ine $target })
if ($Action -eq 'Add') { $entries += $target }
$updated = $entries -join ';'
if ($updated -ne $current) {
    Set-ItemProperty -LiteralPath 'HKCU:\Environment' -Name 'Path' -Value $updated -Type $kind
}
