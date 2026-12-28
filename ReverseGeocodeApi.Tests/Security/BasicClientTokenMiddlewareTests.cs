using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ReverseGeocodeApi.Extensions;
using ReverseGeocodeApi.Models;
using ReverseGeocodeApi.Security;

namespace ReverseGeocodeApi.Tests.Security;

public sealed class BasicClientTokenMiddlewareTests
{
    private static readonly string Email = $"{Guid.NewGuid():N}@example.invalid";
    private static readonly Guid Token = Guid.NewGuid();
    private readonly ITestOutputHelper _output;

    public BasicClientTokenMiddlewareTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task MissingHeader_Returns401_WithExpectedProblemCode()
    {
        var middleware = CreateMiddleware(_ => Task.CompletedTask);
        var ctx = CreateContext();

        await middleware.InvokeAsync(ctx, new ProblemFactory());

        Assert.Equal(StatusCodes.Status401Unauthorized, ctx.Response.StatusCode);
        var code = await ReadProblemCodeAsync(ctx);
        _output.WriteLine($"Status: {ctx.Response.StatusCode}, Code: {code}");
        Assert.Equal("auth_missing_header", code);
    }

    [Fact]
    public async Task BadEncoding_Returns401_WithExpectedProblemCode()
    {
        var middleware = CreateMiddleware(_ => Task.CompletedTask);
        var ctx = CreateContext();
        ctx.Request.Headers.Authorization = "Basic ###notbase64###";

        await middleware.InvokeAsync(ctx, new ProblemFactory());

        Assert.Equal(StatusCodes.Status401Unauthorized, ctx.Response.StatusCode);
        var code = await ReadProblemCodeAsync(ctx);
        _output.WriteLine($"Status: {ctx.Response.StatusCode}, Code: {code}");
        Assert.Equal("auth_invalid_basic", code);
    }

    [Fact]
    public async Task ShortToken_Returns401_WithExpectedProblemCode()
    {
        var middleware = CreateMiddleware(_ => Task.CompletedTask);
        var ctx = CreateContext();

        var invalidPair = $"{Email}:not-a-guid";
        ctx.Request.Headers.Authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(invalidPair));

        await middleware.InvokeAsync(ctx, new ProblemFactory());

        Assert.Equal(StatusCodes.Status401Unauthorized, ctx.Response.StatusCode);
        var code = await ReadProblemCodeAsync(ctx);
        _output.WriteLine($"Status: {ctx.Response.StatusCode}, Code: {code}");
        Assert.Equal("auth_invalid_basic", code);
    }

    [Fact]
    public async Task ValidCredentials_SetsUserAndCallsNext()
    {
        var nextCalled = false;
        var middleware = CreateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        var ctx = CreateContext();
        var pair = $"{Email.ToUpperInvariant()}:{Token:B}";
        ctx.Request.Headers.Authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(pair));

        await middleware.InvokeAsync(ctx, new ProblemFactory());

        Assert.True(nextCalled);
        Assert.Equal(Email, ctx.User.FindFirstValue(ClaimTypes.Email));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClientLimit_RejectsRequestWithoutLoggingToken(bool useApiKey)
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var logger = new CaptureLogger();
        var problems = new ProblemFactory();
        var limiter = new PostAuthClientRateLimitMiddleware(_ => Task.CompletedTask, logger, cache,
            Options.Create(new RateLimitingOptions()));
        var token = useApiKey ? $"{Token:N}-_.~!@#$%&*+=?" : Token.ToString();
        var middleware = CreateMiddleware(ctx => limiter.InvokeAsync(ctx, problems), token);
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Email}:{token}"));

        for (var i = 1; i <= 101; i++)
        {
            var ctx = CreateContext();
            ctx.Request.Headers.Authorization = "Basic " + encoded;
            await middleware.InvokeAsync(ctx, problems);
            Assert.DoesNotContain(ctx.User.Claims, claim => claim.Value.Contains(token));
            var key = Assert.IsType<string>(ctx.Items[HttpContextItemKeys.ApiRateLimitKey]);
            Assert.DoesNotContain(token, key);
            if (i <= 100)
            {
                Assert.Equal(StatusCodes.Status200OK, ctx.Response.StatusCode);
                continue;
            }

            Assert.Equal(StatusCodes.Status429TooManyRequests, ctx.Response.StatusCode);
            Assert.Equal("rate_limit_client_exceeded", await ReadProblemCodeAsync(ctx));
            Assert.Equal("60", ctx.Response.Headers.RetryAfter.ToString());
        }

        var message = Assert.Single(logger.Messages);
        Assert.DoesNotContain(token, message);
        Assert.DoesNotContain(encoded, message);
    }

    private sealed class CaptureLogger : ILogger<PostAuthClientRateLimitMiddleware>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }

    private static BasicClientTokenMiddleware CreateMiddleware(RequestDelegate next, string? token = null)
    {
        return new BasicClientTokenMiddleware(
            next,
            NullLogger<BasicClientTokenMiddleware>.Instance,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Authentication:Email"] = Email,
                ["Authentication:Token"] = token ?? Token.ToString()
            }).Build());
    }

    private static DefaultHttpContext CreateContext()
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Method = HttpMethods.Get;
        ctx.Request.Path = "/api/v1/reverse-geocode";
        ctx.Response.Body = new MemoryStream();
        return ctx;
    }

    private static async Task<string?> ReadProblemCodeAsync(HttpContext ctx)
    {
        ctx.Response.Body.Position = 0;
        using var sr = new StreamReader(ctx.Response.Body, Encoding.UTF8, leaveOpen: true);
        var content = await sr.ReadToEndAsync(TestContext.Current.CancellationToken);

        using var doc = JsonDocument.Parse(content);
        return doc.RootElement.GetProperty("code").GetString();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IncorrectCredentials_KeepOriginalUnauthorizedContract(bool wrongEmail)
    {
        var ctx = CreateContext();
        var email = wrongEmail ? $"{Guid.NewGuid():N}@example.invalid" : Email;
        var token = wrongEmail ? Token : Guid.NewGuid();
        ctx.Request.Headers.Authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{email}:{token}"));
        var middleware = CreateMiddleware(_ => throw new InvalidOperationException());

        await middleware.InvokeAsync(ctx, new ProblemFactory());

        Assert.Equal(StatusCodes.Status401Unauthorized, ctx.Response.StatusCode);
        Assert.Equal("auth_invalid_credentials", await ReadProblemCodeAsync(ctx));
        Assert.Equal("Basic realm=\"ReverseGeocode API\"", ctx.Response.Headers.WWWAuthenticate.ToString());
    }
}
