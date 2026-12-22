namespace ReverseGeocodeApi.Models;

public sealed record ParishFeature(string Id, ParishProperties Properties, ParishGeometry Geometry)
{
    public string Type => "Feature";
}

public sealed record ParishProperties(
    string Dataset, string? DatasetCreatedAtUtc, string Dicofre, string Freguesia, string Concelho, string Distrito);

/// <summary>GeoJSON Polygon or MultiPolygon in WGS 84 longitude, latitude order.</summary>
public sealed record ParishGeometry(string Type, object Coordinates);
