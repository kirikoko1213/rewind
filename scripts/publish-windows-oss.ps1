#Requires -Version 7.4
<#
.SYNOPSIS
Build (or reuse) a signed Windows release with build-windows-release.ps1, publish it to OSS,
and make the signed direct-HTTPS update feed available.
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
    [switch]$InheritObjectAccess,
    [string]$UpdateUrl,
    [string]$Bucket,
    [string]$Region,
    [string]$Prefix,
    [string]$OssEndpoint,
    [string]$OssProfile,
    [string]$OssUtil = 'ossutil',
    [string]$ReleaseDirectory,
    [string]$ReleaseNotes,
    [string]$CloudUrl,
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
            if ($value -match '^"(.*)"$|^''(.*)''$') { $value = $value.Substring(1, $value.Length - 2) }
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
$OssProfile = $OssProfile ? $OssProfile : (Get-Setting 'REWIND_OSS_PROFILE')
$OssEndpoint = $OssEndpoint ? $OssEndpoint : (Get-Setting 'REWIND_OSS_ENDPOINT')
$UpdateUrl = $UpdateUrl ? $UpdateUrl : (Get-Setting 'REWIND_UPDATE_URL')
$CloudUrl = $CloudUrl ? $CloudUrl : ((Get-Setting 'REWIND_CLOUD_BASE_URL') ?? 'https://rewind.kinokoko.online')
if ($Bucket -notmatch '^[a-z0-9][a-z0-9-]{1,61}[a-z0-9]$' -or $Region -notmatch '^[a-z0-9]+(?:-[a-z0-9]+)+$') {
    throw 'Provide valid REWIND_OSS_BUCKET and REWIND_OSS_REGION values.'
}
if ($Prefix -notmatch '^[a-zA-Z0-9_-]+(?:/[a-zA-Z0-9_-]+)*$') { throw 'Invalid OSS object prefix.' }
if (!$UpdateUrl) { $UpdateUrl = "https://$Bucket.oss-$Region.aliyuncs.com/$Prefix/" }
if ($UpdateUrl -notmatch '^https://[a-zA-Z0-9.-]+(?::[0-9]+)?(?:/[a-zA-Z0-9._/-]*)?$') {
    throw 'REWIND_UPDATE_URL must be the absolute direct HTTPS base URL of the OSS update directory.'
}
$feed = [uri]::new($UpdateUrl.TrimEnd('/') + '/')
if (!$CloudUrl -or $CloudUrl -notmatch '^https://[a-zA-Z0-9.-]+(?::[0-9]+)?/?(?:[a-zA-Z0-9._/-]*)?$') {
    throw 'Provide REWIND_CLOUD_BASE_URL (or -CloudUrl) as the absolute HTTPS base URL of the Rewind backend.'
}
$resolvedOss = Get-Command $OssUtil -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
if (!$resolvedOss) {
    $localOss = Join-Path $env:LOCALAPPDATA 'RewindDev/ossutil/ossutil-2.4.1-windows-amd64/ossutil.exe'
    if (Test-Path -LiteralPath $localOss -PathType Leaf) { $OssUtil = $localOss }
    else { throw 'ossutil 2.x was not found. Add it to PATH or pass -OssUtil.' }
}
$stage = $ReleaseDirectory ? $ReleaseDirectory : (Join-Path $PSScriptRoot "../pc/build/releases/$Version")
$stage = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($stage)
$indexName = 'releases.win-x64.signed.json'
$portableName = 'Rewind-win-x64-Portable.zip'
$target = "oss://$Bucket/$Prefix"
$indexObject = "$target/$indexName"
$ossOptions = @('--region', $Region, '--loglevel', 'off', '--skip-verify-cert=false')
if ($OssProfile) { $ossOptions += @('--profile', $OssProfile) }
if ($OssEndpoint) {
    if ($OssEndpoint -notmatch '^https://[a-zA-Z0-9.-]+(?::[0-9]+)?/?$') {
        throw 'REWIND_OSS_ENDPOINT must be the HTTPS origin of the OSS upload CNAME.'
    }
    $ossOptions += @('--endpoint', $OssEndpoint, '--addressing-style', 'cname')
} else {
    $ossOptions += @('--endpoint', "https://oss-$Region.aliyuncs.com")
}

function Invoke-Oss([string[]]$Command, [switch]$AllowMissing) {
    $restore = @{}
    try {
        foreach ($name in 'OSS_ACCESS_KEY_ID', 'OSS_ACCESS_KEY_SECRET', 'OSS_SESSION_TOKEN') {
            $restore[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
            [Environment]::SetEnvironmentVariable($name, (Get-Setting $name), 'Process')
        }
        $result = (& $OssUtil @Command @ossOptions 2>&1) -join "`n"
        if ($LASTEXITCODE -eq 0) { return $true }
        if ($AllowMissing -and $result -match '(?i)NoSuchKey') { return $false }
        $reason = [regex]::Match($result, '(?i)\b(PublicEndpointForbidden|AccessDenied|InvalidAccessKeyId|SignatureDoesNotMatch|NoSuchBucket|AccessForbidden|InvalidBucketName|InvalidSecurityToken|NoSuchKey)\b').Value
        if ($result -match '0016-00000901|BlockPublicAccess') { $reason = 'Bucket Block Public Access prevents public reads.' }
        if (!$reason) {
            foreach ($name in $restore.Keys) {
                $secret = [Environment]::GetEnvironmentVariable($name, 'Process')
                if ($secret) { $result = $result.Replace($secret, '[redacted]') }
            }
            $reason = [regex]::Match($result, '(?im)^\s*(?:error|message):\s*([^\r\n]+)').Groups[1].Value
        }
        throw "OSS $($Command[0]) failed (exit $LASTEXITCODE). $reason"
    } finally {
        foreach ($name in $restore.Keys) {
            if ($null -eq $restore[$name]) { Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue }
            else { [Environment]::SetEnvironmentVariable($name, $restore[$name], 'Process') }
        }
    }
}

function Assert-PublicFile([string]$ObjectPath, [string]$ExpectedHash) {
    $timeout = [Threading.CancellationTokenSource]::new([TimeSpan]::FromMinutes(5))
    $uri = [uri]::new($feed, $ObjectPath)
    $response = $null
    try {
        $response = $http.GetAsync($uri, [Net.Http.HttpCompletionOption]::ResponseHeadersRead, $timeout.Token).GetAwaiter().GetResult()
        if (!$response.IsSuccessStatusCode) {
            throw "Anonymous HTTPS GET returned $([int]$response.StatusCode) for $ObjectPath."
        }
        $stream = $response.Content.ReadAsStream()
        try {
            $digestBytes = [Security.Cryptography.SHA256]::HashDataAsync($stream, $timeout.Token).AsTask().GetAwaiter().GetResult()
            $actual = [Convert]::ToHexString($digestBytes)
            if (!$actual.Equals($ExpectedHash, [StringComparison]::OrdinalIgnoreCase)) {
                throw "SHA-256 mismatch for $ObjectPath."
            }
        } finally { $stream.Dispose() }
    } finally {
        if ($response) { $response.Dispose() }
        $timeout.Dispose()
    }
}

$http = $null
$mutex = [Threading.Mutex]::new($false, 'Local\RewindWindowsOssPublish')
$locked = $false
try {
    try { $locked = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $locked = $true }
    if (!$locked) { throw 'A Rewind Windows OSS publish is already running.' }

    $buildArgs = @{
        Version = $Version; SdlDirectory = $SdlDirectory; EnvFile = $EnvFile; SigningKey = $SigningKey
        ReuseExisting = $true; UpdateUrl = $feed.AbsoluteUri; Bucket = $Bucket; Region = $Region; Prefix = $Prefix
        CloudUrl = $CloudUrl; ReleaseDirectory = $stage; ReleaseNotes = $ReleaseNotes; FbneoCore = $FbneoCore
        Compiler = $Compiler; CMake = $CMake; Ninja = $Ninja; Dotnet = $Dotnet; Vpk = $Vpk
    }
    if ($InitializeSigningKey) { $buildArgs.InitializeSigningKey = $true }
    & (Join-Path $PSScriptRoot 'build-windows-release.ps1') @buildArgs | Out-Host

    # The build script verified the signed index, package hashes, and bundled FBNeo core.
    $indexFile = Join-Path $stage $indexName
    $portableFile = Join-Path $stage $portableName
    $staged = Get-Content -Raw -LiteralPath $indexFile | ConvertFrom-Json
    $payload = [Convert]::FromBase64String($staged.payload)
    $signed = ([Text.Encoding]::UTF8.GetString($payload) | ConvertFrom-Json)
    $release = $signed.Assets | Select-Object -First 1
    if ($release.Version -cne $Version -or $release.Type -cne 'Full' -or
        $release.FileName -cne "Rewind-$Version-win-x64-full.nupkg" -or $release.SHA256 -notmatch '^[0-9a-fA-F]{64}$') {
        throw 'Staged signed feed is invalid.'
    }
    $packageFile = Join-Path $stage $release.FileName
    $packageHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $packageFile).Hash
    $portableHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $portableFile).Hash
    if ($packageHash -ne $release.SHA256 -or (Get-Item -LiteralPath $packageFile).Length -ne $release.Size) {
        throw 'Staged update package does not match the signed feed.'
    }
    $objectPath = "packages/$($packageHash.ToLowerInvariant())/$($release.FileName)"

    $rsa = [Security.Cryptography.RSA]::Create()
    try {
        $rsa.ImportFromPem([IO.File]::ReadAllText((Resolve-Path -LiteralPath $SigningKey).Path))
        $previous = Join-Path $stage 'previous.signed.json'
        if (Invoke-Oss @('cp', $indexObject, $previous, '--force') -AllowMissing) {
            try {
                $oldEnvelope = Get-Content -Raw -LiteralPath $previous | ConvertFrom-Json
                $oldPayload = [Convert]::FromBase64String($oldEnvelope.payload)
                $oldSignature = [Convert]::FromBase64String($oldEnvelope.signature)
                if (!$rsa.VerifyData($oldPayload, $oldSignature, [Security.Cryptography.HashAlgorithmName]::SHA256,
                        [Security.Cryptography.RSASignaturePadding]::Pss)) {
                    throw 'Existing OSS release index was signed with another key.'
                }
                $oldAssets = ([Text.Encoding]::UTF8.GetString($oldPayload) | ConvertFrom-Json).Assets
                if ($oldAssets.Count -ne 1) { throw 'Invalid existing OSS release index.' }
                $publishedVersion = [version]$oldAssets[0].Version
                if ([version]$Version -eq $publishedVersion) {
                    if ((Get-FileHash -LiteralPath $indexFile).Hash -eq (Get-FileHash -LiteralPath $previous).Hash) {
                        Write-Output "Rewind $Version is already published at $($feed.AbsoluteUri); uploaded objects will be refreshed."
                    } else {
                        throw 'Release version must be greater than the version already published to this prefix.'
                    }
                } elseif ([version]$Version -lt $publishedVersion) {
                    throw 'Release version must be greater than the version already published to this prefix.'
                }
            } finally { Remove-Item -LiteralPath $previous -Force }
        }
    } finally { $rsa.Dispose() }

    $handler = [Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $false
    $http = [Net.Http.HttpClient]::new($handler)
    $http.Timeout = [TimeSpan]::FromMinutes(5)
    $http.DefaultRequestHeaders.CacheControl = [Net.Http.Headers.CacheControlHeaderValue]::new()
    $http.DefaultRequestHeaders.CacheControl.NoCache = $true

    $objectAccess = @()
    if (!$InheritObjectAccess) { $objectAccess = @('--acl', 'public-read') }

    # Immutable update first, then the downloadable release ZIP, then the signed feed last (atomic switch).
    $null = Invoke-Oss (@('cp', $packageFile, "$target/$objectPath", '--force',
        '--content-type', 'application/octet-stream', '--cache-control', 'public,max-age=31536000,immutable') + $objectAccess)
    Assert-PublicFile $objectPath $packageHash
    $null = Invoke-Oss (@('cp', $portableFile, "$target/$portableName", '--force',
        '--content-type', 'application/zip', '--cache-control', 'no-store') + $objectAccess)
    Assert-PublicFile $portableName $portableHash
    $null = Invoke-Oss (@('cp', $indexFile, $indexObject, '--force',
        '--content-type', 'application/json', '--cache-control', 'no-store') + $objectAccess)
    Assert-PublicFile $indexName (Get-FileHash -Algorithm SHA256 -LiteralPath $indexFile).Hash
    Write-Output "Published Rewind $Version to $($feed.AbsoluteUri)"
    Write-Output "Portable ZIP: $($feed.AbsoluteUri)$portableName"
    Write-Output "Signed feed: $($feed.AbsoluteUri)$indexName"
    Write-Output "Verified public update package SHA-256 $packageHash"
    Write-Output "Verified public portable ZIP SHA-256 $portableHash"
} finally {
    if ($http) { $http.Dispose() }
    if ($locked) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
