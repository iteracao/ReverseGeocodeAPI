namespace ReverseGeocodeApi.Models;

/// <summary>GeoJSON Feature for one parish.</summary>
/// <param name="Id">DICOFRE code as a string.</param>
/// <param name="Properties">CAOP edition and administrative names.</param>
/// <param name="Geometry">Complete parish boundary, including all parts and holes.</param>
public sealed record ParishFeature(string Id, ParishProperties Properties, ParishGeometry Geometry)
{
    /// <summary>Always Feature.</summary>
    public string Type => "Feature";
}

/// <summary>Parish and dataset information.</summary>
/// <param name="Dataset">Active CAOP edition.</param>
/// <param name="DatasetCreatedAtUtc">Export timestamp in UTC, if available.</param>
/// <param name="Dicofre">Parish code. Preserve leading zeros and letters.</param>
/// <param name="Freguesia">Parish name.</param>
/// <param name="Concelho">Municipality name.</param>
/// <param name="Distrito">District name.</param>
public sealed record ParishProperties(
    string Dataset, string? DatasetCreatedAtUtc, string Dicofre, string Freguesia, string Concelho, string Distrito);

/// <summary>GeoJSON boundary in WGS 84.</summary>
/// <param name="Type">Polygon or MultiPolygon.</param>
/// <param name="Coordinates">Closed rings of [longitude, latitude] pairs, grouped by polygon for MultiPolygon.</param>
public sealed record ParishGeometry(string Type, object Coordinates);
