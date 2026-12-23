using System.Diagnostics;
using Microsoft.AspNetCore.HttpOverrides;
using ReverseGeocodeApi.Security;

namespace ReverseGeocodeApi.Extensions;

public static class WebApplicationExtensions
{
    public static WebApplication UseReverseGeocodePipeline(this WebApplication app)
    {
        if (app.Environment.IsDevelopment())
        {
            app.UseDeveloperExceptionPage();
        }
        else
        {
            app.UseExceptionHandler("/error");
        }

        // The host owns transport policy. Preserve the protocol chosen by the API client.
        app.UseForwardedHeaders(new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            KnownProxies = { System.Net.IPAddress.Loopback, System.Net.IPAddress.IPv6Loopback }
        });

        app.Use(async (ctx, next) =>
        {
            ctx.Response.Headers["X-Frame-Options"] = "DENY";
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            ctx.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";

            if ((!ctx.Request.Path.StartsWithSegments("/swagger")) && (!ctx.Request.Path.StartsWithSegments("/api")))
            {
                ctx.Response.Headers["Content-Security-Policy"] =
                    "default-src 'self'; base-uri 'self'; object-src 'none'; frame-ancestors 'none'; " +
                    "img-src 'self' data:; font-src 'self' data:; connect-src 'self'; " +
                    "style-src 'self'; script-src 'self';";
            }

            await next();
        });

        if (app.Environment.IsDevelopment())
        {
            app.UseSwagger();
            app.UseSwaggerUI(options =>
            {
                options.DocumentTitle = "Reverse Geocode API";
                options.SwaggerEndpoint("./v1/swagger.json", "Reverse Geocode API v1");
            });
        }

        app.Use(async (ctx, next) =>
        {
            var logger = ctx.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger("RequestLogging");

            var sw = Stopwatch.StartNew();
        
            try
            {
                await next();
                sw.Stop();

                logger.LogInformation(
                    "HTTP {Method} {Path} responded {StatusCode} in {ElapsedMs:0.0000} ms",
                    ctx.Request.Method,
                    ctx.Request.Path,
                    ctx.Response.StatusCode,
                    sw.Elapsed.TotalMilliseconds);
            }
            catch (Exception ex)
            {
                sw.Stop();

                logger.LogError(
                    ex,
                    "HTTP {Method} {Path} failed after {ElapsedMs:0.0000} ms",
                    ctx.Request.Method,
                    ctx.Request.Path,
                    sw.Elapsed.TotalMilliseconds);

                throw;
            }
        });

        app.UseWhen(ctx => ctx.Request.Path.StartsWithSegments("/api"), apiBranch =>
        {
            apiBranch.UseRateLimiter();
            apiBranch.UseMiddleware<BasicClientTokenMiddleware>();
            apiBranch.UseMiddleware<PostAuthClientRateLimitMiddleware>();
            apiBranch.Use(async (ctx, next) =>
            {
                try { await next(); }
                catch (InvalidDataException) when (!ctx.Response.HasStarted)
                {
                    await InternalError(ctx).ExecuteAsync(ctx);
                }
            });
        });

        app.UseAuthorization();

        return app;
    }

    public static WebApplication MapReverseGeocodeEndpoints(this WebApplication app)
    {
        app.MapControllers();

        if (app.Environment.IsDevelopment())
        {
            app.MapGet("/", (HttpContext ctx) => Results.Redirect($"{ctx.Request.PathBase}/swagger/index.html"))
                .ExcludeFromDescription();
        }

        app.MapGet("/health", (Services.CaopDatasetService datasetService) =>
        {
            var loaded = datasetService.IsLoaded;

            return Results.Ok(new
            {
                status = loaded ? "ok" : "starting",
                dataset = datasetService.ActiveDatasetName,
                loaded,
                records = datasetService.LoadedRecordCount,
                datasetCreatedAtUtc = datasetService.LoadedDatasetCreatedAtUtc,
                timeUtc = DateTime.UtcNow
            });
        });

        app.MapMethods("/error", new[] { "GET", "POST", "PUT", "DELETE", "PATCH", "HEAD", "OPTIONS" }, InternalError);

        return app;
    }

    private static IResult InternalError(HttpContext ctx) =>
        ctx.RequestServices.GetRequiredService<ProblemFactory>().CreateResult(
            ctx,
            StatusCodes.Status500InternalServerError,
            "Unexpected error",
            "An unexpected error occurred while processing the request.",
            "platform",
            "internal_error");
}
