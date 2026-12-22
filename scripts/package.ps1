#requires -Version 7.4
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path $PSScriptRoot)
$work = [IO.Directory]::CreateTempSubdirectory('local-package-')
try {
    $project = 'ReverseGeocodeApi.csproj'
    $version = ([xml](Get-Content $project -Raw)).Project.PropertyGroup.Version
    $name = "ReverseGeocodeAPI-Local-$version-win-x64.zip"
    $stage = $work.CreateSubdirectory('publish').FullName
    $zip = Join-Path $work.FullName $name
    $check = Join-Path $work.FullName 'extracted'

    function Confirm-EmptyCredentials([string]$path) {
        $auth = (Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -AsHashtable).Authentication
        if ($auth.Count -ne 2 -or $auth.Email -cne '' -or $auth.Token -cne '') {
            throw 'The packaged technical credentials must both be empty.'
        }
    }

    Confirm-EmptyCredentials 'appsettings.json'
    dotnet publish $project -c Release -r win-x64 --self-contained false -p:DebugType=None -o $stage -p:NuGetAuditMode=all -warnaserror
    if ($LASTEXITCODE) { throw 'Publish failed.' }

    foreach ($file in 'README.md','DEPLOYMENT.md','RELEASE_NOTES.md','license','THIRD_PARTY_NOTICES.md') {
        Copy-Item -LiteralPath $file -Destination (Join-Path $stage $file)
    }
    $archive = [IO.Compression.ZipFile]::Open($zip, 'Create')
    try {
        foreach ($file in Get-ChildItem -LiteralPath $stage -Force -File -Recurse) {
            $key = [IO.Path]::GetRelativePath($stage,$file.FullName).Replace('\','/')
            if ($key -match '(^|/)(Logs|App_Data|2027)/|\.log($|\.)|\.pfx$|\.db$|\.pem$|\.key$|\.pdb$|^appsettings\..+\.json$') {
                throw 'Unexpected installation-specific file in the publish directory.'
            }
            $level = if ($key.EndsWith('.gz')) { 'NoCompression' } else { 'Optimal' }
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $archive,$file.FullName,$key,[IO.Compression.CompressionLevel]$level)
        }
    } finally { $archive.Dispose() }

    [IO.Compression.ZipFile]::ExtractToDirectory($zip,$check)
    Confirm-EmptyCredentials (Join-Path $check 'appsettings.json')
    foreach ($asset in 'tokens.html','css/portal.css','js/portal.js','favicon.ico') {
        if (!(Test-Path -LiteralPath (Join-Path $check "wwwroot/$asset") -PathType Leaf)) {
            throw "Missing static asset: $asset"
        }
    }
    foreach ($file in Get-ChildItem -LiteralPath $stage -Force -File -Recurse) {
        $copy = Join-Path $check ([IO.Path]::GetRelativePath($stage,$file.FullName))
        if ((Get-FileHash $file.FullName).Hash -ne (Get-FileHash $copy).Hash) { throw 'ZIP integrity check failed.' }
    }
    $iis = ([xml](Get-Content (Join-Path $check 'web.config') -Raw)).configuration.location.'system.webServer'.aspNetCore
    if ($iis.hostingModel -ne 'inprocess' -or $iis.stdoutLogEnabled -ne 'false' -or
        $iis.processPath -ne '.\ReverseGeocodeApi.exe' -or $iis.environmentVariables) { throw 'Unexpected IIS configuration.' }
    if ((Get-Item (Join-Path $check 'ReverseGeocodeApi.dll')).VersionInfo.FileVersion -ne "$version.0") { throw 'Version mismatch.' }
    $data = Join-Path $check 'Data/CAOP2025/freguesias.tsv.gz'
    if ((Get-FileHash $data).Hash -ne '31B3CE824AE0EEFC2DDC7BEEDB432EEC53FC657473FEE7EBD7D9C2B92EA581BD') {
        throw 'Bundled CAOP 2025 differs from the approved export.'
    }
    $out = [IO.Directory]::CreateDirectory((Join-Path $PWD 'artifacts/local')).FullName
    Copy-Item -LiteralPath $zip -Destination $out -Force
    $hash = (Get-FileHash (Join-Path $out $name)).Hash.ToLowerInvariant()
    if ($hash -ne (Get-FileHash $zip).Hash) { throw 'Artifact checksum mismatch.' }
    "$hash  $name" | Set-Content (Join-Path $out "$name.sha256") -Encoding utf8NoBOM
    Write-Host "$name ($((Get-Item $zip).Length) bytes) SHA256 $hash"
} finally {
    Pop-Location
    if ($work.Parent.FullName -eq [IO.Path]::GetTempPath().TrimEnd([IO.Path]::DirectorySeparatorChar) -and
        $work.Name.StartsWith('local-package-')) { $work.Delete($true) }
}
