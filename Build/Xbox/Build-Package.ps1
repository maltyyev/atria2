$ErrorActionPreference = 'Stop'

$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$artifactRoot = Join-Path $projectRoot 'artifacts/xbox'
$publishRoot = Join-Path $artifactRoot 'publish'
$manifestSource = Join-Path $projectRoot 'Src/Hosts/Xbox/Package.appxmanifest'
[version]$version = ([xml](Get-Content -LiteralPath $manifestSource -Raw)).Package.Identity.Version
$buildLabel = "$($version.ToString(3))-xbox.$($version.Revision)"
$packageRoot = Join-Path $artifactRoot "package-root-$version"
$packagePath = Join-Path $artifactRoot "AtriaXboxProbe_${version}_x64.appx"
$symbolsRoot = Join-Path $artifactRoot "symbols-$version"
$iconGenerator = Join-Path $PSScriptRoot 'generate_icons.py'
$sdkBin = Join-Path ([Environment]::GetEnvironmentVariable('ProgramFiles(x86)')) 'Windows Kits/10/bin/10.0.26100.0/x64'
$makeAppx = Join-Path $sdkBin 'makeappx.exe'
$signTool = Join-Path $sdkBin 'signtool.exe'

$env:DOTNET_CLI_HOME = Join-Path $projectRoot '.dotnet-home'
$env:NUGET_PACKAGES = Join-Path $projectRoot '.packages'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

function Get-ListedAssetPaths([xml]$Inventory, [string]$ItemName, [string]$AssetsRoot) {
    $node = $Inventory.SelectSingleNode("/Project/ItemGroup/$ItemName")
    if ($null -eq $node) { throw "Asset inventory is missing $ItemName." }
    $prefix = $AssetsRoot.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    foreach ($entry in ([string]$node.Include).Split(';', [StringSplitOptions]::RemoveEmptyEntries)) {
        $expanded = $entry.Trim().Replace('$(MSBuildThisFileDirectory)', $prefix)
        $source = [IO.Path]::GetFullPath($expanded)
        if (!(Test-Path -LiteralPath $source -PathType Leaf)) { throw "Listed asset is missing: $source" }
        $source
    }
}

function Assert-OwnedPath([string]$Path, [string]$Root) {
    $resolvedPath = [IO.Path]::GetFullPath($Path)
    $resolvedRoot = [IO.Path]::GetFullPath($Root).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    if (!$resolvedPath.StartsWith($resolvedRoot, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to replace a path outside the owned build folder: $resolvedPath"
    }
    $resolvedPath
}

function Get-ContainedRelativePath([string]$Root, [string]$Path) {
    $prefix = [IO.Path]::GetFullPath($Root).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    $absolute = [IO.Path]::GetFullPath($Path)
    if (!$absolute.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Asset path escaped its source root: $absolute"
    }
    $absolute.Substring($prefix.Length).Replace('\', '/')
}

function Quote-WindowsArgument([string]$Argument) {
    '"' + $Argument.Replace('"', '\"') + '"'
}

function Copy-VerifiedAsset([string]$Source, [string]$AssetsRoot, [string]$DestinationRoot) {
    $relative = Get-ContainedRelativePath $AssetsRoot $Source
    $destination = Join-Path $DestinationRoot ($relative.Replace('/', [IO.Path]::DirectorySeparatorChar))
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $destination) | Out-Null
    Copy-Item -LiteralPath $Source -Destination $destination -Force
    if ((Get-FileHash -LiteralPath $Source -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash) {
        throw "Asset copy hash mismatch: $relative"
    }
    "Assets/$relative"
}

function Convert-Movie([string]$Source, [string]$CacheRoot, [string]$Ffmpeg) {
    $stem = [IO.Path]::GetFileNameWithoutExtension($Source).ToLowerInvariant()
    $hash = (Get-FileHash -LiteralPath $Source -Algorithm SHA256).Hash
    $destination = Join-Path $CacheRoot "$stem.mp4"
    $stamp = Join-Path $CacheRoot "$stem.source-sha256"
    $needsConversion = !(Test-Path -LiteralPath $destination -PathType Leaf) -or !(Test-Path -LiteralPath $stamp -PathType Leaf)
    if (!$needsConversion) { $needsConversion = [IO.File]::ReadAllText($stamp).Trim() -ne $hash }
    if ($needsConversion) {
        $temporary = Join-Path $CacheRoot "$stem.tmp.mp4"
        $arguments = @('-hide_banner', '-loglevel', 'error', '-nostdin', '-y', '-i', $Source,
            '-map', '0:v:0', '-map', '0:a:0?', '-c:v', 'h264_mf', '-b:v', '4000k', '-pix_fmt', 'yuv420p',
            '-c:a', 'aac', '-b:a', '192k', '-movflags', '+faststart', $temporary) |
            ForEach-Object { Quote-WindowsArgument $_ }
        $process = Start-Process -FilePath $Ffmpeg -ArgumentList $arguments -WorkingDirectory (Split-Path -Parent $Ffmpeg) -WindowStyle Hidden -PassThru -Wait
        if ($process.ExitCode -ne 0 -or !(Test-Path -LiteralPath $temporary -PathType Leaf)) {
            throw "Xbox movie conversion failed for $Source (ffmpeg exit $($process.ExitCode))."
        }
        Move-Item -LiteralPath $temporary -Destination $destination -Force
        [IO.File]::WriteAllText($stamp, $hash, [Text.Encoding]::ASCII)
    }
    $destination
}

Push-Location $projectRoot
try {
    New-Item -ItemType Directory -Force -Path $artifactRoot | Out-Null
    & dotnet publish 'Src/Hosts/Xbox/Atria.Xbox.csproj' -c Release -r win-x64 --no-restore -m:1 -nr:false -o $publishRoot
    if ($LASTEXITCODE -ne 0) { throw "Xbox NativeAOT publish failed with exit code $LASTEXITCODE." }

    $exe = Join-Path $publishRoot 'Atria.Xbox.exe'
    if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw "NativeAOT output is missing: $exe" }

    $resolvedSymbolsRoot = Assert-OwnedPath $symbolsRoot $artifactRoot
    New-Item -ItemType Directory -Force -Path $resolvedSymbolsRoot | Out-Null
    foreach ($symbolFile in @('Atria.Xbox.exe', 'Atria.Xbox.pdb', 'Atria.Core.pdb', 'Atria.Platforms.Xbox.pdb')) {
        $sourceSymbol = Join-Path $publishRoot $symbolFile
        if (!(Test-Path -LiteralPath $sourceSymbol -PathType Leaf)) { throw "NativeAOT symbol output is missing: $sourceSymbol" }
        Copy-Item -LiteralPath $sourceSymbol -Destination (Join-Path $resolvedSymbolsRoot $symbolFile) -Force
    }

    $assetStage = Join-Path $publishRoot 'Assets'
    if (!(Test-Path -LiteralPath $assetStage)) { New-Item -ItemType Directory -Force -Path $assetStage | Out-Null }
    $resolvedAssetStage = Assert-OwnedPath $assetStage $publishRoot
    Get-ChildItem -LiteralPath $assetStage -Force | Remove-Item -Recurse -Force

    [xml]$inventory = Get-Content -LiteralPath (Join-Path $projectRoot 'Assets/PackageResources.props') -Raw
    $assetsSource = Join-Path $projectRoot 'Assets'
    $expectedFiles = [Collections.Generic.List[string]]::new()
    $gameFiles = @(Get-ListedAssetPaths $inventory 'GameResource' $assetsSource)
    $musicFiles = @(Get-ListedAssetPaths $inventory 'MusicResource' $assetsSource)
    foreach ($category in @('Game', 'Music')) {
        $listed = if ($category -eq 'Game') { $gameFiles } else { $musicFiles }
        $actual = @(Get-ChildItem -LiteralPath (Join-Path $assetsSource $category) -File -Recurse | ForEach-Object { $_.FullName })
        $listedRelative = @($listed | ForEach-Object { Get-ContainedRelativePath $assetsSource $_ } | Sort-Object)
        $actualRelative = @($actual | ForEach-Object { Get-ContainedRelativePath $assetsSource $_ } | Sort-Object)
        if (($listedRelative -join "`n") -cne ($actualRelative -join "`n")) {
            throw "$category assets differ from PackageResources.props; listed=$($listedRelative.Count), actual=$($actualRelative.Count)."
        }
        foreach ($source in $listed) { $expectedFiles.Add((Copy-VerifiedAsset $source $assetsSource $assetStage)) }
    }

    foreach ($category in @('Interface', 'Localization')) {
        $extensions = if ($category -eq 'Interface') { @('.bmp', '.spr', '.json') } else { @('.json') }
        $sourceFiles = @(Get-ChildItem -LiteralPath (Join-Path $assetsSource $category) -File -Recurse |
            Where-Object { $extensions -contains $_.Extension.ToLowerInvariant() } | ForEach-Object { $_.FullName })
        if ($sourceFiles.Count -eq 0) { throw "The package inventory has no $category resources." }
        foreach ($source in $sourceFiles) { $expectedFiles.Add((Copy-VerifiedAsset $source $assetsSource $assetStage)) }
    }

    $ffmpeg = Join-Path $projectRoot 'third_party/ffmpeg/ffmpeg-n9.0.2-33-g4cf298e66a-win64-lgpl-shared-9.0/bin/ffmpeg.exe'
    if (!(Test-Path -LiteralPath $ffmpeg -PathType Leaf)) { throw "Xbox movie conversion needs the workspace FFmpeg tool: $ffmpeg" }
    & python (Join-Path $projectRoot 'Build/Artwork/fit_scenes.py') (Join-Path $assetStage 'Interface/Artwork') $ffmpeg 1440
    if ($LASTEXITCODE) { throw 'Could not fit Xbox artwork to the frame buffer.' }
    $movieCache = Join-Path $artifactRoot 'movie-cache'
    New-Item -ItemType Directory -Force -Path $movieCache | Out-Null
    $movieStage = Join-Path $assetStage 'Movies'
    foreach ($movieSource in ($gameFiles | Where-Object { [IO.Path]::GetExtension($_).ToLowerInvariant() -eq '.jad' })) {
        $converted = Convert-Movie $movieSource $movieCache $ffmpeg
        $destination = Join-Path $movieStage ([IO.Path]::GetFileName($converted))
        New-Item -ItemType Directory -Force -Path $movieStage | Out-Null
        Copy-Item -LiteralPath $converted -Destination $destination -Force
        $expectedFiles.Add('Assets/Movies/' + [IO.Path]::GetFileName($converted))
    }
    if ($expectedFiles.Count -eq 0) { throw 'No runtime assets were staged.' }

    $smokeToken = [guid]::NewGuid().ToString('N')
    $smokeReport = Join-Path $publishRoot "native-smoke-$smokeToken.txt"
    $null = Assert-OwnedPath $smokeReport $publishRoot
    $smokeProcess = Start-Process -FilePath $exe -ArgumentList @('--self-test', $smokeToken) -WorkingDirectory $publishRoot -WindowStyle Hidden -PassThru -Wait
    $smokeExitCode = $smokeProcess.ExitCode
    $smokeText = if (Test-Path -LiteralPath $smokeReport -PathType Leaf) { Get-Content -LiteralPath $smokeReport -Raw -Encoding utf8 } else { 'No self-test report was written.' }
    if ($smokeExitCode -ne 0) { throw "NativeAOT self-test failed ($smokeExitCode):`n$smokeText" }
    if (!$smokeText.Contains("version=$buildLabel;")) { throw "NativeAOT self-test reports the wrong version:`n$smokeText" }
    if ($smokeText -notmatch 'Apartment: PASS - entry MTA; STA rejected') { throw "NativeAOT self-test did not verify the UWP apartment contract:`n$smokeText" }
    if ($smokeText -notmatch 'Corrupt counter preserved: PASS') { throw "NativeAOT self-test report is incomplete:`n$smokeText" }
    foreach ($check in @('Startup diagnostic log', 'Core menu RU/BE frames', 'Menu PCM resources', 'Xbox menu routing/lifecycle', 'Sandbox save/load/autosave', 'Hosted game session', 'Pad disconnect/rearm')) {
        if ($smokeText -notmatch [regex]::Escape("${check}: PASS")) { throw "NativeAOT game-host self-test is missing ${check}:`n$smokeText" }
    }

    $reportHash = (Get-FileHash -LiteralPath $smokeReport -Algorithm SHA256).Hash
    $repeatProcess = Start-Process -FilePath $exe -ArgumentList @('--self-test', $smokeToken) -WorkingDirectory $publishRoot -WindowStyle Hidden -PassThru -Wait
    $repeatHash = (Get-FileHash -LiteralPath $smokeReport -Algorithm SHA256).Hash
    if ($repeatProcess.ExitCode -eq 0 -or $repeatHash -ne $reportHash) { throw 'Self-test token reuse did not fail without preserving its evidence.' }

    if (!(Test-Path -LiteralPath $makeAppx -PathType Leaf) -or !(Test-Path -LiteralPath $signTool -PathType Leaf)) {
        throw "Windows SDK packaging tools are missing under $sdkBin."
    }

    $resolvedPackageRoot = Assert-OwnedPath $packageRoot $artifactRoot
    if (Test-Path -LiteralPath $resolvedPackageRoot) { Remove-Item -LiteralPath $resolvedPackageRoot -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $packageRoot | Out-Null
    Copy-Item -LiteralPath $assetStage -Destination $packageRoot -Recurse -Force
    Copy-Item -LiteralPath $exe -Destination (Join-Path $packageRoot 'Atria.Xbox.exe') -Force
    Copy-Item -LiteralPath $manifestSource -Destination (Join-Path $packageRoot 'AppxManifest.xml') -Force
    & python $iconGenerator (Join-Path $packageRoot 'Assets')
    if ($LASTEXITCODE -ne 0) { throw "Package logo generation failed with exit code $LASTEXITCODE." }

    $expectedPackageFiles = @('AppxManifest.xml', 'Atria.Xbox.exe') + $expectedFiles.ToArray() + @(
        'Assets/Square150x150Logo.png', 'Assets/Square44x44Logo.png', 'Assets/StoreLogo.png'
    )
    $expectedPackageFiles = $expectedPackageFiles | Sort-Object
    $actualFiles = @(Get-ChildItem -LiteralPath $packageRoot -File -Recurse | ForEach-Object {
        Get-ContainedRelativePath $packageRoot $_.FullName
    } | Sort-Object)
    if (($actualFiles -join "`n") -cne ($expectedPackageFiles -join "`n")) {
        throw "Package staging contents differ from the required inventory: expected=$($expectedPackageFiles.Count), actual=$($actualFiles.Count)."
    }

    $signingRoot = Join-Path $artifactRoot 'signing'
    New-Item -ItemType Directory -Force -Path $signingRoot | Out-Null
    $pfx = Join-Path $signingRoot 'AtriaXboxProbe-Test.pfx'
    $publicCert = Join-Path $signingRoot 'AtriaXboxProbe-Test.cer'
    $passwordFile = Join-Path $signingRoot 'AtriaXboxProbe-Test.password'
    $publisher = 'CN=Atria Xbox Probe Test'
    if (!(Test-Path -LiteralPath $pfx) -and !(Test-Path -LiteralPath $passwordFile)) {
        if (Test-Path -LiteralPath $publicCert) { throw "A public certificate exists without its matching private signing key: $publicCert" }

        $rsa = [Security.Cryptography.RSA]::Create(2048)
        $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new(
            $publisher,
            $rsa,
            [Security.Cryptography.HashAlgorithmName]::SHA256,
            [Security.Cryptography.RSASignaturePadding]::Pkcs1)
        $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new(
            [Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature, $true))
        $usages = [Security.Cryptography.OidCollection]::new()
        [void]$usages.Add([Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.3'))
        $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($usages, $false))
        $certificate = $request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-5), [DateTimeOffset]::UtcNow.AddYears(3))
        $password = [guid]::NewGuid().ToString('N')
        [IO.File]::WriteAllBytes($pfx, $certificate.Export([Security.Cryptography.X509Certificates.X509ContentType]::Pfx, $password))
        [IO.File]::WriteAllText($passwordFile, $password, [Text.Encoding]::ASCII)
        [IO.File]::WriteAllBytes($publicCert, $certificate.Export([Security.Cryptography.X509Certificates.X509ContentType]::Cert))
        $certificate.Dispose()
        $rsa.Dispose()
    }
    elseif (!(Test-Path -LiteralPath $pfx) -or !(Test-Path -LiteralPath $passwordFile)) {
        throw 'The local Xbox test-signing files are incomplete; preserving them without replacement.'
    }

    $password = [IO.File]::ReadAllText($passwordFile, [Text.Encoding]::ASCII)
    $certificate = [Security.Cryptography.X509Certificates.X509Certificate2]::new(
        [IO.File]::ReadAllBytes($pfx), $password,
        [Security.Cryptography.X509Certificates.X509KeyStorageFlags]::EphemeralKeySet)
    if ($certificate.Subject -ne $publisher -or !$certificate.HasPrivateKey -or $certificate.NotAfter -le [DateTime]::Now) {
        throw 'The existing Xbox test-signing certificate is invalid or has the wrong publisher.'
    }
    if (!(Test-Path -LiteralPath $publicCert)) {
        [IO.File]::WriteAllBytes($publicCert, $certificate.Export([Security.Cryptography.X509Certificates.X509ContentType]::Cert))
    }
    $publicCertificate = [Security.Cryptography.X509Certificates.X509Certificate2]::new([IO.File]::ReadAllBytes($publicCert))
    if ($publicCertificate.Thumbprint -ne $certificate.Thumbprint) { throw 'The public test certificate does not match the local private signing key.' }
    $publicCertificate.Dispose()

    & $makeAppx pack /d $packageRoot /p $packagePath /o
    if ($LASTEXITCODE -ne 0) { throw "MakeAppx failed with exit code $LASTEXITCODE." }
    & $signTool sign /fd SHA256 /f $pfx /p $password $packagePath
    if ($LASTEXITCODE -ne 0) { throw "SignTool failed with exit code $LASTEXITCODE." }

    $unpackRoot = Join-Path $artifactRoot "verified-package-$version"
    $resolvedUnpackRoot = Assert-OwnedPath $unpackRoot $artifactRoot
    if (Test-Path -LiteralPath $resolvedUnpackRoot) { Remove-Item -LiteralPath $resolvedUnpackRoot -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $unpackRoot | Out-Null
    & $makeAppx unpack /p $packagePath /d $unpackRoot /o
    if ($LASTEXITCODE -ne 0) { throw "MakeAppx could not unpack the signed package (exit code $LASTEXITCODE)." }
    $unpackedExe = Join-Path $unpackRoot 'Atria.Xbox.exe'
    if ((Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $unpackedExe -Algorithm SHA256).Hash) {
        throw 'The packaged executable does not match the published NativeAOT executable.'
    }
    [xml]$manifest = Get-Content -LiteralPath (Join-Path $unpackRoot 'AppxManifest.xml') -Raw -Encoding utf8
    if ($manifest.Package.Identity.ProcessorArchitecture -ne 'x64' -or $manifest.Package.Identity.Version -ne $version.ToString()) {
        throw 'The package identity does not match the expected x64 test version.'
    }

    $certificate.Dispose()
    Write-Output $smokeText
    $packageHash = (Get-FileHash -LiteralPath $packagePath -Algorithm SHA256).Hash
    Write-Output "Package: $packagePath"
    Write-Output "Package bytes: $((Get-Item -LiteralPath $packagePath).Length)"
    Write-Output "Package SHA-256: $packageHash"
    Write-Output "Native smoke report: $smokeReport"
    Write-Output "Crash-analysis symbols: $symbolsRoot"
    Write-Output "Public test certificate: $publicCert"
    Write-Output "Signature: signed with the local self-signed test certificate; no certificate was installed on this PC."
} finally {
    Pop-Location
}
