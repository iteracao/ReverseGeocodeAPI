using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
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

    private static async Task<WebApplication> StartAsync(string? email, string? token, string environment = "Production")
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

    private static void Authorize(HttpClient client) =>
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Email}:{Token}")));

    [Theory]
    [InlineData("missing")]
    [InlineData("email")]
    [InlineData("token")]
    [InlineData("malformed")]
    [InlineData("empty-guid")]
    public async Task UnavailableCredentials_Return424WithoutAffectingPublicHealth(string scenario)
    {
        var email = scenario is "email" or "missing" ? null : Email;
        var token = scenario switch
        {
            "missing" => null,
            "token" => " ",
            "malformed" => "invalid",
            "empty-guid" => Guid.Empty.ToString(),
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
            using var feature = JsonDocument.Parse(await client.GetStringAsync($"/api/v1/parishes/{code}/geometry", Ct));
            var properties = feature.RootElement.GetProperty("properties");
            foreach (var field in item.EnumerateObject())
                Assert.Equal(field.Value.GetString(), properties.GetProperty(field.Name).GetString());
        }
        await AssertGeometry(client, "010935", 2, 0);
        await AssertGeometry(client, "010945", 1, 1);
        foreach (var (code, status, error) in new[] { ("123", 400, "invalid_dicofre"), ("999999", 404, "parish_not_found") })
        {
            using var response = await client.GetAsync($"/api/v1/parishes/{code}/geometry", Ct);
            Assert.Equal(status, (int)response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
            Assert.Equal(error, problem.RootElement.GetProperty("code").GetString());
        }
    }

    private static async Task AssertGeometry(HttpClient client, string code, int parts, int holes)
    {
        using var response = await client.GetAsync($"/api/v1/parishes/{code}/geometry", Ct);
        response.EnsureSuccessStatusCode();
        Assert.Equal("application/geo+json", response.Content.Headers.ContentType?.MediaType);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var feature = document.RootElement;
        Assert.Equal("Feature", feature.GetProperty("type").GetString());
        Assert.Equal(code, feature.GetProperty("id").GetString());
        Assert.Equal(code, feature.GetProperty("properties").GetProperty("dicofre").GetString());
        Assert.Equal("CAOP2025", feature.GetProperty("properties").GetProperty("dataset").GetString());
        var geom = feature.GetProperty("geometry");
        Assert.Equal("MultiPolygon", geom.GetProperty("type").GetString());
        var components = geom.GetProperty("coordinates").EnumerateArray().ToArray();
        Assert.Equal(parts, components.Length);
        Assert.Equal(holes, components.Sum(p => p.GetArrayLength() - 1));
        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Data", "CAOP2025", "freguesias.tsv.gz"));
        using var gzip = new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        string? row;
        do { row = reader.ReadLine(); } while (row != null && !row.StartsWith(code + "\t", StringComparison.Ordinal));
        Assert.NotNull(row);
        var original = new NetTopologySuite.IO.WKTReader().Read(row.Split('\t')[6]);
        for (var index = 0; index < components.Length; index++)
        {
            var poly = components[index];
            var source = (NetTopologySuite.Geometries.Polygon)original.GetGeometryN(index);
            var exterior = true;
            var ringIndex = 0;
            foreach (var ring in poly.EnumerateArray())
            {
                var coords = (exterior ? source.Shell : source.Holes[ringIndex - 1]).Coordinates;
                ringIndex++;
                var points = ring.EnumerateArray().ToArray();
                Assert.Equal(coords.Length, points.Length);
                Assert.Equal(points[0].GetRawText(), points[^1].GetRawText());
                double area = 0;
                for (var i = 1; i < points.Length; i++)
                {
                    var p = points[i-1];
                    var q = points[i];
                    var sourcePoint = coords[coords[1].Y == points[1][0].GetDouble() &&
                        coords[1].X == points[1][1].GetDouble() ? i : coords.Length - 1 - i];
                    Assert.Equal(sourcePoint.Y, q[0].GetDouble());
                    Assert.Equal(sourcePoint.X, q[1].GetDouble());
                    Assert.InRange(q[0].GetDouble(), -9.7, -6.0);
                    Assert.InRange(q[1].GetDouble(), 36.8, 42.3);
                    area += p[0].GetDouble() * q[1].GetDouble() - q[0].GetDouble() * p[1].GetDouble();
                }
                Assert.Equal(exterior, area > 0);
                exterior = false;
            }
        }
    }
}
