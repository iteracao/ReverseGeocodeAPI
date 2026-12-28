namespace ReverseGeocodeApi.Security;

internal static class ApiTokenFormat
{
    internal const string Symbols = "-_.~!@#$%&*+=?";
    internal const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789" + Symbols;
    internal const int MinimumLength = 32;
    internal const int GeneratedLength = 64;

    internal static string? Normalize(string? value)
    {
        if (value is null || value.Any(char.IsControl))
            return null;

        // Preserve the accepted GUID representations. All other keys must match exactly.
        if (Guid.TryParse(value, out var guid))
            return guid == Guid.Empty ? null : guid.ToString("D");

        return value.Length >= MinimumLength && value.All(Alphabet.Contains) ? value : null;
    }
}
