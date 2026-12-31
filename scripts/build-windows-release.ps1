#Requires -Version 7.4
<#
.SYNOPSIS
Build a complete, signed, ready-to-run Windows release ZIP in the local release directory.

.DESCRIPTION
This script only builds locally. It embeds the OSS update feed URL and the public half of the
release signing key, packages a self-contained portable Rewind with FBNeo, and signs the release
index. Upload the same staged release with scripts/publish-windows-oss.ps1.
#>
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version,
    [Parameter(Mandatory)]
    [string]$SdlDirectory,
    [string]$EnvFile = (Join-Path $PSScriptRoot '../oss.env'),
    [string]$SigningKey = (Join-Path $env:LOCALAPPDATA 'RewindRelease/update-signing.pem'),
    [switch]$InitializeSigningKey,
    [switch]$ReuseExisting,
    [string]$UpdateUrl,
    [string]$Bucket,
    [string]$Region,
    [string]$Prefix,
    [string]$CloudUrl,
    [string]$ReleaseDirectory,
    [string]$ReleaseNotes,
    [string]$FbneoCore = (Join-Path $env:LOCALAPPDATA 'RewindDev/fbneo/fbneo_libretro.dll'),
    [string]$Compiler = 'zig;cc;-target;x86_64-windows-gnu',
    [string]$CMake = 'cmake',
    [string]$Ninja = 'ninja',
    [string]$Dotnet = 'dotnet',
    [string]$Vpk = 'vpk'
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
function Resolve-DevTool([string]$Name, [string]$RelativePath) {
    $candidate = Join-Path $env:LOCALAPPDATA (Join-Path 'RewindDev' $RelativePath)
    if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate }
    if (Get-Command $Name -CommandType Application -ErrorAction SilentlyContinue) { return $Name }
    return $Name
}
if ($Compiler -eq 'zig;cc;-target;x86_64-windows-gnu') {
    $localZig = Join-Path $env:LOCALAPPDATA 'RewindDev/zig/ziglang/zig.exe'
    if (Test-Path -LiteralPath $localZig -PathType Leaf) { $Compiler = "$localZig;cc;-target;x86_64-windows-gnu" }
}
if ($CMake -eq 'cmake') { $CMake = Resolve-DevTool 'cmake' 'python/cmake/data/bin/cmake.exe' }
if ($Ninja -eq 'ninja') { $Ninja = Resolve-DevTool 'ninja' 'python/bin/ninja.exe' }
if ($Dotnet -eq 'dotnet') { $Dotnet = Resolve-DevTool 'dotnet' 'dotnet/dotnet.exe' }
if ($Vpk -eq 'vpk') { $Vpk = Resolve-DevTool 'vpk' 'vpk/vpk.exe' }
$settings = @{}
if (Test-Path -LiteralPath $EnvFile -PathType Leaf) {
    foreach ($line in [IO.File]::ReadLines((Resolve-Path -LiteralPath $EnvFile).Path)) {
        if ($line -match '^\s*(?:export\s+)?([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.*?)\s*$') {
            $name, $value = $Matches[1], $Matches[2]
            if ($value -match '^"(.*)"$|^''(.*)''$') {
                $value = $value.Substring(1, $value.Length - 2)
            }
            $settings[$name] = $value
        }
    }
}

function Get-Setting([string]$Name) {
    foreach ($value in @([Environment]::GetEnvironmentVariable($Name, 'Process'), $settings[$Name],
            [Environment]::GetEnvironmentVariable($Name, 'User'))) {
        if (![string]::IsNullOrWhiteSpace($value)) { return $value }
    }
}

$Bucket = $Bucket ? $Bucket : (Get-Setting 'REWIND_OSS_BUCKET')
$Region = $Region ? $Region : (Get-Setting 'REWIND_OSS_REGION')
$Prefix = ($Prefix ? $Prefix : ((Get-Setting 'REWIND_OSS_PREFIX') ?? 'rewind/windows/x64')).Trim('/')
$UpdateUrl = $UpdateUrl ? $UpdateUrl : (Get-Setting 'REWIND_UPDATE_URL')
$CloudUrl = $CloudUrl ? $CloudUrl : ((Get-Setting 'REWIND_CLOUD_BASE_URL') ?? 'https://rewind.kinokoko.online')
if (!$UpdateUrl -and $Bucket -and $Region) {
    $UpdateUrl = "https://$Bucket.oss-$Region.aliyuncs.com/$Prefix/"
}
if (!$UpdateUrl -or $UpdateUrl -notmatch '^https://[a-zA-Z0-9.-]+(?::[0-9]+)?(?:/[a-zA-Z0-9._/-]*)?$') {
    throw 'Provide REWIND_UPDATE_URL or -UpdateUrl as the absolute HTTPS base URL of the OSS update directory.'
}
$feed = [uri]::new($UpdateUrl.TrimEnd('/') + '/')
if (!$CloudUrl -or $CloudUrl -notmatch '^https://[a-zA-Z0-9.-]+(?::[0-9]+)?/?(?:[a-zA-Z0-9._/-]*)?$') {
    throw 'Provide REWIND_CLOUD_BASE_URL (or -CloudUrl) as the absolute HTTPS base URL of the Rewind backend.'
}
if (!$FbneoCore -or !(Test-Path -LiteralPath $FbneoCore -PathType Leaf)) {
    throw 'FBNeo core is missing. Pass -FbneoCore with a Windows x64 fbneo_libretro.dll to build a complete release.'
}
$FbneoCore = (Resolve-Path -LiteralPath $FbneoCore).Path
$coreHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $FbneoCore).Hash
$pc = Join-Path $PSScriptRoot '../pc'
$stage = $ReleaseDirectory ? $ReleaseDirectory : (Join-Path $pc "build/releases/$Version")
$stage = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($stage)
$indexName = 'releases.win-x64.signed.json'
$portableName = 'Rewind-win-x64-Portable.zip'
$rsa = [Security.Cryptography.RSA]::Create(3072)
$hashAlgorithm = [Security.Cryptography.HashAlgorithmName]::SHA256
$signaturePadding = [Security.Cryptography.RSASignaturePadding]::Pss
$mutex = [Threading.Mutex]::new($false, 'Local\RewindWindowsRelease')
$locked = $false

function Assert-StagedRelease {
    $indexFile = Join-Path $stage $indexName
    if (!(Test-Path -LiteralPath $indexFile) -or !(Test-Path -LiteralPath (Join-Path $stage 'update-source.txt'))) {
        throw 'Staged release is incomplete: unsigned or missing update-source.txt.'
    }
    $staged = Get-Content -Raw -LiteralPath $indexFile | ConvertFrom-Json
    $payload = [Convert]::FromBase64String($staged.payload)
    $signature = [Convert]::FromBase64String($staged.signature)
    if ((Get-Content -Raw -LiteralPath (Join-Path $stage 'update-source.txt')) -cne $feed.AbsoluteUri -or
        !$rsa.VerifyData($payload, $signature, $hashAlgorithm, $signaturePadding)) {
        throw 'This release directory was built for another update address or signing key.'
    }
    $release = ([Text.Encoding]::UTF8.GetString($payload) | ConvertFrom-Json).Assets
    if ($release.Count -ne 1 -or $release.PackageId -cne 'Rewind' -or $release.Version -cne $Version -or
        $release.FileName -cne "Rewind-$Version-win-x64-full.nupkg" -or $release.SHA256 -notmatch '^[0-9a-fA-F]{64}$') {
        throw 'Staged release index does not match the requested version.'
    }
    $packageFile = Join-Path $stage $release.FileName
    $packageHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $packageFile).Hash
    if ($packageHash -ne $release.SHA256 -or (Get-Item -LiteralPath $packageFile).Length -ne $release.Size) {
        throw 'Staged update package does not match its signed index.'
    }
    $portable = Join-Path $stage $portableName
    if (!(Test-Path -LiteralPath $portable -PathType Leaf)) { throw 'Staged portable ZIP is missing.' }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($portable)
    try {
        foreach ($required in '.portable', 'Rewind.exe', 'Update.exe', 'current/Rewind.exe',
            'current/rewind_native.dll', 'current/SDL3.dll', 'current/cores/fbneo_libretro.dll') {
            if (!$zip.GetEntry($required)) { throw "Portable ZIP is missing $required." }
        }
        $entry = $zip.GetEntry('current/cores/fbneo_libretro.dll')
        $stream = $entry.Open()
        try {
            $zipCoreHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream))
        } finally {
            $stream.Dispose()
        }
        if ($entry.Length -ne (Get-Item -LiteralPath $FbneoCore).Length -or $zipCoreHash -ne $coreHash) {
            throw 'Portable ZIP contains a different FBNeo core.'
        }
    } finally {
        $zip.Dispose()
    }
    return [pscustomobject]@{
        Portable = $portable
        PortableSHA256 = (Get-FileHash -Algorithm SHA256 -LiteralPath $portable).Hash.ToLowerInvariant()
        Package = $packageFile
        PackageSHA256 = $packageHash.ToLowerInvariant()
        Index = $indexFile
        UpdateUrl = $feed.AbsoluteUri
    }
}

try {
    try { $locked = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $locked = $true }
    if (!$locked) { throw 'A Rewind Windows release is already running.' }
    if (!(Test-Path -LiteralPath $SigningKey -PathType Leaf)) {
        if (!$InitializeSigningKey) { throw 'Signing key missing. Use -InitializeSigningKey for the first release.' }
        $fullKeyPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($SigningKey)
        $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($fullKeyPath))
        $keyFile = [IO.File]::Open($fullKeyPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
        try { $keyFile.Write([Text.Encoding]::ASCII.GetBytes($rsa.ExportPkcs8PrivateKeyPem())) } finally { $keyFile.Dispose() }
    }
    $rsa.ImportFromPem([IO.File]::ReadAllText((Resolve-Path -LiteralPath $SigningKey).Path))
    $publicKey = [Convert]::ToBase64String($rsa.ExportSubjectPublicKeyInfo())

    if (Test-Path -LiteralPath $stage) {
        if (!$ReuseExisting) {
            throw "Release directory already exists: $stage. Choose a new Version or pass -ReuseExisting."
        }
        $existing = Assert-StagedRelease
        Write-Output "Reusing verified local release $Version"
        Write-Output "Portable ZIP: $($existing.Portable)"
        Write-Output "SHA-256: $($existing.PortableSHA256)"
        return
    }

    $null = New-Item -ItemType Directory -Path $stage -Force
    $build = @{
        SdlDirectory = $SdlDirectory; Compiler = $Compiler; CMake = $CMake; Ninja = $Ninja; Dotnet = $Dotnet; Vpk = $Vpk
        ReleaseVersion = $Version; ReleaseDirectory = $stage; ReleaseNotes = $ReleaseNotes; FbneoCore = $FbneoCore
        UpdateUrl = $feed.AbsoluteUri; UpdatePublicKey = $publicKey; CloudUrl = $CloudUrl
    }
    & (Join-Path $pc 'build.ps1') @build | Out-Host
    $payload = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath (Join-Path $stage 'releases.win-x64.json')).Path)
    $index = @{
        payload = [Convert]::ToBase64String($payload)
        signature = [Convert]::ToBase64String($rsa.SignData($payload, $hashAlgorithm, $signaturePadding))
    } | ConvertTo-Json -Compress
    Set-Content -LiteralPath (Join-Path $stage $indexName) -Value $index -Encoding utf8NoBOM -NoNewline
    Set-Content -LiteralPath (Join-Path $stage 'update-source.txt') -Value $feed.AbsoluteUri -Encoding utf8NoBOM -NoNewline
    $result = Assert-StagedRelease
    Write-Output "Built signed release $Version for $($result.UpdateUrl)"
    Write-Output "Portable ZIP: $($result.Portable)"
    Write-Output "Portable SHA-256: $($result.PortableSHA256)"
    Write-Output "Update package SHA-256: $($result.PackageSHA256)"
} finally {
    $rsa.Dispose()
    if ($locked) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
