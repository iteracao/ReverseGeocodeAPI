using System.Threading.RateLimiting;
using ReverseGeocodeApi.Extensions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using ReverseGeocodeApi.Models;

namespace ReverseGeocodeApi.Security;

public sealed class PostAuthClientRateLimitMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<PostAuthClientRateLimitMiddleware> _logger;
    private readonly IMemoryCache _cache;
    private readonly int _clientLimit;

    public PostAuthClientRateLimitMiddleware(
        RequestDelegate next,
        ILogger<PostAuthClientRateLimitMiddleware> logger,
        IMemoryCache cache,
        IOptions<RateLimitingOptions> limits)
    {
        _next = next;
        _logger = logger;
        _cache = cache;
        _clientLimit = limits.Value.RequestsPerClientPerMinute;
    }

    public async Task InvokeAsync(HttpContext ctx, ProblemFactory problemFactory)
    {
        if (ctx.Items[HttpContextItemKeys.ApiRateLimitKey] is not string key)
        {
            await _next(ctx);
            return;
        }

        var limiter = GetOrCreateLimiter(key);

        using var lease = await limiter.AcquireAsync(permitCount: 1, cancellationToken: ctx.RequestAborted);
        if (lease.IsAcquired)
        {
            await _next(ctx);
            return;
        }

        _logger.LogWarning(
            "Post-auth client rate limit exceeded for {Method} {Path}",
            ctx.Request.Method,
            ctx.Request.Path);

        if (ctx.Response.HasStarted)
            return;

        ctx.Response.Headers["Retry-After"] = "60";
        await problemFactory.WriteAsync(
            ctx,
            StatusCodes.Status429TooManyRequests,
            "Too many requests",
            "Per-client rate limit exceeded. Please retry later.",
            "platform",
            "rate_limit_client_exceeded",
            ctx.RequestAborted);
    }

    private FixedWindowRateLimiter GetOrCreateLimiter(string key)
    {
        return _cache.GetOrCreate($"post-auth-limiter:{key}", entry =>
        {
            entry.SlidingExpiration = TimeSpan.FromHours(2);
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromDays(1);
            entry.RegisterPostEvictionCallback(static (_, value, _, _) =>
            {
                (value as IDisposable)?.Dispose();
            });

            return new FixedWindowRateLimiter(new FixedWindowRateLimiterOptions
            {
                PermitLimit = _clientLimit,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            });
        })!;
    }
}
