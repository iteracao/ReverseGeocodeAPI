#:property PublishAot=false

using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

// Run only a trusted release ZIP. Keep the application and logs in a disposable directory.
var work = Directory.CreateTempSubdirectory("local-verification-");
try
{
    ZipFile.ExtractToDirectory(args.Single(), work.FullName);
    var root = Directory.GetDirectories(work.FullName, "ReverseGeocodeAPI-Local-*").Single();
    if (!File.Exists(Path.Combine(work.FullName, "INSTALL.txt")))
        throw new InvalidDataException("Missing manual installation guide.");
    var settings = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "appsettings.json")))!["Caop"]!;
    string edition = (string)settings["ActiveDataset"]!;
    var metadata = JsonNode.Parse(File.ReadAllText(Path.Combine(root, (string)settings["DataRoot"]!,
        edition, (string)settings["MetadataFile"]!)))!;
    int count = (int)metadata["counts"]!["rowsWritten"]!;

    var email = $"{Guid.NewGuid():N}@example.invalid";
    var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(25)) + "-_.~!@#$%&*+=?";
    var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{email}:{token}"));
    await VerifyAsync(configured: false);
    await VerifyAsync(configured: true);

    var logs = Directory.GetFiles(Path.Combine(root, "Logs"), "*.log");
    if (logs.Length == 0) throw new InvalidDataException("No application logs found.");
    var text = string.Join("\n", logs.Select(ReadLog));
    if (!text.Contains("/api/v1/reverse-geocode") || !text.Contains("429"))
        throw new InvalidDataException("Expected API requests missing from application logs.");
    CheckForLeaks(text);
    Console.WriteLine($"Verified published API over loopback HTTP: Basic, four routes, {edition}, rate limits and logs.");

    static string ReadLog(string path)
    {
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(file);
        return reader.ReadToEnd();
    }

    void CheckForLeaks(string output)
    {
        foreach (var value in new[] { email, token, encoded, "40.3479", "-8.5941" })
            if (output.Contains(value, StringComparison.Ordinal))
                throw new InvalidDataException("Sensitive test data found in application output.");
    }

    async Task VerifyAsync(bool configured)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var url = new Uri($"http://{listener.LocalEndpoint}");
        // Use the installed runtime for this framework-dependent package.
        if (!File.Exists(Path.Combine(root, "ReverseGeocodeApi.exe")))
            throw new InvalidDataException("Missing Windows app host.");
        var start = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { Path.Combine(root, "ReverseGeocodeApi.dll") },
            WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        string[] prefixes = ["ASPNETCORE_", "DOTNET_", "Kestrel__", "Authentication__", "Caop__", "RateLimiting__", "Serilog__"];
        foreach (var name in start.Environment.Keys.ToArray())
            if (prefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                start.Environment.Remove(name);
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["ASPNETCORE_URLS"] = url.GetLeftPart(UriPartial.Authority);
        start.Environment["Authentication__Email"] = email;
        if (configured) start.Environment["Authentication__Token"] = token;
        start.Environment["RateLimiting__RequestsPerIpPerMinute"] = "10";
        start.Environment["RateLimiting__RequestsPerClientPerMinute"] = "4";

        using var client = new HttpClient(new HttpClientHandler
        {
            UseProxy = false, AllowAutoRedirect = false
        }) { BaseAddress = url, Timeout = TimeSpan.FromSeconds(120) };
        listener.Stop();
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (true)
            {
                if (process.HasExited) throw new InvalidOperationException("Published API exited during startup.");
                try
                {
                    using var probe = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                    probe.CancelAfter(TimeSpan.FromSeconds(3));
                    using var health = await client.GetAsync("/health", probe.Token);
                    health.EnsureSuccessStatusCode();
                    break;
                }
                catch (OperationCanceledException) when (!timeout.IsCancellationRequested)
                {
                    // A connection can be accepted before the application finishes starting.
                }
                catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.ConnectionError)
                {
                    await Task.Delay(150, timeout.Token);
                }
            }

            const string datasets = "/api/v1/datasets";
            using var anonymous = await client.GetAsync(datasets);
            if (!configured)
            {
                if (anonymous.StatusCode != HttpStatusCode.FailedDependency)
                    throw new InvalidDataException("Expected 424 with no configured token.");
                return;
            }
            if (anonymous.StatusCode != HttpStatusCode.Unauthorized ||
                !anonymous.Headers.WwwAuthenticate.Any(h => h.Scheme == "Basic"))
                throw new InvalidDataException("Missing Basic challenge.");

            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", encoded);
            var active = await client.GetFromJsonAsync<JsonNode>(datasets);
            var lookup = await client.GetFromJsonAsync<JsonNode>("/api/v1/reverse-geocode?lat=40.3479&lon=-8.5941");
            var list = await client.GetFromJsonAsync<JsonNode>("/api/v1/parishes");
            var code = (string)lookup!["dicofre"]!;
            using var response = await client.GetAsync($"/api/v1/parishes/{code}/geometry");
            response.EnsureSuccessStatusCode();
            var feature = await response.Content.ReadFromJsonAsync<JsonNode>();
            if ((string?)active?["active"] != edition || (string?)lookup["dataset"] != edition ||
                (edition == "CAOP2025" && code != "060225") || (string?)list?["dataset"] != edition ||
                (int?)list?["count"] != count || list?["items"]?.AsArray().Count != count ||
                !list["items"]!.AsArray().Any(item => (string?)item?["dicofre"] == code) ||
                response.Content.Headers.ContentType?.MediaType != "application/geo+json" ||
                (string?)feature?["properties"]?["dataset"] != edition ||
                (string?)feature?["properties"]?["dicofre"] != code ||
                feature?["geometry"]?["coordinates"]?.AsArray().Count is not > 0)
                throw new InvalidDataException("Published CAOP responses disagree.");

            using var limited = await client.GetAsync(datasets);
            if (limited.StatusCode != HttpStatusCode.TooManyRequests ||
                limited.Headers.RetryAfter?.Delta != TimeSpan.FromMinutes(1))
                throw new InvalidDataException("Expected 429 and Retry-After after four requests.");
            client.DefaultRequestHeaders.Authorization = null;
            var ready = await client.GetFromJsonAsync<JsonNode>("/health");
            if ((bool?)ready?["loaded"] != true || (int?)ready?["records"] != count)
                throw new InvalidDataException("Unexpected public health response after loading CAOP.");
        }
        finally
        {
            if (!process.HasExited) process.Kill();
            await process.WaitForExitAsync();
            CheckForLeaks(await stdout);
            CheckForLeaks(await stderr);
        }
    }
}
finally
{
    // On Windows a recently exited process can leave DLLs briefly locked.
    for (int attempt = 0; ; attempt++)
    {
        try
        {
            work.Delete(recursive: true);
            break;
        }
        catch (Exception ex) when (attempt < 10 && ex is IOException or UnauthorizedAccessException)
        {
            await Task.Delay(500);
        }
    }
}
