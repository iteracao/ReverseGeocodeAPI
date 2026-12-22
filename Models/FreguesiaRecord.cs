namespace ReverseGeocodeApi.Models;

using NetTopologySuite.Geometries;

public class FreguesiaRecord
{
    internal static bool IsValidCode(string code) =>
        System.Text.RegularExpressions.Regex.IsMatch(code, @"\A[0-9]{4}[0-9A-Z]{2}\z");

    public string Dicofre { get; set; } = "";
    public string Freguesia { get; set; } = "";
    public string Concelho { get; set; } = "";
    public string Distrito { get; set; } = "";
    public double AreaHa { get; set; }
    public string Descricao { get; set; } = "";

    public Geometry Geometry { get; set; } = default!;

    /// <summary>
    /// Cached bounding box (envelope) for quick pre-filtering.
    /// </summary>
    public Envelope Envelope { get; set; } = default!;
}
