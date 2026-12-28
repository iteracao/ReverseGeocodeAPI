#requires -Version 7.4
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path $PSScriptRoot)
$work = [IO.Directory]::CreateTempSubdirectory('local-package-')
try {
    $project = 'ReverseGeocodeApi.csproj'
    $version = ([xml](Get-Content $project -Raw)).Project.PropertyGroup.Version
    $appName = "ReverseGeocodeAPI-Local-$version"
    $name = "$appName-win-x64-Manual.zip"
    $stage = $work.CreateSubdirectory('publish').FullName
    $zip = Join-Path $work.FullName $name
    $extracted = Join-Path $work.FullName 'extracted'
    $check = Join-Path $extracted $appName

    function Confirm-EmptyCredentials([string]$path) {
        $auth = (Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -AsHashtable).Authentication
        if ($auth.Count -ne 2 -or $auth.Email -cne '' -or $auth.Token -cne '') {
            throw 'The packaged technical credentials must both be empty.'
        }
    }

    Confirm-EmptyCredentials 'appsettings.json'
    $caop = (Get-Content -LiteralPath 'appsettings.json' -Raw | ConvertFrom-Json -AsHashtable).Caop
    if ($caop.DataRoot -cne 'Data' -or $caop.ActiveDataset -notmatch '^[\w.-]+$' -or
        $caop.ActiveDataset -in '.', '..' -or $caop.TsvFile -notmatch '^[\w.-]+\.tsv(\.gz)?$' -or
        $caop.MetadataFile -notmatch '^[\w.-]+\.json$') { throw 'Invalid CAOP package paths.' }
    $folder = "Data/$($caop.ActiveDataset)"
    $required = @("$folder/$($caop.TsvFile)", "$folder/$($caop.MetadataFile)")

    dotnet publish $project -c Release -r win-x64 --self-contained false -p:DebugType=None -o $stage -p:NuGetAuditMode=all -warnaserror
    if ($LASTEXITCODE) { throw 'Publish failed.' }

    foreach ($file in 'README.md','DEPLOYMENT.md','RELEASE_NOTES.md','license','THIRD_PARTY_NOTICES.md') {
        Copy-Item -LiteralPath $file -Destination (Join-Path $stage $file)
    }
    $meta = Get-Content -LiteralPath $required[1] -Raw | ConvertFrom-Json
    $guide = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'INSTALL.txt') -Raw
    $guide = $guide.Replace('@NAME@', $appName).Replace('@VERSION@', $version).Replace('@EDITION@', $caop.ActiveDataset).Replace('@COUNT@', [string]$meta.counts.rowsWritten)
    $guidePath = Join-Path $work.FullName 'INSTALL.txt'
    $guide | Set-Content -LiteralPath $guidePath -Encoding utf8NoBOM

    $included = [Collections.Generic.List[string]]::new()
    $archive = [IO.Compression.ZipFile]::Open($zip, 'Create')
    try {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$guidePath,'INSTALL.txt')
        foreach ($file in Get-ChildItem -LiteralPath $stage -Force -File -Recurse) {
            $key = [IO.Path]::GetRelativePath($stage,$file.FullName).Replace('\','/')
            if ($key.StartsWith('Data/', [StringComparison]::OrdinalIgnoreCase) -and $key -cnotin $required) { continue }
            $included.Add($key)
            if ($key -match '(^|/)(Logs|App_Data|2027|wwwroot)/|\.log($|\.)|\.pfx$|\.db$|\.pem$|\.key$|\.pdb$|^appsettings\..+\.json$') {
                throw 'Unexpected file in the publish directory.'
            }
            $level = if ($key.EndsWith('.gz')) { 'NoCompression' } else { 'Optimal' }
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $archive,$file.FullName,"$appName/$key",[IO.Compression.CompressionLevel]$level)
        }
    } finally { $archive.Dispose() }

    [IO.Compression.ZipFile]::ExtractToDirectory($zip,$extracted)
    if ((Get-FileHash -LiteralPath $guidePath).Hash -ne (Get-FileHash -LiteralPath (Join-Path $extracted 'INSTALL.txt')).Hash) {
        throw 'Installation guide integrity check failed.'
    }
    Confirm-EmptyCredentials (Join-Path $check 'appsettings.json')
    foreach ($key in $included) {
        $copy = Join-Path $check $key
        if ((Get-FileHash -LiteralPath (Join-Path $stage $key)).Hash -ne (Get-FileHash -LiteralPath $copy).Hash) {
            throw 'ZIP integrity check failed.'
        }
    }
    foreach ($key in @('appsettings.json') + $required) {
        if ($key -cnotin $included -or (Get-FileHash -LiteralPath $key).Hash -ne (Get-FileHash -LiteralPath (Join-Path $check $key)).Hash) {
            throw 'Missing or changed CAOP file or configuration.'
        }
    }
    $iis = ([xml](Get-Content (Join-Path $check 'web.config') -Raw)).configuration.location.'system.webServer'.aspNetCore
    if ($iis.hostingModel -ne 'inprocess' -or $iis.stdoutLogEnabled -ne 'false' -or
        $iis.processPath -ne '.\ReverseGeocodeApi.exe' -or $iis.environmentVariables) { throw 'Unexpected IIS configuration.' }
    if ((Get-Item (Join-Path $check 'ReverseGeocodeApi.dll')).VersionInfo.FileVersion -ne "$version.0") { throw 'Version mismatch.' }
    $meta = Get-Content -LiteralPath (Join-Path $check $required[1]) -Raw | ConvertFrom-Json -AsHashtable
    if (!$meta.output.sha256) { throw 'Missing CAOP output.sha256.' }
    if ($caop.ActiveDataset -eq 'CAOP2025' -and (
        $meta.counts.rowsWritten -ne 3049 -or
        $meta.inputSha256 -ne '7849fb97c77cac65b54d5047b47ecbce8cdfe7e20118dfae794c45f61158211c' -or
        $meta.output.sha256 -ne '31b3ce824ae0eefc2ddc7beedb432eec53fc657473fee7ebd7d9c2b92ea581bd')) {
        throw 'Bundled CAOP 2025 differs from the approved export.'
    }
    dotnet run --file ./scripts/ValidateCaop.cs -c Release --no-launch-profile -- $check
    if ($LASTEXITCODE) { throw 'CAOP validation failed.' }

    dotnet run --file ./scripts/VerifyPackage.cs -c Release --no-launch-profile -- $zip
    if ($LASTEXITCODE) { throw 'Published API verification failed.' }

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
