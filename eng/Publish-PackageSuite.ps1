# Wrapper for Publish-PackageSuite.sh, which holds the logic.
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateNotNullOrEmpty()]
    [string] $Version,

    [ValidateNotNullOrEmpty()]
    [string] $PackagesPath,

    [ValidateNotNullOrEmpty()]
    [string] $Source,

    [ValidateNotNullOrEmpty()]
    [string] $PackageBaseUri
)

$arguments = @('--version', $Version)
if ($PSBoundParameters.ContainsKey('PackagesPath')) {
    $arguments += '--packages-path', $PackagesPath
}
if ($PSBoundParameters.ContainsKey('Source')) {
    $arguments += '--source', $Source
}
if ($PSBoundParameters.ContainsKey('PackageBaseUri')) {
    $arguments += '--package-base-uri', $PackageBaseUri
}

& (Join-Path $PSScriptRoot 'Invoke-BashScript.ps1') `
    -ScriptPath (Join-Path $PSScriptRoot 'Publish-PackageSuite.sh') `
    -ArgumentList $arguments
exit $LASTEXITCODE
