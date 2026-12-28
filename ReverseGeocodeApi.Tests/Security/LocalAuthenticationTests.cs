using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetTopologySuite.Geometries;
using ReverseGeocodeApi.Services;
using ReverseGeocodeApi.Controllers;
using ReverseGeocodeApi.Extensions;

namespace ReverseGeocodeApi.Tests.Security;

public sealed class LocalAuthenticationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly string Email = $"{Guid.NewGuid():N}@example.invalid";
    private static readonly string Token = Guid.NewGuid().ToString();
    private static readonly string[] ProtectedRoutes =
        ["/api/v1/datasets", "/api/v1/reverse-geocode", "/api/v1/parishes", "/api/v1/parishes/060225/geometry"];

    private static async Task<WebApplication> StartAsync(string? email, string? token, string environment = "Production",
        string? dataRoot = null, int? httpsPort = null, int? ipLimit = null, int? clientLimit = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(ReverseGeocodeController).Assembly.GetName().Name,
            EnvironmentName = environment,
            ContentRootPath = AppContext.BaseDirectory
        });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration["Authentication:Email"] = email;
        builder.Configuration["Authentication:Token"] = token;
        builder.Configuration["HTTPS_PORT"] = httpsPort?.ToString();
        // Keep the approved reference fixture independent of the edition selected for packaging.
        builder.Configuration["Caop:ActiveDataset"] = "CAOP2025";
        if (dataRoot != null) builder.Configuration["Caop:DataRoot"] = dataRoot;
        if (ipLimit.HasValue) builder.Configuration["RateLimiting:RequestsPerIpPerMinute"] = ipLimit.ToString();
        if (clientLimit.HasValue) builder.Configuration["RateLimiting:RequestsPerClientPerMinute"] = clientLimit.ToString();
        builder.Services.AddReverseGeocodeServices();
        var app = builder.Build();
        app.UseReverseGeocodePipeline();
        app.MapReverseGeocodeEndpoints();
        await app.StartAsync(Ct);
        return app;
    }

    private static HttpClient Client(WebApplication app)
    {
        var client = app.GetTestClient();
        client.BaseAddress = new Uri("https://localhost");
        return client;
    }

    private static void Authorize(HttpClient client, string? token = null) =>
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Email}:{token ?? Token}")));

    [Theory]
    [InlineData("http://localhost:8080")]
    [InlineData("http://api.example.test:8080")]
    [InlineData("https://localhost:8443")]
    public async Task ClientSchemeIsPreservedWithBothBindings(string baseAddress)
    {
        await using var app = await StartAsync(Email, Token, httpsPort: 8443);
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri(baseAddress);
        using var health = await client.GetAsync("/health", Ct);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Null(health.Headers.Location);
        Assert.False(health.Headers.Contains("Strict-Transport-Security"));
        foreach (var route in ProtectedRoutes)
        {
            using var challenge = await client.GetAsync(route, Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, challenge.StatusCode);
            Assert.Null(challenge.Headers.Location);
            Assert.Contains(challenge.Headers.WwwAuthenticate, h => h.Scheme == "Basic");
        }
        Authorize(client);
        using var lookup = await client.GetAsync("/api/v1/reverse-geocode?lat=40.3479&lon=-8.5941", Ct);
        Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);
        Assert.Null(lookup.Headers.Location);
        using var result = JsonDocument.Parse(await lookup.Content.ReadAsStringAsync(Ct));
        Assert.Equal("060225", result.RootElement.GetProperty("dicofre").GetString());
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task MissingEdition_ReturnsProblemDetailsAndLeavesHealthAvailable(string environment)
    {
        var missing = "missing-" + Guid.NewGuid().ToString("N");
        await using var app = await StartAsync(Email, Token, environment, missing);
        using var client = Client(app);
        Authorize(client);
        foreach (var route in ProtectedRoutes)
        {
            var url = route.EndsWith("reverse-geocode", StringComparison.Ordinal)
                ? route + "?lat=40.3479&lon=-8.5941" : route;
            using var response = await client.GetAsync(url, Ct);
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            var body = await response.Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain(missing, body);
            Assert.DoesNotContain(Token, body);
            using var problem = JsonDocument.Parse(body);
            Assert.Equal("internal_error", problem.RootElement.GetProperty("code").GetString());
            Assert.Equal(500, problem.RootElement.GetProperty("status").GetInt32());
            Assert.True(problem.RootElement.TryGetProperty("traceId", out _));
        }
        using var health = JsonDocument.Parse(await client.GetStringAsync("/health", Ct));
        Assert.False(health.RootElement.GetProperty("loaded").GetBoolean());
        Assert.Equal(0, health.RootElement.GetProperty("records").GetInt32());
    }

    [Fact]
    public async Task IpLimit_AppliesBeforeAuthenticationAndExcludesHealth()
    {
        await using var app = await StartAsync(Email, Token, ipLimit: 3);
        using var client = Client(app);
        for (var i = 0; i < 3; i++)
        {
            using var attempt = await client.GetAsync("/api/v1/datasets", Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, attempt.StatusCode);
        }
        using var response = await client.GetAsync("/api/v1/datasets", Ct);
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(TimeSpan.FromMinutes(1), response.Headers.RetryAfter?.Delta);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("rate_limit_ip_exceeded", problem.RootElement.GetProperty("code").GetString());
        using var health = await client.GetAsync("/health", Ct);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    [Fact]
    public async Task ClientLimit_IsSharedAcrossRoutesAndShownInSwagger()
    {
        await using var app = await StartAsync(Email, Token, "Development", ipLimit: 7, clientLimit: 2);
        using var client = Client(app);
        Authorize(client);
        using var first = await client.GetAsync("/api/v1/datasets", Ct);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        using var second = await client.GetAsync("/api/v1/reverse-geocode?lat=0&lon=0", Ct);
        Assert.Equal(HttpStatusCode.NotFound, second.StatusCode);
        using var response = await client.GetAsync("/api/v1/datasets", Ct);
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(TimeSpan.FromMinutes(1), response.Headers.RetryAfter?.Delta);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("rate_limit_client_exceeded", problem.RootElement.GetProperty("code").GetString());
        var swagger = await client.GetStringAsync("/swagger/v1/swagger.json", Ct);
        Assert.Contains("2 requests per client and 7 per IP per minute", swagger);
    }

    [Theory]
    [InlineData(0, 1, "RequestsPerIpPerMinute")]
    [InlineData(1, -1, "RequestsPerClientPerMinute")]
    public async Task InvalidLimits_PreventStartup(int ip, int client, string setting)
    {
        var error = await Assert.ThrowsAsync<OptionsValidationException>(() =>
            StartAsync(Email, Token, ipLimit: ip, clientLimit: client));
        Assert.Contains("RateLimiting:" + setting, error.Message);
    }

    [Theory]
    [InlineData("ABCDEFGHIJKLMNOPQRSTUVWXYZ1234@!")]
    [InlineData("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_")]
    [InlineData("AbC-_.~!@#$%&*+=?0123456789zyxwvutsrqponmlkjihgfedcba")]
    public async Task ApiKey_RequiresExactMatchAndPreservesSymbols(string token)
    {
        await using var app = await StartAsync(Email, token);
        using var client = Client(app);
        foreach (var incorrect in new[] { token.ToLowerInvariant(), token + "!", token + ":", " " + token, token + " " })
        {
            Authorize(client, incorrect);
            using var rejected = await client.GetAsync("/api/v1/datasets", Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
            Assert.DoesNotContain(token, await rejected.Content.ReadAsStringAsync(Ct));
        }

        Authorize(client, token);
        using var accepted = await client.GetAsync("/api/v1/datasets", Ct);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("email")]
    [InlineData("token")]
    [InlineData("malformed")]
    [InlineData("empty-guid")]
    [InlineData("short-key")]
    [InlineData("space")]
    [InlineData("control")]
    [InlineData("colon")]
    [InlineData("slash")]
    [InlineData("non-ascii")]
    public async Task UnavailableCredentials_Return424WithoutAffectingPublicHealth(string scenario)
    {
        var email = scenario is "email" or "missing" ? null : Email;
        var token = scenario switch
        {
            "missing" => null,
            "token" => " ",
            "malformed" => "invalid",
            "empty-guid" => Guid.Empty.ToString(),
            "short-key" => new string('x', 31),
            "space" => $"x {Token}",
            "control" => $"x{Token}\n",
            "colon" => $"x:{Token}",
            "slash" => $"x/{Token}",
            "non-ascii" => $"ç{Token}",
            _ => Token
        };
        await using var app = await StartAsync(email, token);
        using var client = Client(app);
        // Changing the configuration after startup must not activate a new identity.
        app.Configuration["Authentication:Email"] = Email;
        app.Configuration["Authentication:Token"] = Token;
        foreach (var route in ProtectedRoutes)
        {
            using var response = await client.GetAsync(route, Ct);
            Assert.Equal(HttpStatusCode.FailedDependency, response.StatusCode);
            Assert.Empty(response.Headers.WwwAuthenticate);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            var body = await response.Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain(Email, body);
            Assert.DoesNotContain(Token, body);
            using var doc = JsonDocument.Parse(body);
            var problem = doc.RootElement;
            Assert.Equal(424, problem.GetProperty("status").GetInt32());
            Assert.Equal("auth_not_configured", problem.GetProperty("code").GetString());
            Assert.Equal("platform", problem.GetProperty("category").GetString());
            Assert.Equal(route, problem.GetProperty("instance").GetString());
            Assert.True(problem.TryGetProperty("traceId", out _));
            Authorize(client);
        }
        client.DefaultRequestHeaders.Authorization = null;
        using var health = JsonDocument.Parse(await client.GetStringAsync("/health", Ct));
        Assert.Equal("starting", health.RootElement.GetProperty("status").GetString());
        Assert.False(health.RootElement.GetProperty("loaded").GetBoolean());
    }

    [Fact]
    public async Task ConfiguredIdentity_PreservesBasicAndBothControllerContracts()
    {
        await using var app = await StartAsync(Email, Token);
        using var client = Client(app);
        using var missing = await client.GetAsync("/api/v1/datasets", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        Assert.Equal("Basic", Assert.Single(missing.Headers.WwwAuthenticate).Scheme);
        Authorize(client);
        app.Configuration["Authentication:Token"] = Guid.NewGuid().ToString();
        using var invalid = await client.GetAsync("/api/v1/reverse-geocode?lat=40", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var outside = await client.GetAsync("/api/v1/reverse-geocode?lat=0&lon=0", Ct);
        Assert.Equal(HttpStatusCode.NotFound, outside.StatusCode);
        using var before = JsonDocument.Parse(await client.GetStringAsync("/health", Ct));
        Assert.False(before.RootElement.GetProperty("loaded").GetBoolean());

        using var info = JsonDocument.Parse(await client.GetStringAsync("/api/v1/datasets", Ct));
        var datasets = info.RootElement;
        Assert.Equal("CAOP2025", datasets.GetProperty("active").GetString());
        Assert.Contains(datasets.GetProperty("available").EnumerateArray(), e => e.GetString() == "CAOP2025");
        using var data = JsonDocument.Parse(await client.GetStringAsync(
            "/api/v1/reverse-geocode?lat=40.3479&lon=-8.5941", Ct));
        var result = data.RootElement;
        Assert.Equal(8, result.EnumerateObject().Count());
        Assert.Equal("060225", result.GetProperty("dicofre").GetString());
        Assert.Equal("CAOP2025", result.GetProperty("dataset").GetString());
        Assert.Equal(datasets.GetProperty("activeCreatedAtUtc").GetString(), result.GetProperty("datasetCreatedAtUtc").GetString());
        client.DefaultRequestHeaders.Authorization = null;
        using var after = JsonDocument.Parse(await client.GetStringAsync("/health", Ct));
        Assert.Equal("ok", after.RootElement.GetProperty("status").GetString());
        Assert.Equal(3049, after.RootElement.GetProperty("records").GetInt32());
    }

    [Fact]
    public async Task DevelopmentRoot_OpensSwaggerWithoutExposingSettings()
    {
        await using var app = await StartAsync(Email, Token, "Development");
        using var client = Client(app);
        using var root = await client.GetAsync("/", Ct);
        Assert.Equal(HttpStatusCode.Redirect, root.StatusCode);
        Assert.Equal("/swagger/index.html", root.Headers.Location?.OriginalString);
        Assert.False(root.Headers.Contains("Set-Cookie"));

        foreach (var path in new[] { "/swagger/index.html", "/swagger/v1/swagger.json" })
        {
            var body = await client.GetStringAsync(path, Ct);
            Assert.Contains("Reverse Geocode API", body);
            Assert.DoesNotContain(Email, body);
            Assert.DoesNotContain(Token, body);
        }
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task OutsideDevelopment_RootAndSwaggerAreUnavailable(string environment)
    {
        await using var app = await StartAsync(Email, Token, environment);
        using var client = Client(app);
        foreach (var path in new[] { "/", "/swagger", "/swagger/index.html", "/swagger/v1/swagger.json" })
        {
            using var response = await client.GetAsync(path, Ct);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Null(response.Headers.Location);
        }
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task FormerTestPageAndStaticFilesAreUnavailable(string environment)
    {
        await using var app = await StartAsync(Email, Token, environment);
        using var client = Client(app);
        foreach (var path in new[] { "/tokens.html", "/css/portal.css", "/js/portal.js", "/favicon.ico", "/appsettings.json" })
        {
            using var response = await client.GetAsync(path, Ct);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    [Fact]
    public async Task InteractiveAuthenticationAndTokenManagementAreAbsent()
    {
        await using var app = await StartAsync(Email, Token);
        using var client = Client(app);
        foreach (var route in new[] { "/login.html", "/auth/me", "/auth/client-token",
            "/auth/google", "/auth/microsoft", "/auth/callback", "/auth/antiforgery-token" })
        {
            using var response = await client.GetAsync(route, Ct);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.False(response.Headers.Contains("Set-Cookie"));
        }
        foreach (var route in new[] { "/logout", "/auth/client-token" })
        {
            using var response = await client.PostAsync(route, null, Ct);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    [Fact]
    public async Task SwaggerMatchesResponseFormatsForAllApiRoutes()
    {
        await using var app = await StartAsync(Email, Token, "Development");
        using var client = Client(app);
        using var document = JsonDocument.Parse(await client.GetStringAsync("/swagger/v1/swagger.json", Ct));
        var paths = document.RootElement.GetProperty("paths");
        foreach (var route in ProtectedRoutes)
        {
            var template = route.Replace("060225", "{dicofre}");
            var operation = paths.GetProperty(template).GetProperty("get");
            Assert.False(string.IsNullOrWhiteSpace(operation.GetProperty("summary").GetString()));
            var responses = operation.GetProperty("responses");
            foreach (var status in new[] { "200", "401", "424", "429" })
                Assert.True(responses.TryGetProperty(status, out _));

            var successType = route.EndsWith("/geometry", StringComparison.Ordinal)
                ? "application/geo+json" : "application/json";
            foreach (var response in responses.EnumerateObject())
            {
                var media = Assert.Single(response.Value.GetProperty("content").EnumerateObject());
                Assert.Equal(response.Name == "200" ? successType : "application/problem+json", media.Name);
            }
        }
    }

    [Fact]
    public async Task SwaggerDescribesParishFieldsAndShowsAClosedGeoJsonRing()
    {
        await using var app = await StartAsync(null, null, "Development");
        using var client = Client(app);
        using var document = JsonDocument.Parse(await client.GetStringAsync("/swagger/v1/swagger.json", Ct));
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");
        foreach (var name in new[] { "ParishListResponse", "ParishInfo", "ParishFeature", "ParishProperties", "ParishGeometry" })
        {
            foreach (var field in schemas.GetProperty(name).GetProperty("properties").EnumerateObject())
                Assert.False(string.IsNullOrWhiteSpace(field.Value.GetProperty("description").GetString()));
        }

        var example = schemas.GetProperty("ParishFeature").GetProperty("example");
        Assert.Equal("Feature", example.GetProperty("type").GetString());
        var geometry = example.GetProperty("geometry");
        Assert.Equal("Polygon", geometry.GetProperty("type").GetString());
        var ring = geometry.GetProperty("coordinates")[0].EnumerateArray().ToArray();
        Assert.True(ring.Length >= 4);
        Assert.Equal(ring[0].GetRawText(), ring[^1].GetRawText());
        Assert.All(ring, point => Assert.Equal(2, point.GetArrayLength()));
    }

    [Fact]
    public async Task ParishQueries_UseTheActiveEditionAndPreserveSourceCoordinates()
    {
        await using var app = await StartAsync(Email, Token);
        using var client = Client(app);
        Authorize(client);
        using var document = JsonDocument.Parse(await client.GetStringAsync("/api/v1/parishes", Ct));
        var list = document.RootElement;
        Assert.Equal("CAOP2025", list.GetProperty("dataset").GetString());
        var items = list.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(3049, items.Length);
        Assert.Equal(items.Length, list.GetProperty("count").GetInt32());
        Assert.Equal(items.Length, items.Select(i => i.GetProperty("dicofre").GetString()).Distinct().Count());
        Assert.All(items, item =>
        {
            Assert.Equal(4, item.EnumerateObject().Count());
            foreach (var key in new[] { "dicofre", "freguesia", "concelho", "distrito" })
                Assert.Equal(JsonValueKind.String, item.GetProperty(key).ValueKind);
        });
        foreach (var code in new[] { "060225", "0302FA" })
        {
            var item = items.Single(i => i.GetProperty("dicofre").GetString() == code);
            using var response = await client.GetAsync($"/api/v1/parishes/{code}/geometry", Ct);
            response.EnsureSuccessStatusCode();
            Assert.Equal("application/geo+json", response.Content.Headers.ContentType?.MediaType);
            using var feature = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
            var properties = feature.RootElement.GetProperty("properties");
            foreach (var field in item.EnumerateObject())
                Assert.Equal(field.Value.GetString(), properties.GetProperty(field.Name).GetString());
        }
        AssertCompleteExport(app.Services.GetRequiredService<ICaopDatasetService>(), items);
        foreach (var (code, status, error) in new[] { ("123", 400, "invalid_dicofre"), ("999999", 404, "parish_not_found") })
        {
            using var response = await client.GetAsync($"/api/v1/parishes/{code}/geometry", Ct);
            Assert.Equal(status, (int)response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
            Assert.Equal(error, problem.RootElement.GetProperty("code").GetString());
        }
    }

    private static void AssertCompleteExport(ICaopDatasetService service, JsonElement[] items)
    {
        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Data", "CAOP2025", "freguesias.tsv.gz"));
        using var gzip = new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        var wkt = new NetTopologySuite.IO.WKTReader();
        var parts = 0;
        var holes = 0;
        var vertices = 0;
        reader.ReadLine();
        foreach (var item in items)
        {
            var line = reader.ReadLine();
            Assert.NotNull(line);
            var fields = line.Split('\t');
            var code = fields[0];
            Assert.Equal(code, item.GetProperty("dicofre").GetString());
            Assert.Equal(fields[1], item.GetProperty("freguesia").GetString());
            Assert.Equal(fields[2], item.GetProperty("concelho").GetString());
            Assert.Equal(fields[3], item.GetProperty("distrito").GetString());

            // Use the service for the full export. HTTP samples above exercise routing and content type.
            var result = service.GetParishGeometry(code);
            Assert.NotNull(result);
            var feature = JsonSerializer.SerializeToElement(result, JsonSerializerOptions.Web);
            Assert.Equal(code, feature.GetProperty("id").GetString());
            Assert.Equal("Feature", feature.GetProperty("type").GetString());
            var properties = feature.GetProperty("properties");
            Assert.Equal("CAOP2025", properties.GetProperty("dataset").GetString());
            foreach (var field in item.EnumerateObject())
                Assert.Equal(field.Value.GetString(), properties.GetProperty(field.Name).GetString());

            var geometry = feature.GetProperty("geometry");
            var source = wkt.Read(fields[6]);
            Assert.Equal("MultiPolygon", geometry.GetProperty("type").GetString());
            var components = geometry.GetProperty("coordinates");
            Assert.Equal(source.NumGeometries, components.GetArrayLength());
            var index = 0;
            foreach (var component in components.EnumerateArray())
            {
                var polygon = (Polygon)source.GetGeometryN(index++);
                Assert.Equal(polygon.NumInteriorRings + 1, component.GetArrayLength());
                parts++;
                holes += polygon.NumInteriorRings;
                var ringIndex = 0;
                foreach (var ring in component.EnumerateArray())
                {
                    var original = ringIndex == 0 ? polygon.Shell : polygon.Holes[ringIndex - 1];
                    AssertRing(code, ring, original.Coordinates, ringIndex == 0);
                    vertices += ring.GetArrayLength();
                    ringIndex++;
                }
            }
        }
        Assert.Null(reader.ReadLine());
        Assert.Equal((3392, 5, 3234522), (parts, holes, vertices));
    }

    private static void AssertRing(string code, JsonElement ring, Coordinate[] source, bool exterior)
    {
        Assert.Equal(source.Length, ring.GetArrayLength());
        Assert.True(source.Length >= 4);
        Assert.Equal(ring[0].GetRawText(), ring[source.Length - 1].GetRawText());
        var forward = true;
        var backward = true;
        double area = 0, lastX = 0, lastY = 0;
        var i = 0;
        foreach (var point in ring.EnumerateArray())
        {
            double x = point[0].GetDouble(), y = point[1].GetDouble();
            if (point.GetArrayLength() != 2 || x is < -9.7 or > -6 || y is < 36.8 or > 42.3)
                Assert.Fail($"Unexpected position for {code} at vertex {i}.");
            forward &= source[i].Y == x && source[i].X == y;
            backward &= source[^(i + 1)].Y == x && source[^(i + 1)].X == y;
            area += lastX * y - x * lastY;
            lastX = x;
            lastY = y;
            i++;
        }
        Assert.True(forward || backward, $"Vertex mismatch for {code}.");
        Assert.True(exterior ? area > 0 : area < 0, $"Incorrect ring orientation for {code}.");
    }
}
