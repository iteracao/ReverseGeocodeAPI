#requires -Version 7.4
param([Parameter(Mandatory)][string]$Application, [switch]$InspectedLoopback)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $Application).Path
$exe = Join-Path $root 'ReverseGeocodeApi.Local.exe'
$work = [IO.Directory]::CreateTempSubdirectory('local-verification-')
$process = $null
$client = $null
try {
    # All test material is short-lived, outside the package and isolated from the host settings.
    $start = [Diagnostics.ProcessStartInfo]::new($exe)
    $start.WorkingDirectory = $root
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    foreach ($name in @($start.Environment.Keys)) {
        if ($name -match '^(Local__|Local_Config_File|ASPNETCORE_|DOTNET_|Kestrel__)') {
            [void]$start.Environment.Remove($name)
        }
    }

    $start.ArgumentList.Add('--validate-dataset')
    $process = [Diagnostics.Process]::Start($start)
    if (!$process.WaitForExit(120000) -or $process.ExitCode -ne 0) { throw 'Dataset validation failed.' }
    $process.Dispose()
    $process = $null
    $start.ArgumentList.Clear()

    $key = [Security.Cryptography.RSA]::Create(2048)
    $subject = 'CN=' + [Guid]::NewGuid().ToString('N')
    $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new(
        $subject, $key, [Security.Cryptography.HashAlgorithmName]::SHA256,
        [Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $names = [Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
    $names.AddDnsName('localhost')
    $names.AddIpAddress([Net.IPAddress]::Loopback)
    $request.CertificateExtensions.Add($names.Build())
    $cert = $request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-1), [DateTimeOffset]::UtcNow.AddHours(1))
    $password = [Guid]::NewGuid().ToString('N')
    $pfx = Join-Path $work.FullName 'test.pfx'
    [IO.File]::WriteAllBytes($pfx,$cert.Export([Security.Cryptography.X509Certificates.X509ContentType]::Pfx,$password))
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $listener.Start()
    $url = 'https://' + $listener.LocalEndpoint
    $listener.Stop()
    $email = [Guid]::NewGuid().ToString('N') + '@example.invalid'
    $token = [Guid]::NewGuid().ToString()
    $logs = Join-Path $work.FullName 'logs'
    $start.Environment['ASPNETCORE_URLS'] = $url
    $start.Environment['Kestrel__Certificates__Default__Path'] = $pfx
    $start.Environment['Kestrel__Certificates__Default__Password'] = $password
    $config = Join-Path $work.FullName 'settings.json'
    @{ Local = @{ Email = $email; LogDirectory = $logs } } |
        ConvertTo-Json | Set-Content -LiteralPath $config -Encoding utf8NoBOM
    $start.Environment['LOCAL_CONFIG_FILE'] = $config
    $start.Environment['HTTP_PROXY'] = 'http://localhost:1'
    $start.Environment['HTTPS_PROXY'] = 'http://localhost:1'
    $start.Environment['NO_PROXY'] = ''
    $start.RedirectStandardError = $true
    $process = [Diagnostics.Process]::Start($start)
    if (!$process.WaitForExit(15000) -or $process.ExitCode -ne 1) { throw 'Missing token must stop startup.' }
    $process.Dispose()
    $process = $null
    $start.RedirectStandardError = $false
    $start.Environment['Local__Token'] = $token
    $start.Environment['Local__RequestsPerMinute'] = '1000'
    $process = [Diagnostics.Process]::Start($start)

    if (!('LocalCertificatePin' -as [type])) {
        Add-Type -TypeDefinition @"
using System.Net.Http;
public static class LocalCertificatePin {
    public static HttpClientHandler Create(string fingerprint, string testSubject, bool inspectedLoopback) {
        var handler = new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false };
        handler.ServerCertificateCustomValidationCallback = (request, cert, chain, errors) =>
        {
            if (cert == null || request.RequestUri?.IsLoopback != true) return false;
            if (cert.Thumbprint == fingerprint) return true;
            // Only for a locally inspected test socket, never used by the API or CI.
            // First request is anonymous. Bind the re-issued leaf to the random test
            // subject, the localhost SAN and this connection before sending test data.
            if (!inspectedLoopback || request.Headers.Authorization != null ||
                cert.Subject != testSubject ||
                errors != System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors)
                return false;
            fingerprint = cert.Thumbprint;
            return true;
        };
        return handler;
    }
}
"@
    }
    $client = [Net.Http.HttpClient]::new([LocalCertificatePin]::Create($cert.Thumbprint, $subject, [bool]$InspectedLoopback))
    $client.BaseAddress = [Uri]("https://localhost:" + ([Uri]$url).Port)
    $client.Timeout = [TimeSpan]::FromSeconds(10)
    $encoded = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($email + ':' + $token))
    $auth = [Net.Http.Headers.AuthenticationHeaderValue]::new('Basic',$encoded)
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($process.HasExited) { throw 'Published executable exited unexpectedly.' }
        if ($timer.Elapsed.TotalSeconds -gt 120) { throw 'Readiness timeout.' }
        Start-Sleep -Milliseconds 250
        try { $response = $client.GetAsync('/health/ready').GetAwaiter().GetResult() }
        catch [Net.Http.HttpRequestException] {
            if ($timer.Elapsed.TotalSeconds -gt 15) {
                $kind = $_.Exception.GetBaseException().GetType().Name
                $reason = $_.Exception.GetBaseException().HResult
                throw "TLS connection failed ($kind, $reason, $($_.Exception.HttpRequestError))."
            }
            continue
        }
        if (!$client.DefaultRequestHeaders.Authorization) {
            if ($response.StatusCode -ne 401) { throw 'Expected an anonymous challenge.' }
            $response.Dispose()
            $client.DefaultRequestHeaders.Authorization = $auth
            continue
        }
        if ($response.StatusCode -eq 503) { $response.Dispose(); continue }
        if ($response.StatusCode -ne 200) { throw 'Readiness check failed.' }
        $health = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
        $response.Dispose()
        break
    } while ($true)

    $lookup = $client.GetStringAsync('/api/v1/reverse-geocode?lat=40.3479&lon=-8.5941').GetAwaiter().GetResult() | ConvertFrom-Json
    $list = $client.GetStringAsync('/api/v1/parishes').GetAwaiter().GetResult() | ConvertFrom-Json
    $feature = $client.GetStringAsync('/api/v1/parishes/060225/geometry').GetAwaiter().GetResult() | ConvertFrom-Json
    if (!$health.ready -or $health.records -ne 3049 -or $health.dataset -ne 'CAOP2025' -or
        $lookup.dicofre -cne '060225' -or $lookup.dataset -ne $health.dataset -or
        $list.count -ne 3049 -or $list.items.Length -ne 3049 -or $list.dataset -ne $lookup.dataset -or
        $feature.properties.dataset -ne $list.dataset -or $feature.properties.dicofre -ne $lookup.dicofre -or
        $feature.geometry.type -ne 'MultiPolygon' -or !$feature.geometry.coordinates) { throw 'CAOP contract mismatch.' }
    $client.DefaultRequestHeaders.Authorization = $null
    if ($client.GetAsync('/api/v1/parishes').GetAwaiter().GetResult().StatusCode -ne 401) { throw 'Missing access protection.' }

    $files = @(Get-ChildItem -LiteralPath $logs -File -Filter '*.log')
    if (!$files) { throw 'No log found.' }
    foreach ($file in $files) {
        $text = Get-Content -LiteralPath $file.FullName -Raw
        foreach ($sensitive in $email,$token,$encoded,$password,$url,$work.FullName,$root,'Authorization','40.3479','-8.5941') {
            if ($text.Contains($sensitive)) { throw 'Unsafe log output.' }
        }
    }
    Write-Host 'Published executable passed external settings, missing-token rejection, TLS, Basic, health, CAOP, all three routes and log checks.'
} finally {
    if ($client) { $client.Dispose() }
    if ($process) {
        if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
        $process.Dispose()
    }
    if ($cert) { $cert.Dispose() }
    if ($key) { $key.Dispose() }
    $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
    if ($work.Parent.FullName -eq $tempRoot.TrimEnd([IO.Path]::DirectorySeparatorChar) -and $work.Name.StartsWith('local-verification-')) {
        $work.Delete($true)
    }
}
