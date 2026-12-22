using System.Text.Json;
using NetTopologySuite.Geometries;
using ReverseGeocodeApi.Models;

namespace ReverseGeocodeApi.Services;

// Write coordinates directly from the indexed shape without allocating a second coordinate tree.
public sealed class ParishFeature(string dataset, DateOnly referenceDate, Parish parish, Geometry geometry) : IResult
{
    public async Task ExecuteAsync(HttpContext context)
    {
        context.Response.ContentType = "application/geo+json";
        await using var json = new Utf8JsonWriter(context.Response.BodyWriter);
        json.WriteStartObject();
        json.WriteString("type", "Feature");
        json.WriteString("id", parish.Dicofre);
        json.WriteStartObject("properties");
        json.WriteString("dataset", dataset);
        json.WriteString("referenceDate", referenceDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        json.WriteString("dicofre", parish.Dicofre);
        json.WriteString("freguesia", parish.Freguesia);
        json.WriteString("concelho", parish.Concelho);
        json.WriteString("distrito", parish.Distrito);
        json.WriteEndObject();
        json.WriteStartObject("geometry");
        json.WriteString("type", geometry.GeometryType);
        json.WritePropertyName("coordinates");
        if (geometry is Polygon polygon)
        {
            WritePolygon(json, polygon);
        }
        else
        {
            json.WriteStartArray();
            for (var i = 0; i < geometry.NumGeometries; i++)
                WritePolygon(json, (Polygon)geometry.GetGeometryN(i));
            json.WriteEndArray();
        }
        json.WriteEndObject();
        json.WriteEndObject();
        await json.FlushAsync(context.RequestAborted);
    }

    private static void WritePolygon(Utf8JsonWriter json, Polygon polygon)
    {
        json.WriteStartArray();
        WriteRing(json, polygon.Shell, true);
        foreach (var hole in polygon.Holes) WriteRing(json, hole, false);
        json.WriteEndArray();
    }

    private static void WriteRing(Utf8JsonWriter json, LinearRing ring, bool exterior)
    {
        var sequence = ring.CoordinateSequence;
        var reverse = ring.IsCCW != exterior;
        json.WriteStartArray();
        for (var i = 0; i < sequence.Count; i++)
        {
            var index = reverse ? sequence.Count - 1 - i : i;
            json.WriteStartArray();
            json.WriteNumberValue(sequence.GetX(index));
            json.WriteNumberValue(sequence.GetY(index));
            json.WriteEndArray();
        }
        json.WriteEndArray();
    }
}
