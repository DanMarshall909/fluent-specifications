# Wrapper for Assert-NextPackageVersion.sh, which holds the logic.
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateNotNullOrEmpty()]
    [string] $PackageId,

    [Parameter(Mandatory)]
    [ValidateNotNullOrEmpty()]
    [string] $CandidateVersion,

    [ValidateNotNullOrEmpty()]
    [string] $FirstStableVersion,

    [string] $PublishedVersionsJson,

    [ValidateNotNullOrEmpty()]
    [string] $PackageIndexUri
)

$arguments = @('--package-id', $PackageId, '--candidate-version', $CandidateVersion)
if ($PSBoundParameters.ContainsKey('FirstStableVersion')) {
    $arguments += '--first-stable-version', $FirstStableVersion
}
if ($PSBoundParameters.ContainsKey('PublishedVersionsJson')) {
    # JSON travels in the environment so that its quotes survive every PowerShell version.
    $env:FSPEC_PUBLISHED_VERSIONS_JSON = $PublishedVersionsJson
    $arguments += '--published-versions-json-env', 'FSPEC_PUBLISHED_VERSIONS_JSON'
}
if ($PSBoundParameters.ContainsKey('PackageIndexUri')) {
    $arguments += '--package-index-uri', $PackageIndexUri
}

& (Join-Path $PSScriptRoot 'Invoke-BashScript.ps1') `
    -ScriptPath (Join-Path $PSScriptRoot 'Assert-NextPackageVersion.sh') `
    -ArgumentList $arguments
exit $LASTEXITCODE
