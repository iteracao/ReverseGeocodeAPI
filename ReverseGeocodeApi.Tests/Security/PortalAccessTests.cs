using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ReverseGeocodeApi.Extensions;

namespace ReverseGeocodeApi.Tests.Security;

public sealed class PortalAccessTests
{
    [Fact]
    public async Task TokenPage_RequiresSessionBeforeServingHtml()
    {
        var ct = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("reverse-geocode-portal-");
        try
        {
            var web = root.CreateSubdirectory("wwwroot");
            File.WriteAllText(Path.Combine(web.FullName, "tokens.html"), "Private {{PORTAL_JS_VERSION}}");
            File.WriteAllText(Path.Combine(web.CreateSubdirectory("css").FullName, "portal.css"), "body{}");
            File.WriteAllText(Path.Combine(web.CreateSubdirectory("js").FullName, "portal.js"), "void 0");

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                ContentRootPath = root.FullName,
                EnvironmentName = "Production"
            });
            builder.WebHost.UseTestServer();
            builder.Services.AddAuthentication();
            builder.Services.AddAuthorization();
            builder.Services.AddRateLimiter(_ => { });
            builder.Services.AddMemoryCache();
            await using var app = builder.Build();
            app.UseReverseGeocodePipeline();
            await app.StartAsync(ct);

            var server = app.GetTestServer();
            foreach (var method in new[] { "GET", "HEAD" })
            {
                foreach (var path in new[] { "/tokens.html", "/TOKENS.HTML" })
                {
                    var anonymous = await server.SendAsync(ctx =>
                    {
                        ctx.Request.Scheme = "https";
                        ctx.Request.Method = method;
                        ctx.Request.PathBase = "/service";
                        ctx.Request.Path = path;
                    }, ct);
                    Assert.Equal(StatusCodes.Status302Found, anonymous.Response.StatusCode);
                    Assert.Equal("/service/login.html", anonymous.Response.Headers.Location.ToString());
                    Assert.Contains("no-store", anonymous.Response.Headers.CacheControl.ToString());
                }
            }

            var signedIn = await server.SendAsync(ctx =>
            {
                ctx.Request.Scheme = "https";
                ctx.Request.Method = "GET";
                ctx.Request.Path = "/tokens.html";
                ctx.User = new ClaimsPrincipal(new ClaimsIdentity("test"));
            }, ct);
            Assert.Equal(StatusCodes.Status200OK, signedIn.Response.StatusCode);
            Assert.Contains("no-store", signedIn.Response.Headers.CacheControl.ToString());
            using var reader = new StreamReader(signedIn.Response.Body);
            var html = await reader.ReadToEndAsync(ct);
            Assert.StartsWith("Private ", html);
            Assert.DoesNotContain("{{", html);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
