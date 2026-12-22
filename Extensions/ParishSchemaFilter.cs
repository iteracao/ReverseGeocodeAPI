using System.Text.Json.Nodes;
using Microsoft.OpenApi;
using ReverseGeocodeApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace ReverseGeocodeApi.Extensions;

internal sealed class ParishSchemaFilter : ISchemaFilter
{
    public void Apply(IOpenApiSchema schema, SchemaFilterContext context)
    {
        if (schema is not OpenApiSchema model) return;

        if (context.Type == typeof(ParishGeometry) && model.Properties?["coordinates"] is OpenApiSchema coordinates)
        {
            coordinates.OneOf =
            [
                context.SchemaGenerator.GenerateSchema(typeof(double[][][]), context.SchemaRepository),
                context.SchemaGenerator.GenerateSchema(typeof(double[][][][]), context.SchemaRepository)
            ];
        }

        if (context.Type == typeof(ParishFeature))
        {
            model.Example = JsonNode.Parse("""
                {
                  "type": "Feature",
                  "id": "000001",
                  "properties": {
                    "dataset": "CAOP2025", "datasetCreatedAtUtc": null, "dicofre": "000001",
                    "freguesia": "Example parish", "concelho": "Example municipality", "distrito": "Example district"
                  },
                  "geometry": {
                    "type": "Polygon",
                    "coordinates": [[[-8.60, 40.34], [-8.59, 40.34], [-8.59, 40.35], [-8.60, 40.34]]]
                  }
                }
                """);
        }
    }
}
