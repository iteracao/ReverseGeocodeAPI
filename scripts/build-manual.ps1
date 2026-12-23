#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Zip,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{64}$')][string]$Sha256
)
$ErrorActionPreference = 'Stop'
$file = Get-Item -LiteralPath $Zip
if ($file.Name -notmatch '^ReverseGeocodeAPI-Local-(\d+\.\d+\.\d+)-win-x64\.zip$') {
    throw 'Expected a versioned ReverseGeocodeAPI Local Windows x64 release ZIP.'
}
$version = $Matches[1]
$name = "ReverseGeocodeAPI-Local-$version"
$work = [IO.Directory]::CreateTempSubdirectory('manual-package-')
try {
    $source = Join-Path $work.FullName 'source.zip'
    Copy-Item -LiteralPath $file.FullName -Destination $source
    if ((Get-FileHash -LiteralPath $source).Hash -ne $Sha256) { throw 'Release ZIP SHA-256 mismatch.' }

    $stage = $work.CreateSubdirectory('stage').FullName
    $app = Join-Path $stage $name
    [IO.Compression.ZipFile]::ExtractToDirectory($source, $app)
    $info = (Get-Item -LiteralPath (Join-Path $app 'ReverseGeocodeApi.dll')).VersionInfo
    if ($info.ProductName -ne 'ReverseGeocodeAPI Local' -or $info.FileVersion -ne "$version.0") {
        throw 'Release filename and API binary disagree.'
    }
    $settings = Get-Content -LiteralPath (Join-Path $app 'appsettings.json') -Raw | ConvertFrom-Json -AsHashtable
    if ($settings.Authentication.Email -cne '' -or $settings.Authentication.Token -cne '') {
        throw 'Expected empty release credentials.'
    }
    $edition = $settings.Caop.ActiveDataset
    if ($edition -cnotmatch '^CAOP[A-Za-z0-9_-]+$') { throw 'Invalid CAOP edition.' }
    $data = Join-Path $app "Data\$edition"
    $meta = Get-Content -LiteralPath (Join-Path $data $settings.Caop.MetadataFile) -Raw | ConvertFrom-Json
    if ($meta.counts.rowsWritten -lt 1 -or $meta.output.sha256 -ne (Get-FileHash -LiteralPath (Join-Path $data $settings.Caop.TsvFile)).Hash) {
        throw 'Invalid CAOP export.'
    }
    $guide = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'INSTALL.txt') -Raw
    $guide = $guide.Replace('@NAME@', $name).Replace('@VERSION@', $version).Replace('@EDITION@', $edition).Replace('@COUNT@', [string]$meta.counts.rowsWritten)
    $guide | Set-Content -LiteralPath (Join-Path $stage 'INSTALL.txt') -Encoding utf8NoBOM

    $manual = "$($file.BaseName)-Manual.zip"
    $archive = Join-Path $work.FullName $manual
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, $archive, 'Fastest', $false)
    $check = Join-Path $work.FullName 'extracted'
    [IO.Compression.ZipFile]::ExtractToDirectory($archive, $check)
    foreach ($item in Get-ChildItem -LiteralPath $stage -File -Recurse -Force) {
        $copy = Join-Path $check ([IO.Path]::GetRelativePath($stage, $item.FullName))
        if ((Get-FileHash -LiteralPath $copy).Hash -ne (Get-FileHash -LiteralPath $item.FullName).Hash) {
            throw "Manual ZIP integrity check failed for $($item.Name)."
        }
    }
    $target = Join-Path $file.DirectoryName $manual
    Copy-Item -LiteralPath $archive -Destination $target -Force
    $digest = (Get-FileHash -LiteralPath $target).Hash.ToLowerInvariant()
    "$digest  $manual" | Set-Content -LiteralPath "$target.sha256" -Encoding utf8NoBOM
    Write-Host "$target SHA256 $digest"
} finally {
    if ($work.Parent.FullName -eq [IO.Path]::GetTempPath().TrimEnd([IO.Path]::DirectorySeparatorChar) -and
        $work.Name.StartsWith('manual-package-')) { $work.Delete($true) }
}
