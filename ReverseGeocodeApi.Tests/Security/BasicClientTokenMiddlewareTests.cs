using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ReverseGeocodeApi.Extensions;
using ReverseGeocodeApi.Security;

namespace ReverseGeocodeApi.Tests.Security;

public sealed class BasicClientTokenMiddlewareTests
{
    private readonly ITestOutputHelper _output;

    public BasicClientTokenMiddlewareTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task MissingHeader_Returns401_WithExpectedProblemCode()
    {
        var store = new StubTokenStore();
        var middleware = CreateMiddleware(_ => Task.CompletedTask);
        var ctx = CreateContext();

        await middleware.InvokeAsync(ctx, store, new ProblemFactory());

        Assert.Equal(StatusCodes.Status401Unauthorized, ctx.Response.StatusCode);
        var code = await ReadProblemCodeAsync(ctx);
        _output.WriteLine($"Status: {ctx.Response.StatusCode}, Code: {code}");
        Assert.Equal("auth_missing_header", code);
    }

    [Fact]
    public async Task BadEncoding_Returns401_WithExpectedProblemCode()
    {
        var store = new StubTokenStore();
        var middleware = CreateMiddleware(_ => Task.CompletedTask);
        var ctx = CreateContext();
        ctx.Request.Headers.Authorization = "Basic ###notbase64###";

        await middleware.InvokeAsync(ctx, store, new ProblemFactory());

        Assert.Equal(StatusCodes.Status401Unauthorized, ctx.Response.StatusCode);
        var code = await ReadProblemCodeAsync(ctx);
        _output.WriteLine($"Status: {ctx.Response.StatusCode}, Code: {code}");
        Assert.Equal("auth_invalid_basic", code);
    }

    [Fact]
    public async Task InvalidGuid_Returns401_WithExpectedProblemCode()
    {
        var store = new StubTokenStore();
        var middleware = CreateMiddleware(_ => Task.CompletedTask);
        var ctx = CreateContext();

        var invalidPair = "user@example.com:not-a-guid";
        ctx.Request.Headers.Authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(invalidPair));

        await middleware.InvokeAsync(ctx, store, new ProblemFactory());

        Assert.Equal(StatusCodes.Status401Unauthorized, ctx.Response.StatusCode);
        var code = await ReadProblemCodeAsync(ctx);
        _output.WriteLine($"Status: {ctx.Response.StatusCode}, Code: {code}");
        Assert.Equal("auth_invalid_basic", code);
    }

    [Fact]
    public async Task ValidCredentials_SetsUserAndCallsNext()
    {
        var store = new StubTokenStore { IsValidResult = true };
        var nextCalled = false;
        var middleware = CreateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        var ctx = CreateContext();
        var guid = Guid.NewGuid();
        var pair = $"user@example.com:{guid}";
        ctx.Request.Headers.Authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(pair));

        await middleware.InvokeAsync(ctx, store, new ProblemFactory());
        _output.WriteLine($"Next called: {nextCalled}, Email: {ctx.User.FindFirstValue(ClaimTypes.Email)}, TouchCalled: {store.TouchCalled}");

        Assert.True(nextCalled);
        Assert.Equal("user@example.com", ctx.User.FindFirstValue(ClaimTypes.Email));
        Assert.True(store.TouchCalled);
    }

    [Fact]
    public async Task ClientLimit_RejectsRequestWithoutLoggingToken()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var logger = new CaptureLogger();
        var problems = new ProblemFactory();
        var limiter = new PostAuthClientRateLimitMiddleware(_ => Task.CompletedTask, logger, cache);
        var middleware = CreateMiddleware(ctx => limiter.InvokeAsync(ctx, problems));
        var store = new StubTokenStore { IsValidResult = true };
        var token = Guid.NewGuid();
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes($"user@example.com:{token}"));

        for (var i = 1; i <= 101; i++)
        {
            var ctx = CreateContext();
            ctx.Request.Headers.Authorization = "Basic " + encoded;
            await middleware.InvokeAsync(ctx, store, problems);
            Assert.DoesNotContain(ctx.User.Claims, claim => claim.Value.Contains(token.ToString()));
            var key = Assert.IsType<string>(ctx.Items[HttpContextItemKeys.ApiRateLimitKey]);
            Assert.DoesNotContain(token.ToString(), key);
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
        Assert.DoesNotContain(token.ToString(), message);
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

    private static BasicClientTokenMiddleware CreateMiddleware(RequestDelegate next)
    {
        return new BasicClientTokenMiddleware(
            next,
            NullLogger<BasicClientTokenMiddleware>.Instance,
            new MemoryCache(new MemoryCacheOptions()));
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

    private sealed class StubTokenStore : IClientTokenStore
    {
        public bool IsValidResult { get; set; }
        public bool TouchCalled { get; private set; }

        public Task<Guid> IssueAsync(string email, CancellationToken ct = default)
            => Task.FromResult(Guid.NewGuid());

        public Task<bool> IsValidAsync(string email, Guid token, CancellationToken ct = default)
            => Task.FromResult(IsValidResult);

        public Task TouchAsync(string email, Guid token, CancellationToken ct = default)
        {
            TouchCalled = true;
            return Task.CompletedTask;
        }

        public Task RevokeAsync(string email, Guid token, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task<Guid?> TryGetAsync(string email, CancellationToken ct = default)
            => Task.FromResult<Guid?>(null);
    }
}

