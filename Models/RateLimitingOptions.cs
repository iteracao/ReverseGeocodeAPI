namespace ReverseGeocodeApi.Models;

public sealed class RateLimitingOptions
{
    // Preserve the original limits for installations using an older settings file.
    public int RequestsPerIpPerMinute { get; set; } = 300;
    public int RequestsPerClientPerMinute { get; set; } = 100;
}
