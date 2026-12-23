#Requires -Version 7.4
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version,
    [Parameter(Mandatory)]
    [string]$SdlDirectory,
    [string]$EnvFile = (Join-Path $PSScriptRoot '../oss.env'),
    [string]$SigningKey = (Join-Path $env:LOCALAPPDATA 'RewindRelease/update-signing.pem'),
    [switch]$InitializeSigningKey,
    [switch]$StageOnly,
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
    [string]$Compiler = 'zig;cc;-target;x86_64-windows-gnu',
    [string]$CMake = 'cmake',
    [string]$Ninja = 'ninja',
    [string]$Dotnet = 'dotnet',
    [string]$Vpk = 'vpk'
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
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
            if ($null -eq $restore[$name]) {
                Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue
            } else {
                [Environment]::SetEnvironmentVariable($name, $restore[$name], 'Process')
            }
        }
    }
}

function Assert-NewerRelease {
    $previous = Join-Path $stage 'previous.signed.json'
    if (!(Invoke-Oss @('cp', $indexObject, $previous, '--force') -AllowMissing)) { return }
    try {
        $envelope = Get-Content -Raw -LiteralPath $previous | ConvertFrom-Json
        $payload = [Convert]::FromBase64String($envelope.payload)
        $signature = [Convert]::FromBase64String($envelope.signature)
        if (!$rsa.VerifyData($payload, $signature, $hashAlgorithm, $signaturePadding)) {
            throw 'Existing OSS release index was signed with another key.'
        }
        $published = [Text.Encoding]::UTF8.GetString($payload) | ConvertFrom-Json
        if ($published.Assets.Count -ne 1) { throw 'Invalid existing OSS release index.' }
        $publishedVersion = [version]$published.Assets[0].Version
        $localIndex = Join-Path $stage $indexName
        if ([version]$Version -eq $publishedVersion -and (Test-Path -LiteralPath $localIndex) -and
            (Get-FileHash -LiteralPath $localIndex).Hash -eq (Get-FileHash -LiteralPath $previous).Hash) { return }

        if ([version]$Version -le $publishedVersion) {
            throw 'Release version must be greater than the version already published to this prefix.'
        }
    } finally {
        Remove-Item -LiteralPath $previous -Force
    }
}

function Assert-PublicFile([string]$ObjectPath, [string]$ExpectedHash) {
    $timeout = [Threading.CancellationTokenSource]::new([TimeSpan]::FromMinutes(5))
    $uri = [uri]::new($feed, $ObjectPath)
    $response = $null
    try {
        $response = $http.GetAsync($uri, [Net.Http.HttpCompletionOption]::ResponseHeadersRead, $timeout.Token).GetAwaiter().GetResult()
        if (!$response.IsSuccessStatusCode) {
            throw "Anonymous HTTP GET returned $([int]$response.StatusCode) for $ObjectPath."
        }
        $stream = $response.Content.ReadAsStream()
        try {
            $digestBytes = [Security.Cryptography.SHA256]::HashDataAsync($stream, $timeout.Token).AsTask().GetAwaiter().GetResult()
            $actual = [Convert]::ToHexString($digestBytes)
            if ($actual -ne $ExpectedHash) { throw "SHA-256 mismatch for $ObjectPath." }
        } finally {
            $stream.Dispose()
        }
    } finally {
        if ($response) { $response.Dispose() }
        $timeout.Dispose()
    }
}

$Bucket = $Bucket ? $Bucket : (Get-Setting 'REWIND_OSS_BUCKET')
$Region = $Region ? $Region : (Get-Setting 'REWIND_OSS_REGION')
$Prefix = $Prefix ? $Prefix : ((Get-Setting 'REWIND_OSS_PREFIX') ?? 'rewind/windows/x64')
$OssProfile = $OssProfile ? $OssProfile : (Get-Setting 'REWIND_OSS_PROFILE')
$OssEndpoint = $OssEndpoint ? $OssEndpoint : (Get-Setting 'REWIND_OSS_ENDPOINT')
$UpdateUrl = $UpdateUrl ? $UpdateUrl : (Get-Setting 'REWIND_UPDATE_URL')
$CloudUrl = $CloudUrl ? $CloudUrl : (Get-Setting 'REWIND_CLOUD_BASE_URL')
$Prefix = $Prefix.Trim('/')
if ($Prefix -notmatch '^[a-zA-Z0-9_-]+(?:/[a-zA-Z0-9_-]+)*$') { throw 'Invalid OSS object prefix.' }

$ossOptions = @()
if (!$StageOnly) {
    if ($Bucket -notmatch '^[a-z0-9][a-z0-9-]{1,61}[a-z0-9]$' -or $Region -notmatch '^[a-z0-9]+(?:-[a-z0-9]+)+$') {
        throw 'Provide valid REWIND_OSS_BUCKET and REWIND_OSS_REGION values.'
    }
    $null = Get-Command $OssUtil -ErrorAction Stop
    $ossOptions += @('--region', $Region, '--loglevel', 'off', '--skip-verify-cert=false')
    if ($OssProfile) { $ossOptions += @('--profile', $OssProfile) }
    if ($OssEndpoint) {
        if ($OssEndpoint -notmatch '^https://[a-zA-Z0-9.-]+(?::[0-9]+)?/?$') {
            throw 'REWIND_OSS_ENDPOINT must be the HTTPS origin of the OSS upload CNAME.'
        }
        $ossOptions += @('--endpoint', $OssEndpoint, '--addressing-style', 'cname')
    } else {
        $ossOptions += @('--endpoint', "https://oss-$Region.aliyuncs.com")
    }
    if (!$UpdateUrl) { $UpdateUrl = "http://$Bucket.oss-$Region.aliyuncs.com/$Prefix/" }
}
if (!$UpdateUrl -and $StageOnly) { $UpdateUrl = 'http://127.0.0.1:18767/' }
if (!$CloudUrl -or $CloudUrl -notmatch '^https?://[a-zA-Z0-9.-]+(?::[0-9]+)?/?(?:[a-zA-Z0-9._/-]*)?$') {
    throw 'Provide REWIND_CLOUD_BASE_URL (or -CloudUrl) as the absolute HTTP base URL of the Rewind backend.'
}
$feed = $null
if ($UpdateUrl -notmatch '^http://[a-zA-Z0-9.-]+(?::[0-9]+)?(?:/[a-zA-Z0-9._/-]*)?$' -or
    ![uri]::TryCreate($UpdateUrl.TrimEnd('/') + '/', [UriKind]::Absolute, [ref]$feed)) {
    throw 'REWIND_UPDATE_URL must be the absolute HTTP base URL of the update directory.'
}

$pc = Join-Path $PSScriptRoot '../pc'
$stage = $ReleaseDirectory ? $ReleaseDirectory : (Join-Path $pc "build/oss-releases/$Version")
$stage = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($stage)
$indexName = 'releases.win-x64.signed.json'
$target = "oss://$Bucket/$Prefix"
$indexObject = "$target/$indexName"
$rsa = [Security.Cryptography.RSA]::Create(3072)
$hashAlgorithm = [Security.Cryptography.HashAlgorithmName]::SHA256
$signaturePadding = [Security.Cryptography.RSASignaturePadding]::Pss
$mutex = [Threading.Mutex]::new($false, 'Local\RewindWindowsRelease')
$http = $null
$locked = $false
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
    if (!$StageOnly) {
        $null = New-Item -Path $stage -ItemType Directory -Force
        Assert-NewerRelease
    }
    $build = @{
        SdlDirectory = $SdlDirectory; Compiler = $Compiler; CMake = $CMake; Ninja = $Ninja; Dotnet = $Dotnet; Vpk = $Vpk
        ReleaseVersion = $Version; ReleaseDirectory = $stage; ReleaseNotes = $ReleaseNotes
        UpdateUrl = $feed.AbsoluteUri; UpdatePublicKey = $publicKey; CloudUrl = $CloudUrl
    }
    if (!(Test-Path -LiteralPath (Join-Path $stage $indexName))) {
        if (!(Test-Path -LiteralPath (Join-Path $stage 'releases.win-x64.json'))) {
            & (Join-Path $pc 'build.ps1') @build | Out-Host
        } else {
            throw 'Packaging was interrupted before signing. Use a fresh release directory.'
        }
        $payload = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath (Join-Path $stage 'releases.win-x64.json')).Path)
        $index = @{
            payload = [Convert]::ToBase64String($payload)
            signature = [Convert]::ToBase64String($rsa.SignData($payload, $hashAlgorithm, $signaturePadding))
        } | ConvertTo-Json -Compress
        Set-Content -LiteralPath (Join-Path $stage $indexName) -Value $index -Encoding utf8NoBOM -NoNewline
        Set-Content -LiteralPath (Join-Path $stage 'update-source.txt') -Value $feed.AbsoluteUri -Encoding utf8NoBOM -NoNewline
    }
    $indexFile = Join-Path $stage $indexName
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
        throw 'Staged package does not match its signed index.'
    }
    $objectPath = "packages/$($packageHash.ToLowerInvariant())/$($release.FileName)"
    if ($StageOnly) {
        $served = Join-Path $stage $objectPath
        $null = New-Item -ItemType Directory -Path (Split-Path -Parent $served) -Force
        Copy-Item -LiteralPath $packageFile -Destination $served
        Write-Output "Staged $Version at $((Resolve-Path -LiteralPath $stage).Path)"
        return
    }

    $handler = [Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $false
    $http = [Net.Http.HttpClient]::new($handler)
    $http.Timeout = [TimeSpan]::FromMinutes(5)
    $http.DefaultRequestHeaders.CacheControl = [Net.Http.Headers.CacheControlHeaderValue]::new()
    $http.DefaultRequestHeaders.CacheControl.NoCache = $true

    $objectAccess = @()
    if (!$InheritObjectAccess) { $objectAccess = @('--acl', 'public-read') }
    $null = Invoke-Oss (@('cp', $packageFile, "$target/$objectPath", '--force',
        '--content-type', 'application/octet-stream', '--cache-control', 'public,max-age=31536000,immutable') + $objectAccess)
    Assert-PublicFile $objectPath $packageHash
    Assert-NewerRelease
    $null = Invoke-Oss (@('cp', $indexFile, $indexObject, '--force',
        '--content-type', 'application/json', '--cache-control', 'no-store') + $objectAccess)
    Assert-PublicFile $indexName (Get-FileHash -Algorithm SHA256 -LiteralPath $indexFile).Hash
    Write-Output "Published Rewind $Version to $($feed.AbsoluteUri)"
    Write-Output "Verified public package SHA-256 $packageHash"
} finally {
    if ($http) { $http.Dispose() }
    $rsa.Dispose()
    if ($locked) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
