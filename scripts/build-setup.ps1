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
if ((Get-FileHash -LiteralPath $file.FullName).Hash -ne $Sha256) {
    throw 'Release ZIP SHA-256 mismatch.'
}
$project = Join-Path $PSScriptRoot 'LocalSetup\LocalSetup.csproj'
$work = [IO.Directory]::CreateTempSubdirectory('local-setup-build-')
try {
    $properties = @("-p:Version=$version", "-p:Payload=$($file.FullName)", "-p:PayloadSha256=$Sha256")
    dotnet publish $project -c Release -o $work.FullName -warnaserror -p:NuGetAuditMode=all @properties
    if ($LASTEXITCODE) { throw 'Setup build failed.' }
    $binary = Join-Path $work.FullName 'LocalSetup.exe'
    & $binary --verify-package
    if ($LASTEXITCODE) { throw 'Installer package validation failed.' }
    $name = "$($file.BaseName)-Setup.exe"
    $target = Join-Path $file.DirectoryName $name
    Copy-Item -LiteralPath $binary -Destination $target -Force
    $digest = (Get-FileHash -LiteralPath $target).Hash.ToLowerInvariant()
    "$digest  $name" | Set-Content -LiteralPath "$target.sha256" -Encoding utf8NoBOM
    Write-Host "$target SHA256 $digest"
} finally {
    if ($work.Parent.FullName -eq [IO.Path]::GetTempPath().TrimEnd([IO.Path]::DirectorySeparatorChar) -and
        $work.Name.StartsWith('local-setup-build-')) { $work.Delete($true) }
}
