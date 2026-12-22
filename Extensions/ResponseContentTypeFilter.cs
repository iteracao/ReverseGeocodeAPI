using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.OpenApi;
using ReverseGeocodeApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace ReverseGeocodeApi.Extensions;

// Swagger combines all [Produces] formats on each response. Keep only the format for its model.
internal sealed class ResponseContentTypeFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        foreach (var response in context.ApiDescription.SupportedResponseTypes)
        {
            var status = response.StatusCode.ToString(CultureInfo.InvariantCulture);
            if (operation.Responses?.TryGetValue(status, out var entry) != true ||
                entry?.Content is not { Count: > 1 } content) continue;

            var format = response.Type == typeof(ProblemDetails) ? "application/problem+json"
                : response.Type == typeof(ParishFeature) ? "application/geo+json"
                : "application/json";

            if (!content.TryGetValue(format, out var media)) continue;
            content.Clear();
            content.Add(format, media);
        }
    }
}
