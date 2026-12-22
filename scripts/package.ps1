#requires -Version 7.4
param([switch]$InspectedLoopback)
$ErrorActionPreference = 'Stop'
if ($InspectedLoopback -and $env:CI) { throw 'CI requires direct TLS verification.' }
if (!$IsWindows) { throw 'The verification requires Windows x64.' }
Push-Location (Split-Path $PSScriptRoot)
$work = [IO.Directory]::CreateTempSubdirectory('local-package-')
try {
    $version = ([xml](Get-Content -Raw ReverseGeocodeApi.csproj)).Project.PropertyGroup.Version
    if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid Local version.' }
    $name = "ReverseGeocodeAPI-Local-$version-win-x64"
    if ($env:GITHUB_REF_TYPE -eq 'tag' -and $env:GITHUB_REF_NAME -cne "local-v$version") { throw 'Tag/version mismatch.' }
    $stage = $work.CreateSubdirectory('publish').FullName
    $candidate = Join-Path $work.FullName "$name.zip"
    $check = Join-Path $work.FullName 'extracted'
    dotnet publish ReverseGeocodeApi.csproj -c Release -r win-x64 --self-contained false -o $stage -p:NuGetAuditMode=all -warnaserror
    if ($LASTEXITCODE) { throw 'Publish failed.' }

    $files = @(
        'NetTopologySuite.dll', 'Serilog.dll', 'Serilog.Sinks.File.dll',
        'ReverseGeocodeApi.Local.dll', 'ReverseGeocodeApi.Local.exe',
        'ReverseGeocodeApi.Local.runtimeconfig.json','ReverseGeocodeApi.Local.deps.json',
        'ReverseGeocodeApi.Local.staticwebassets.endpoints.json', 'web.config',
        'Data/CAOP2025/metadata.json', 'Data/CAOP2025/freguesias.tsv.gz',
        'local.example.json', 'README.md', 'DEPLOYMENT.md', 'RELEASE_NOTES.md',
        'THIRD_PARTY_NOTICES.md', 'license'
    )
    foreach ($doc in $files | Where-Object { $_ -match '\.md$|^license$|^local\.example\.json$' }) {
        Copy-Item -LiteralPath $doc -Destination (Join-Path $stage $doc)
    }
    function Confirm-PackageFiles([string]$folder) {
        $actual = Get-ChildItem -LiteralPath $folder -Recurse -File -Force |
            ForEach-Object { [IO.Path]::GetRelativePath($folder,$_.FullName).Replace('\','/') }
        if (Compare-Object $files $actual) { throw 'Unexpected or missing package files.' }
        foreach ($file in $files) {
            $path = Join-Path $folder $file
            if ($file -notmatch '\.(dll|exe|gz)$') {
                $text = Get-Content -LiteralPath $path -Raw
                if ($text -match '(?i)[a-z]:[\\]|[\w.+-]+@[\w.-]+\.[a-z]+|-----BEGIN .*PRIVATE KEY|password\s*=|connectionstrings|\.internal\b') {
                    throw "Review package text in $file."
                }
            }
            (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
        }
    }

    $before = @(Confirm-PackageFiles $stage)
    $example = (Get-Content -LiteralPath (Join-Path $stage 'local.example.json') -Raw | ConvertFrom-Json).Local
    if (!$example -or $example.Email -cne '' -or $example.Token -cne '' -or $example.LogDirectory -cne '' -or
        $example.AllowedNetworks -cne '' -or $example.ActiveDataset -cne 'CAOP2025' -or
        $example.RequestsPerMinute -ne 300 -or $example.PSObject.Properties.Name.Count -ne 6) {
        throw 'Review the configuration example.'
    }
    $iis = ([xml](Get-Content -LiteralPath (Join-Path $stage 'web.config') -Raw)).configuration.location.'system.webServer'.aspNetCore
    if ($iis.hostingModel -ne 'inprocess' -or $iis.stdoutLogEnabled -ne 'false' -or
        $iis.processPath -ne '.\ReverseGeocodeApi.Local.exe' -or $iis.environmentVariables) { throw 'Unexpected IIS configuration.' }
    $binary = Get-Item -LiteralPath (Join-Path $stage 'ReverseGeocodeApi.Local.dll')
    if ($binary.VersionInfo.FileVersion -ne "$version.0") { throw 'Version mismatch.' }

    $archive = [IO.Compression.ZipFile]::Open($candidate,[IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in $files) {
            $level = if ($file.EndsWith('.gz')) { 'NoCompression' } else { 'Optimal' }
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $archive,(Join-Path $stage $file),$file,[IO.Compression.CompressionLevel]$level)
        }
    } finally { $archive.Dispose() }
    [IO.Compression.ZipFile]::ExtractToDirectory($candidate,$check)
    $after = @(Confirm-PackageFiles $check)
    if (($before -join ',') -cne ($after -join ',')) { throw 'ZIP integrity check failed.' }
    & "$PSScriptRoot/verify-package.ps1" -Application $check -InspectedLoopback:$InspectedLoopback

    $out = [IO.Directory]::CreateDirectory((Join-Path $PWD 'artifacts')).FullName
    $zip = Join-Path $out "$name.zip"
    Copy-Item -LiteralPath $candidate -Destination $zip -Force
    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($hash -ne (Get-FileHash -LiteralPath $candidate).Hash) { throw 'Output checksum mismatch.' }
    "$hash  $name.zip" | Set-Content -LiteralPath "$zip.sha256" -Encoding utf8NoBOM
    if ($env:GITHUB_OUTPUT) { "name=$name" | Add-Content -LiteralPath $env:GITHUB_OUTPUT }
    Write-Host "$name.zip ($((Get-Item $zip).Length) bytes) SHA256 $hash"
} finally {
    Pop-Location
    $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
    if ($work.Parent.FullName -eq $tempRoot.TrimEnd([IO.Path]::DirectorySeparatorChar) -and $work.Name.StartsWith('local-package-')) {
        $work.Delete($true)
    }
}
