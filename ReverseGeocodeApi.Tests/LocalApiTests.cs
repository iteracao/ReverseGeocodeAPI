using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ReverseGeocodeApi.Extensions;
using ReverseGeocodeApi.Security;
using ReverseGeocodeApi.Services;

namespace ReverseGeocodeApi.Tests;

public sealed class LocalHost : IAsyncLifetime
{
    internal static string NewEmail() => Guid.NewGuid().ToString("N") + "@example.invalid";
    public string Email { get; } = NewEmail();
    public string Token { get; } = Guid.NewGuid().ToString();
    public WebApplication App { get; private set; } = null!;
    public HttpClient Client { get; private set; } = null!;
    public EditionLoader Loader => App.Services.GetRequiredService<EditionLoader>();

    internal static AuthenticationHeaderValue Basic(string email, string token) =>
        new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(email + ":" + token)));

    internal static IConfiguration Settings(string email, string token, string networks = "", string limit = "300") =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Local:Email"] = email, ["Local:Token"] = token,
            ["Local:AllowedNetworks"] = networks, ["Local:RequestsPerMinute"] = limit
        }).Build();

    public async ValueTask InitializeAsync() => await StartAsync(Path.Combine(AppContext.BaseDirectory, "Data"));

    internal async Task StartAsync(string data, string limit = "300")
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        App = LocalApplication.Build(builder, Settings(Email, Token, limit: limit), data);
        await App.StartAsync(TestContext.Current.CancellationToken);
        var server = App.GetTestServer();
        Client = new HttpClient(server.CreateHandler(ctx => ctx.Connection.RemoteIpAddress = IPAddress.Loopback))
        {
            BaseAddress = new Uri("https://localhost")
        };
        Client.DefaultRequestHeaders.Authorization = Basic(Email, Token);
    }

    public async Task<EditionState> WaitAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        while (Loader.State.Status == "loading") await Task.Delay(50, timeout.Token);
        return Loader.State;
    }

    public async ValueTask DisposeAsync()
    {
        Client?.Dispose();
        if (App is not null) await App.DisposeAsync();
    }
}

public sealed class LocalApiTests(LocalHost host) : IClassFixture<LocalHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Reverse = "/api/v1/reverse-geocode";
    private const string List = "/api/v1/parishes";

    private async Task<JsonElement> Get(string path, int status = 200)
    {
        using var response = await host.Client.GetAsync(path, Ct);
        Assert.Equal(status, (int)response.StatusCode);
        if (status >= 400) Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        if (status == 200 && path.StartsWith("/api/", StringComparison.Ordinal))
        {
            Assert.Equal("CAOP2025", Assert.Single(response.Headers.GetValues("X-CAOP-Dataset")));
            Assert.Equal("2025-12-31", Assert.Single(response.Headers.GetValues("X-CAOP-Reference-Date")));
        }
        if (path.EndsWith("/geometry", StringComparison.Ordinal) && status == 200)
            Assert.Equal("application/geo+json", response.Content.Headers.ContentType?.MediaType);
        return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(Ct));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("bad-email")]
    [InlineData("bad-token")]
    [InlineData("bad-base64")]
    public async Task CredentialsRequired(string scenario)
    {
        using var client = new HttpClient(host.App.GetTestServer().CreateHandler(c =>
            c.Connection.RemoteIpAddress = IPAddress.Loopback)) { BaseAddress = host.Client.BaseAddress };
        client.DefaultRequestHeaders.Authorization = scenario switch
        {
            "missing" => null,
            "bad-email" => LocalHost.Basic(LocalHost.NewEmail(), host.Token),
            "bad-token" => LocalHost.Basic(host.Email, Guid.NewGuid().ToString()),
            _ => new AuthenticationHeaderValue("Basic", "!")
        };
        foreach (var route in new[] { List, Reverse, List + "/060225/geometry", "/health", "/health/ready" })
        {
            using var response = await client.GetAsync(route, Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("Basic", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
            var body = await response.Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain(host.Token, body);
            Assert.DoesNotContain(host.Email, body);
        }
    }

    [Fact]
    public async Task TransportAndNetworkRestrictionsPrecedeAuthentication()
    {
        using var plain = await host.Client.GetAsync("http://localhost/health", Ct);
        Assert.Equal(HttpStatusCode.Forbidden, plain.StatusCode);
        using var other = new HttpClient(host.App.GetTestServer().CreateHandler(c =>
            c.Connection.RemoteIpAddress = IPAddress.IPv6None)) { BaseAddress = host.Client.BaseAddress };
        other.DefaultRequestHeaders.Authorization = LocalHost.Basic(host.Email, host.Token);
        other.DefaultRequestHeaders.Add("X-Forwarded-For", IPAddress.Loopback.ToString());
        using var denied = await other.GetAsync("/health", Ct);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [Fact]
    public void ConfigurationFailsClosed()
    {
        Assert.Throws<InvalidOperationException>(() => new LocalAccess(LocalHost.Settings("", host.Token)));
        Assert.Throws<InvalidOperationException>(() => new LocalAccess(LocalHost.Settings("invalid", host.Token)));
        Assert.Throws<InvalidOperationException>(() => new LocalAccess(LocalHost.Settings(host.Email, "")));
        Assert.Throws<InvalidOperationException>(() => new LocalAccess(LocalHost.Settings(host.Email, Guid.Empty.ToString())));
        Assert.Throws<InvalidOperationException>(() => new LocalAccess(LocalHost.Settings(host.Email, host.Token, limit:"0")));
        Assert.Throws<FormatException>(() => new LocalAccess(LocalHost.Settings(host.Email, host.Token, "invalid")));
        Assert.Throws<InvalidOperationException>(() => new LocalAccess(LocalHost.Settings(host.Email, host.Token, IPAddress.Any + "/0")));
        var local = new LocalAccess(LocalHost.Settings(host.Email, host.Token, IPAddress.Loopback + "/32"));
        Assert.True(local.Allows(IPAddress.Loopback.MapToIPv6()));
        Assert.False(local.Allows(IPAddress.IPv6Loopback));
        Assert.False(local.Allows(null));
    }

    [Fact]
    public async Task ActiveDatasetMatchesAllContracts()
    {
        Assert.Equal("ready", (await host.WaitAsync()).Status);
        var health = await Get("/health/ready");
        Assert.True(health.GetProperty("ready").GetBoolean());
        Assert.Equal(3049, health.GetProperty("records").GetInt32());
        var list = await Get(List);
        Assert.Equal(3, list.EnumerateObject().Count());
        var items = list.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(3049, list.GetProperty("count").GetInt32());
        Assert.Equal(3049, items.Length);
        Assert.Equal(3049, items.Select(x => x.GetProperty("dicofre").GetString()).Distinct().Count());
        Assert.All(items, item =>
        {
            Assert.Equal(4, item.EnumerateObject().Count());
            foreach (var field in new[] { "dicofre", "freguesia", "concelho", "distrito" })
                Assert.Equal(JsonValueKind.String, item.GetProperty(field).ValueKind);
        });
        Assert.Contains(items, item => item.GetProperty("freguesia").GetString()!.Length > 50);
        var hit = await Get(Reverse + "?lat=40.3479&lon=-8.5941");
        Assert.Equal(8, hit.EnumerateObject().Count());
        Assert.Equal("060225", hit.GetProperty("dicofre").GetString());
        Assert.Equal("Cantanhede", hit.GetProperty("freguesia").GetString());
        Assert.Equal("Cantanhede", hit.GetProperty("descricao").GetString());
        Assert.Equal("Coimbra", hit.GetProperty("distrito").GetString());
        Assert.Equal(4176.01, hit.GetProperty("areaHa").GetDouble());
        Assert.Equal(health.GetProperty("datasetCreatedAtUtc").GetString(), hit.GetProperty("datasetCreatedAtUtc").GetString());
        var item = items.Single(x => x.GetProperty("dicofre").GetString() == "060225");
        var feature = await Get(List + "/060225/geometry");
        var props = feature.GetProperty("properties");
        foreach (var obj in new[] { list, health, hit, props })
            Assert.Equal("CAOP2025", obj.GetProperty("dataset").GetString());
        foreach (var property in item.EnumerateObject())
        {
            Assert.Equal(property.Value.GetString(), hit.GetProperty(property.Name).GetString());
            Assert.Equal(property.Value.GetString(), props.GetProperty(property.Name).GetString());
        }
        Assert.Equal("2025-12-31", props.GetProperty("referenceDate").GetString());
        Assert.Equal("Feature", feature.GetProperty("type").GetString());
        Assert.Equal("0302FA", (await Get(List + "/0302FA/geometry")).GetProperty("id").GetString());
    }

    [Theory]
    [InlineData("010935", 2, 0)]
    [InlineData("010945", 1, 1)]
    public async Task RealMultiPolygonPreservesIslandsHolesAndAxisOrder(string code, int parts, int holes)
    {
        await host.WaitAsync();
        var geom = (await Get(List + "/" + code + "/geometry")).GetProperty("geometry");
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

    [Theory]
    [InlineData("", 400, "missing_lat")]
    [InlineData("?lat=40", 400, "missing_lon")]
    [InlineData("?lat=NaN&lon=0", 400, "invalid_lat_range")]
    [InlineData("?lat=95&lon=0", 400, "invalid_lat_range")]
    [InlineData("?lat=40&lon=Infinity", 400, "invalid_lon_range")]
    [InlineData("?lat=40&lon=-190", 400, "invalid_lon_range")]
    [InlineData("?lat=40&lon=bad", 400, "invalid_lon_range")]
    [InlineData("?lat=0&lon=0", 404, "outside_portugal")]
    public async Task ReverseErrors(string query, int status, string code)
    {
        await host.WaitAsync();
        var problem = await Get(Reverse + query, status);
        Assert.Equal(code, problem.GetProperty("code").GetString());
        Assert.Equal("api", problem.GetProperty("category").GetString());
        Assert.True(problem.TryGetProperty("traceId", out _));
    }

    [Fact]
    public async Task MissingParishAndMalformedCodeAreDifferent()
    {
        await host.WaitAsync();
        Assert.Equal("parish_not_found", (await Get(List + "/999999/geometry", 404)).GetProperty("code").GetString());
        Assert.Equal("invalid_dicofre", (await Get(List + "/123/geometry", 400)).GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/login.html")]
    [InlineData("/tokens.html")]
    [InlineData("/auth/client-token")]
    [InlineData("/swagger/index.html")]
    [InlineData("/api/v1/datasets")]
    public async Task CloudRoutesAreAbsent(string path)
    {
        using var response = await host.Client.GetAsync(path, Ct);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task UnavailableEditionReturnsLiveButNotReady()
    {
        await using var missing = new LocalHost();
        await missing.StartAsync(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N")), "5");
        Assert.Equal("failed", (await missing.WaitAsync()).Status);
        using var live = await missing.Client.GetAsync("/health", Ct);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        foreach (var path in new[] { "/health/ready", List, Reverse, List + "/060225/geometry" })
        {
            using var response = await missing.Client.GetAsync(path, Ct);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        }
        using var exceeded = await missing.Client.GetAsync("/health", Ct);
        Assert.Equal(HttpStatusCode.TooManyRequests, exceeded.StatusCode);
        Assert.NotNull(exceeded.Headers.RetryAfter);
    }
}
