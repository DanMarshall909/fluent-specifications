# Wrapper for publish.sh, which holds the logic.
& (Join-Path $PSScriptRoot 'eng/Invoke-BashScript.ps1') `
    -ScriptPath (Join-Path $PSScriptRoot 'publish.sh')
exit $LASTEXITCODE
