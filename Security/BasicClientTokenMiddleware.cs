using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using ReverseGeocodeApi.Extensions;

namespace ReverseGeocodeApi.Security;

public sealed class BasicClientTokenMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<BasicClientTokenMiddleware> _logger;
    private readonly byte[]? _credentialHash;

    public BasicClientTokenMiddleware(
        RequestDelegate next,
        ILogger<BasicClientTokenMiddleware> logger,
        IConfiguration configuration)
    {
        _next = next;
        _logger = logger;
        // Conventional middleware is constructed once when the pipeline starts.
        var email = configuration["Authentication:Email"]?.Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(email) && !email.Contains(':') &&
            System.Net.Mail.MailAddress.TryCreate(email, out var address) && address.Address == email &&
            Guid.TryParse(configuration["Authentication:Token"], out var token) && token != Guid.Empty)
        {
            _credentialHash = CredentialHash(email, token);
        }
        else
        {
            _logger.LogWarning("API authentication is unavailable. Check the technical credentials and restart.");
        }
    }

    public async Task InvokeAsync(HttpContext ctx, ProblemFactory problemFactory)
    {
        if (_credentialHash is null)
        {
            await problemFactory.WriteAsync(
                ctx,
                StatusCodes.Status424FailedDependency,
                "Failed dependency",
                "API authentication is not configured.",
                "platform",
                "auth_not_configured",
                ctx.RequestAborted);
            return;
        }

        var header = ctx.Request.Headers.Authorization.ToString();

        if (string.IsNullOrWhiteSpace(header) || !header.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning(
                "API authorization header missing or not Basic for {Method} {Path}",
                ctx.Request.Method,
                ctx.Request.Path);

            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            ctx.Response.Headers.WWWAuthenticate = "Basic realm=\"ReverseGeocode API\"";
            await problemFactory.WriteAsync(
                ctx,
                StatusCodes.Status401Unauthorized,
                "Unauthorized",
                "Authorization header is missing or not using Basic authentication.",
                "platform",
                "auth_missing_header",
                ctx.RequestAborted);
            return;
        }

        string decoded;

        try
        {
            var encoded = header.Substring("Basic ".Length).Trim();
            decoded = Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
        }
        catch
        {
            _logger.LogWarning(
                "Invalid Basic token encoding for {Method} {Path}",
                ctx.Request.Method,
                ctx.Request.Path);

            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            ctx.Response.Headers.WWWAuthenticate = "Basic realm=\"ReverseGeocode API\"";
            await problemFactory.WriteAsync(
                ctx,
                StatusCodes.Status401Unauthorized,
                "Unauthorized",
                "Invalid Basic token encoding.",
                "platform",
                "auth_invalid_basic",
                ctx.RequestAborted);
            return;
        }

        var idx = decoded.IndexOf(':');
        if (idx <= 0)
        {
            _logger.LogWarning(
                "Invalid Basic token format for {Method} {Path}",
                ctx.Request.Method,
                ctx.Request.Path);

            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            ctx.Response.Headers.WWWAuthenticate = "Basic realm=\"ReverseGeocode API\"";
            await problemFactory.WriteAsync(
                ctx,
                StatusCodes.Status401Unauthorized,
                "Unauthorized",
                "Invalid Basic token format.",
                "platform",
                "auth_invalid_basic",
                ctx.RequestAborted);
            return;
        }

        var email = decoded[..idx].Trim().ToLowerInvariant();
        var guidText = decoded[(idx + 1)..].Trim();

        if (!Guid.TryParse(guidText, out var guid))
        {
            _logger.LogWarning(
                "Invalid GUID in Basic auth on {Method} {Path}",
                ctx.Request.Method,
                ctx.Request.Path);

            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            ctx.Response.Headers.WWWAuthenticate = "Basic realm=\"ReverseGeocode API\"";
            await problemFactory.WriteAsync(
                ctx,
                StatusCodes.Status401Unauthorized,
                "Unauthorized",
                "Invalid client token format.",
                "platform",
                "auth_invalid_basic",
                ctx.RequestAborted);
            return;
        }

        if (!CryptographicOperations.FixedTimeEquals(_credentialHash, CredentialHash(email, guid)))
        {
            _logger.LogWarning(
                "API authentication failed on {Method} {Path}",
                ctx.Request.Method,
                ctx.Request.Path);

            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            ctx.Response.Headers.WWWAuthenticate = "Basic realm=\"ReverseGeocode API\"";
            await problemFactory.WriteAsync(
                ctx,
                StatusCodes.Status401Unauthorized,
                "Unauthorized",
                "Invalid e-mail or client token.",
                "platform",
                "auth_invalid_credentials",
                ctx.RequestAborted);
            return;
        }

        // Keep the credential out of claims, cache keys and structured log properties.
        var clientKey = $"client:{email}:{Convert.ToHexString(SHA256.HashData(guid.ToByteArray()))}";
        ctx.Items[HttpContextItemKeys.ApiRateLimitKey] = clientKey;

        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, email),
            new(ClaimTypes.Email, email)
        };

        var identity = new ClaimsIdentity(claims, authenticationType: "BasicClientToken");
        ctx.User = new ClaimsPrincipal(identity);
        ctx.Items[HttpContextItemKeys.ClientEmail] = email;

        _logger.LogInformation(
            "API authentication succeeded on {Method} {Path}",
            ctx.Request.Method,
            ctx.Request.Path);

        await _next(ctx);
    }

    private static byte[] CredentialHash(string email, Guid token) =>
        SHA256.HashData(Encoding.UTF8.GetBytes($"{email}:{token:D}"));
}
