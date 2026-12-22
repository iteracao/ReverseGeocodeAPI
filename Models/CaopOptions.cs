namespace ReverseGeocodeApi.Models;

public sealed record CaopOptions(string ActiveDataset)
{
    public static CaopOptions FromConfiguration(IConfiguration configuration)
    {
        var name = configuration["Local:ActiveDataset"] ?? "CAOP2025";
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"\ACAOP[0-9]{4}(?:-[a-zA-Z0-9]+)?\z"))
            throw new InvalidOperationException("Invalid dataset identifier.");
        return new(name);
    }
}
