#requires -Version 7.2
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path $PSScriptRoot)
try {
    $solution = 'ReverseGeocodeApi.sln'
    dotnet restore $solution -p:NuGetAudit=true -p:NuGetAuditMode=all -warnaserror
    if ($LASTEXITCODE) { throw 'Restore or security audit failed.' }
    dotnet build $solution -c Release --no-restore -warnaserror
    if ($LASTEXITCODE) { throw 'Compilation failed.' }
    dotnet test $solution -c Release --no-build
    if ($LASTEXITCODE) { throw 'Regression failed.' }
    foreach ($check in '--vulnerable','--deprecated') {
        $raw = dotnet list $solution package $check --include-transitive --format json --no-restore
        if ($LASTEXITCODE) { throw "NuGet $check failed." }
        $report = $raw | ConvertFrom-Json
        if ($report.projects.Count -ne 2 -or $report.problems) { throw "Incomplete audit $check." }
        foreach ($project in $report.projects) {
            foreach ($target in $project.frameworks) {
                if ($target.topLevelPackages -or $target.transitivePackages) {
                    throw "Review NuGet dependencies ($check)."
                }
            }
        }
        Write-Host "Both projects passed $check including transitive dependencies."
    }
    $graph = (Get-Content obj/project.assets.json -Raw | ConvertFrom-Json).libraries.PSObject.Properties.Name
    $actual = @($graph | ForEach-Object { $_.Split('/')[0] })
    if (Compare-Object @('NetTopologySuite','Serilog','Serilog.Sinks.File') $actual) {
        throw 'Application dependency set differs from the reviewed allowlist.'
    }
} finally {
    Pop-Location
}
