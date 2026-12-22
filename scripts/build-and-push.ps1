$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

$usage = 'Usage: .\scripts\build-and-push.ps1 [--push|--load]'
$mode = '--push'
if ($args.Count -gt 0) {
    $mode = $args[0]
}
if ($mode -ceq '--help' -or $mode -ceq '-h') {
    Write-Output $usage
    Write-Output 'Builds in WSL Ubuntu and pushes to ACR by default. Use --load to load into WSL Docker.'
    exit 0
}
if ($args.Count -gt 1 -or $mode -cnotin @('--push', '--load')) {
    [Console]::Error.WriteLine($usage)
    exit 2
}

if ($mode -eq '--push' -and ([bool]$env:ACR_USERNAME -ne [bool]$env:ACR_PASSWORD)) {
    [Console]::Error.WriteLine('Set both ACR_USERNAME and ACR_PASSWORD, or use an existing Docker login.')
    exit 2
}

$wsl = Get-Command wsl.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $wsl) {
    [Console]::Error.WriteLine('wsl.exe was not found. This script uses Docker Engine in WSL Ubuntu.')
    exit 1
}

$originalWslEnv = $env:WSLENV
$managed = @('REWIND_IMAGE', 'ACR_USERNAME', 'ACR_PASSWORD')
$entries = @($originalWslEnv -split ':' | Where-Object { $_ -and ($_ -split '/', 2)[0] -notin $managed })
if ($env:REWIND_IMAGE) {
    $entries += 'REWIND_IMAGE/u'
}
if ($mode -eq '--push' -and $env:ACR_USERNAME) {
    $entries += 'ACR_USERNAME/u', 'ACR_PASSWORD/u'
}

try {
    $env:WSLENV = $entries -join ':'
    & $wsl.Source --distribution Ubuntu --user root --cd $PSScriptRoot --exec python3 ./build-and-push-wsl.py $mode
    $result = $LASTEXITCODE
}
finally {
    $env:WSLENV = $originalWslEnv
}
exit $result
