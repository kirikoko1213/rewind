param(
    [Parameter(Mandatory)]
    [string]$SdlDirectory,
    [string]$Compiler = "zig;cc;-target;x86_64-windows-gnu",
    [string]$CMake = "cmake",
    [string]$Ninja = "ninja",
    [string]$Dotnet = "dotnet",
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$ReleaseVersion,
    [string]$ReleaseDirectory = (Join-Path $PSScriptRoot 'build/releases'),
    [string]$ReleaseNotes,
    [string]$UpdateUrl,
    [string]$UpdatePublicKey,
    [string]$CloudUrl = "",
    [string]$FbneoCore = "",
    [string]$Vpk = "vpk"
)

$ErrorActionPreference = "Stop"
$dotnetCommand = Get-Command $Dotnet -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
if ($dotnetCommand) {
    # vpk is a .NET tool: it must use the same SDK/runtime as the build, not a stale machine-wide DOTNET_ROOT.
    $dotnetRoot = Split-Path -Parent $dotnetCommand.Source
    $env:DOTNET_ROOT = $dotnetRoot
    $env:DOTNET_ROOT_X64 = $dotnetRoot
}
# Keep nested dotnet/MSBuild output ASCII so it is readable in both Windows PowerShell code pages.
$env:DOTNET_CLI_UI_LANGUAGE = 'en'
if (-not $CloudUrl) {
    $CloudUrl = if ($env:REWIND_CLOUD_BASE_URL) { $env:REWIND_CLOUD_BASE_URL } else { 'https://rewind.kinokoko.online' }
}
if ($CloudUrl -notmatch '^https://[a-zA-Z0-9.-]+(?::[0-9]+)?/?(?:[a-zA-Z0-9._/-]*)?$') {
    throw 'CloudUrl must be the absolute HTTPS base URL of the Rewind backend.'
}
if ($UpdateUrl -and $UpdateUrl -notmatch '^https://[a-zA-Z0-9.-]+(?::[0-9]+)?(?:/[a-zA-Z0-9._/-]*)?/$') {
    throw 'UpdateUrl must be an HTTPS directory URL ending in /.'
}
if ([bool]$UpdateUrl -ne [bool]$UpdatePublicKey) {
    throw 'UpdateUrl and UpdatePublicKey must be supplied together.'
}
$sdl = (Resolve-Path -LiteralPath $SdlDirectory).Path
$sdlDll = (Resolve-Path -LiteralPath (Join-Path $sdl "SDL3.dll")).Path
$sdlLicense = (Resolve-Path -LiteralPath (Join-Path $sdl "LICENSE.txt")).Path
$nativeBuild = Join-Path $PSScriptRoot "build/native"
if ($ReleaseVersion) {
    $null = Get-Command $Vpk -ErrorAction Stop
    if ($ReleaseNotes) {
        $ReleaseNotes = (Resolve-Path -LiteralPath $ReleaseNotes).Path
    }
}

$cppArgs = @()
if ($Compiler -match ';cc;') {
    $cppArgs += "-DCMAKE_CXX_COMPILER=$($Compiler -replace ';cc;', ';c++;')"
}
& $CMake -S (Join-Path $PSScriptRoot "native") -B $nativeBuild -G Ninja `
    "-DCMAKE_C_COMPILER=$Compiler" @cppArgs "-DCMAKE_MAKE_PROGRAM=$Ninja" "-DCMAKE_BUILD_TYPE=Release"
if ($LASTEXITCODE -ne 0) { throw "Native configuration failed." }
& $CMake --build $nativeBuild
if ($LASTEXITCODE -ne 0) { throw "Native build failed." }

if ($ReleaseVersion) {
    $buildRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot 'build')).Path
    $publish = Join-Path $buildRoot ('publish-' + [Guid]::NewGuid().ToString('N'))
} else {
    # Keep local executables outside worktrees that may inherit a low integrity label.
    $publish = Join-Path $env:LOCALAPPDATA 'Programs\Rewind'
}

try {
    $versionArgs = @()
    if ($ReleaseVersion) {
        $versionArgs += "-p:Version=$ReleaseVersion"
    }
    & $Dotnet publish (Join-Path $PSScriptRoot "Rewind.Pc.csproj") -c Release --self-contained `
        "-p:RewindNativeDll=$(Join-Path $nativeBuild 'rewind_native.dll')" "-p:RewindSdlDll=$sdlDll" `
        "-p:RewindUpdateUrl=$UpdateUrl" "-p:RewindUpdatePublicKey=$UpdatePublicKey" `
        "-p:RewindCloudUrl=$CloudUrl" @versionArgs -o $publish
    if ($LASTEXITCODE -ne 0) { throw "Desktop publish failed." }

    Copy-Item -LiteralPath $sdlLicense -Destination (Join-Path $publish "SDL3-LICENSE.txt")
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "../native/fceumm/Copying") -Destination (Join-Path $publish "FCEUmm-COPYING.txt")
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "../native/fceumm/Authors") -Destination (Join-Path $publish "FCEUmm-AUTHORS.txt")
    if ($FbneoCore) {
        $corePath = (Resolve-Path -LiteralPath $FbneoCore).Path
        $coreOutput = Join-Path $publish "cores/fbneo_libretro.dll"
        $null = New-Item -ItemType Directory -Path (Split-Path -Parent $coreOutput) -Force
        Copy-Item -LiteralPath $corePath -Destination $coreOutput
    }

    if ($ReleaseVersion) {
        $packArgs = @('pack', '--packId', 'Rewind', '--packVersion', $ReleaseVersion, '--packDir', $publish,
            '--mainExe', 'Rewind.exe', '--runtime', 'win-x64', '--channel', 'win-x64', '--delta', 'None',
            '--icon', (Join-Path $PSScriptRoot 'Rewind.ico'), '--outputDir', $ReleaseDirectory)
        if ($ReleaseNotes) { $packArgs += @('--releaseNotes', $ReleaseNotes) }
        & $Vpk @packArgs
        if ($LASTEXITCODE -ne 0) { throw "Velopack packaging failed." }
        Write-Output (Resolve-Path -LiteralPath $ReleaseDirectory).Path
    } else {
        Write-Output (Join-Path $publish "Rewind.exe")
    }
} finally {
    if ($ReleaseVersion -and (Test-Path -LiteralPath $publish)) {
        $staging = (Resolve-Path -LiteralPath $publish).Path
        if ((Split-Path -Parent $staging) -eq $buildRoot -and (Split-Path -Leaf $staging) -match '^publish-[a-f0-9]{32}$') {
            Remove-Item -LiteralPath $staging -Recurse -Force
        }
    }
}
