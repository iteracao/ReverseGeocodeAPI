using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using ReverseGeocodeApi.Extensions;

namespace ReverseGeocodeApi.Security;

public sealed class LocalAccess
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly byte[] _credential;
    private readonly IPNetwork[] _networks;
    public int RequestsPerMinute { get; }

    public LocalAccess(IConfiguration config)
    {
        var email = config["Local:Email"];
        var token = config["Local:Token"];
        if (string.IsNullOrWhiteSpace(email) || email.Length > 254 || email.Contains(':') ||
            !MailAddress.TryCreate(email, out var mailbox) || mailbox.Address != email ||
            email.Any(char.IsWhiteSpace) || string.IsNullOrWhiteSpace(token) ||
            token.Length is < 32 or > 256 || token.Any(c => c < 33 || c > 126) ||
            (Guid.TryParse(token, out var guid) && guid == Guid.Empty))
            throw new InvalidOperationException("Invalid technical credentials.");

        _credential = Digest(email, token);
        _networks = (config["Local:AllowedNetworks"] ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(IPNetwork.Parse).ToArray();
        if (_networks.Any(network => network.PrefixLength == 0))
            throw new InvalidOperationException("Unrestricted networks are not allowed.");
        RequestsPerMinute = config.GetValue("Local:RequestsPerMinute", 300);
        if (RequestsPerMinute is < 1 or > 100000)
            throw new InvalidOperationException("Invalid request limit.");
    }

    private static byte[] Digest(string email, string token) =>
        SHA256.HashData(Utf8.GetBytes(email.ToLowerInvariant() + ":" + token));

    public bool Allows(IPAddress? remote)
    {
        if (remote is null) return false;
        if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
        return _networks.Length == 0 ? IPAddress.IsLoopback(remote) : _networks.Any(n => n.Contains(remote));
    }

    public async Task Authenticate(HttpContext context, RequestDelegate next)
    {
        var value = context.Request.Headers.Authorization.ToString();
        var error = Validate(value);
        if (error is null)
        {
            await next(context);
            return;
        }

        context.Response.Headers.WWWAuthenticate = "Basic realm=\"Local\", charset=\"UTF-8\"";
        await ApiErrors.Problem(context, 401, error, "Valid Basic credentials are required.").ExecuteAsync(context);
    }

    private string? Validate(string header)
    {
        if (!header.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)) return "auth_missing_header";
        if (header.Length > 2048) return "auth_invalid_basic";
        Span<byte> data = stackalloc byte[1536];
        if (!Convert.TryFromBase64Chars(header.AsSpan(6), data, out var count)) return "auth_invalid_basic";
        try
        {
            var pair = Utf8.GetString(data[..count]);
            var colon = pair.IndexOf(':');
            if (colon < 1 || colon == pair.Length - 1) return "auth_invalid_basic";
            var candidate = Digest(pair[..colon], pair[(colon + 1)..]);
            return CryptographicOperations.FixedTimeEquals(candidate, _credential) ? null : "auth_invalid_credentials";
        }
        catch (DecoderFallbackException)
        {
            return "auth_invalid_basic";
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }
}
