using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using ReverseGeocodeApi.Models;
using ReverseGeocodeApi.Security;
using ReverseGeocodeApi.Services;
using Serilog;

namespace ReverseGeocodeApi.Extensions;

public static class LocalApplication
{
    public static WebApplication Build(WebApplicationBuilder builder, IConfiguration settings, string dataRoot)
    {
        builder.Logging.ClearProviders();
        var access = new LocalAccess(settings);
        var edition = new EditionLoader(CaopOptions.FromConfiguration(settings), dataRoot);
        builder.Services.AddSingleton(edition);
        builder.Services.AddHostedService(sp => sp.GetRequiredService<EditionLoader>());
        builder.Services.AddRateLimiter(options =>
        {
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
                RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress!.ToString(),
                    _ => new FixedWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromMinutes(1), PermitLimit = access.RequestsPerMinute,
                        QueueLimit = 0, AutoReplenishment = true
                    }));
            options.OnRejected = (rejection, _) =>
            {
                var ctx = rejection.HttpContext;
                ctx.Response.Headers.RetryAfter = "60";
                return new ValueTask(ApiErrors.Problem(ctx, 429, "rate_limit_ip_exceeded",
                    "Rate limit exceeded. Please retry later.").ExecuteAsync(ctx));
            };
        });

        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            try
            {
                if (!context.Request.IsHttps || !access.Allows(context.Connection.RemoteIpAddress))
                {
                    await ApiErrors.Problem(context, 403, "access_denied", "HTTPS and an allowed network are required.")
                        .ExecuteAsync(context);
                    return;
                }
                await next(context);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Log.Error("Request failed ({FailureKind})", ex.GetType().Name);
                if (context.Response.HasStarted) { context.Abort(); return; }
                await ApiErrors.Problem(context, 500, "internal_error", "An unexpected error occurred.")
                    .ExecuteAsync(context);
            }
            finally
            {
                var operation = context.GetEndpoint()?.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName ?? "unknown";
                Log.Information("{Operation} returned {StatusCode}", operation, context.Response.StatusCode);
            }
        });
        app.UseRateLimiter();
        app.Use(access.Authenticate);
        app.UseStatusCodePages(ctx => ApiErrors.Problem(ctx.HttpContext, ctx.HttpContext.Response.StatusCode,
            "route_unavailable", "Route or method unavailable.").ExecuteAsync(ctx.HttpContext));
        app.MapLocalApi();
        return app;
    }
}
