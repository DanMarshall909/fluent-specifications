# Runs a bash script with the given arguments and exits with its exit code.
# The PowerShell scripts in this repository are wrappers that all come through here.
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $ScriptPath,

    [string[]] $ArgumentList = @()
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$onWindows = $env:OS -eq 'Windows_NT'
$candidates = @()

if ($onWindows) {
    # Prefer Git for Windows. The bash.exe in System32 starts WSL, which sees a
    # different file system and toolchain.
    $git = Get-Command git.exe -CommandType Application -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if ($git) {
        $gitParent = Split-Path -Parent (Split-Path -Parent $git.Source)
        $candidates += Join-Path $gitParent 'bin\bash.exe'
        $candidates += Join-Path (Split-Path -Parent $gitParent) 'bin\bash.exe'
    }

    foreach ($installRoot in @($env:ProgramFiles, ${env:ProgramFiles(x86)})) {
        if ($installRoot) {
            $candidates += Join-Path $installRoot 'Git\bin\bash.exe'
        }
    }

    if ($env:LOCALAPPDATA) {
        $candidates += Join-Path $env:LOCALAPPDATA 'Programs\Git\bin\bash.exe'
    }
}

$candidates += @(
    Get-Command bash -CommandType Application -All -ErrorAction SilentlyContinue |
        ForEach-Object { $_.Source } |
        Where-Object { -not $onWindows -or $_ -notmatch '\\(System32|WindowsApps)\\' }
)

$bash = $candidates |
    Where-Object { Test-Path -LiteralPath $_ } |
    Select-Object -First 1

if (-not $bash) {
    $remedy = if ($onWindows) {
        'Install Git for Windows (https://git-scm.com/download/win), which includes Git Bash.'
    }
    else {
        'Install bash with your operating system package manager.'
    }
    [Console]::Error.WriteLine("bash was not found. $remedy")
    exit 1
}

if ($onWindows) {
    $ScriptPath = $ScriptPath.Replace('\', '/')
}

# Keep quotes and spaces intact on the way to bash.
$version = $PSVersionTable.PSVersion
if ($version.Major -gt 7 -or ($version.Major -eq 7 -and $version.Minor -ge 3)) {
    $PSNativeCommandArgumentPassing = 'Standard'
}
else {
    # Windows PowerShell 5.1 and PowerShell below 7.3 do not escape native arguments.
    $ArgumentList = @(
        foreach ($argument in $ArgumentList) {
            $escaped = $argument -replace '(\\*)"', '$1$1\"'
            if ($escaped -match '\s') {
                $escaped = $escaped -replace '(\\+)$', '$1$1'
            }
            if ($escaped.Length -eq 0) {
                $escaped = '""'
            }
            $escaped
        }
    )
}

# Text that bash writes to standard error is not a PowerShell failure.
$ErrorActionPreference = 'Continue'
& $bash $ScriptPath @ArgumentList
exit $LASTEXITCODE
