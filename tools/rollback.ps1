#requires -Version 7.0
[CmdletBinding(SupportsShouldProcess, DefaultParameterSetName='Restore')]
param(
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$Game,
    [Parameter(ParameterSetName='Restore')][ValidateNotNullOrEmpty()][string]$Backup,
    [Parameter(Mandatory,ParameterSetName='Remove')][switch]$Uninstall
)
$ErrorActionPreference = 'Stop'
# Use the installer's single path policy and transaction. Forward -WhatIf and -Confirm.
if ($PSCmdlet.ParameterSetName -eq 'Remove') {
    & "$PSScriptRoot/install.ps1" @PSBoundParameters
} else {
    & "$PSScriptRoot/install.ps1" -Restore @PSBoundParameters
}
