using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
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
            app.UseHsts();
        }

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
                options.SwaggerEndpoint("/swagger/v1/swagger.json", "Reverse Geocode API v1");
            });
        }

        app.UseHttpsRedirection();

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
        });

        app.UseAuthorization();

        var pageEmail = HtmlEncoder.Default.Encode(app.Configuration["Authentication:Email"]?.Trim() ?? "");
        var hasToken = Guid.TryParse(app.Configuration["Authentication:Token"], out var guid) && guid != Guid.Empty;
        var pageToken = app.Environment.IsDevelopment() && hasToken ? guid.ToString("D") : string.Empty;
        var tokenPlaceholder = hasToken ? "********" : "Not configured";

        app.Use(async (ctx, next) =>
        {
            if (!HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method))
            {
                await next();
                return;
            }

            var relativePath = ctx.Request.Path.Value switch
            {
                "/tokens.html" => "tokens.html",
                _ => null
            };

            if (relativePath is null)
            {
                await next();
                return;
            }

            var env = ctx.RequestServices.GetRequiredService<IWebHostEnvironment>();
            var htmlPath = Path.Combine(env.WebRootPath, relativePath);
            if (!File.Exists(htmlPath))
            {
                await next();
                return;
            }

            var cssVersion = ComputeAssetVersion(env.WebRootPath, "css", "portal.css");
            var jsVersion = ComputeAssetVersion(env.WebRootPath, "js", "portal.js");

            var html = await File.ReadAllTextAsync(htmlPath, Encoding.UTF8, ctx.RequestAborted);
            html = html
                .Replace("{{PORTAL_CSS_VERSION}}", cssVersion, StringComparison.Ordinal)
                .Replace("{{PORTAL_JS_VERSION}}", jsVersion, StringComparison.Ordinal);

            if (relativePath == "tokens.html")
            {
                html = html
                    .Replace("{{CLIENT_TOKEN}}", pageToken, StringComparison.Ordinal)
                    .Replace("{{TOKEN_PLACEHOLDER}}", tokenPlaceholder, StringComparison.Ordinal)
                    .Replace("{{CLIENT_EMAIL}}", pageEmail, StringComparison.Ordinal);
            }

            ctx.Response.ContentType = "text/html; charset=utf-8";
            ctx.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate, max-age=0";
            ctx.Response.Headers["Pragma"] = "no-cache";
            ctx.Response.Headers["Expires"] = "0";

            if (HttpMethods.IsHead(ctx.Request.Method))
            {
                return;
            }

            await ctx.Response.WriteAsync(html, ctx.RequestAborted);
        });

        // HTML is served only by the portal middleware.
        var staticTypes = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
        staticTypes.Mappings.Remove(".html");
        app.UseStaticFiles(new StaticFileOptions
        {
            ContentTypeProvider = staticTypes,
            OnPrepareResponse = ctx =>
            {
                var extension = Path.GetExtension(ctx.File.Name);
                var responseHeaders = ctx.Context.Response.Headers;

                if (string.Equals(extension, ".css", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(extension, ".js", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(extension, ".svg", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(extension, ".ico", StringComparison.OrdinalIgnoreCase))
                {
                    responseHeaders["Cache-Control"] = "public, max-age=60, immutable";
                    responseHeaders.Remove("Pragma");
                    responseHeaders.Remove("Expires");
                    return;
                }

                responseHeaders["Cache-Control"] = "no-store, no-cache, must-revalidate, max-age=0";
                responseHeaders["Pragma"] = "no-cache";
                responseHeaders["Expires"] = "0";
            }
        });

        return app;
    }

    public static WebApplication MapReverseGeocodeEndpoints(this WebApplication app)
    {
        app.MapControllers();

        app.MapGet("/", (HttpContext ctx) =>
        {
            ctx.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate, max-age=0";
            ctx.Response.Headers.Pragma = "no-cache";
            ctx.Response.Headers.Expires = "0";
            return Results.Redirect($"{ctx.Request.PathBase}/tokens.html");
        });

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

        app.MapMethods("/error", new[] { "GET", "POST", "PUT", "DELETE", "PATCH", "HEAD", "OPTIONS" }, (HttpContext ctx) =>
        {
            var problemFactory = ctx.RequestServices.GetRequiredService<ProblemFactory>();
            return problemFactory.CreateResult(
                ctx,
                StatusCodes.Status500InternalServerError,
                "Unexpected error",
                "An unexpected error occurred while processing the request.",
                "platform",
                "internal_error");
        });

        return app;
    }

    private static string ComputeAssetVersion(string webRootPath, params string[] pathSegments)
    {
        var assetPath = Path.Combine(new[] { webRootPath }.Concat(pathSegments).ToArray());
        using var stream = File.OpenRead(assetPath);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash[..8]).ToLowerInvariant();
    }
}
