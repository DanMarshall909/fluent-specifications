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
    [string] $PackageIndexUri,

    [switch] $ResumePartialRelease
)

$arguments = @('--package-id', $PackageId, '--candidate-version', $CandidateVersion)
if ($PSBoundParameters.ContainsKey('FirstStableVersion')) {
    $arguments += '--first-stable-version', $FirstStableVersion
}
if ($PSBoundParameters.ContainsKey('PublishedVersionsJson')) {
    # JSON travels in the environment so that its quotes survive every PowerShell version.
    $arguments += '--published-versions-json-env', 'FSPEC_PUBLISHED_VERSIONS_JSON'
}
if ($PSBoundParameters.ContainsKey('PackageIndexUri')) {
    $arguments += '--package-index-uri', $PackageIndexUri
}
if ($ResumePartialRelease) {
    $arguments += '--resume-partial-release'
}

# The environment belongs to the whole PowerShell session, so put it back afterwards.
# Assigning a null value removes the variable.
$previousVersions = $env:FSPEC_PUBLISHED_VERSIONS_JSON
try {
    if ($PSBoundParameters.ContainsKey('PublishedVersionsJson')) {
        $env:FSPEC_PUBLISHED_VERSIONS_JSON = $PublishedVersionsJson
    }

    & (Join-Path $PSScriptRoot 'Invoke-BashScript.ps1') `
        -ScriptPath (Join-Path $PSScriptRoot 'Assert-NextPackageVersion.sh') `
        -ArgumentList $arguments
}
finally {
    $env:FSPEC_PUBLISHED_VERSIONS_JSON = $previousVersions
}
exit $LASTEXITCODE
