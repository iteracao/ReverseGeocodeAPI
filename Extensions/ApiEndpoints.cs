using System.Diagnostics;
using System.Globalization;
using ReverseGeocodeApi.Services;

namespace ReverseGeocodeApi.Extensions;

internal static class ApiErrors
{
    public static IResult Problem(HttpContext context, int status, string code, string detail) =>
        Results.Problem(statusCode: status, detail: detail,
            type: "urn:reverse-geocode:problem:" + code.Replace('_', '-'),
            instance: (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText?.Replace("{dicofre}", "%7Bdicofre%7D") ?? "/",
            extensions: new Dictionary<string, object?>
            {
                ["traceId"] = Activity.Current?.Id ?? context.TraceIdentifier,
                ["category"] = status is 400 or 404 ? "api" : "platform",
                ["code"] = code
            });
}

public static class ApiEndpoints
{
    public static void MapLocalApi(this WebApplication app)
    {
        app.MapGet("/health", (EditionLoader loader) => Health(loader.State, false)).WithName("health");
        app.MapGet("/health/ready", (EditionLoader loader) => Health(loader.State, true)).WithName("ready");
        var api = app.MapGroup("/api/v1");
        api.AddEndpointFilter(async (invocation, next) =>
        {
            var context = invocation.HttpContext;
            var active = context.RequestServices.GetRequiredService<EditionLoader>().State.Active;
            if (active == null)
                return ApiErrors.Problem(context, 503, "dataset_unavailable", "The geographic engine is not ready.");
            context.Items[typeof(CaopDatasetService)] = active;
            context.Response.Headers["X-CAOP-Dataset"] = active.Dataset;
            context.Response.Headers["X-CAOP-Reference-Date"] = active.ReferenceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return await next(invocation);
        });
        api.MapGet("/reverse-geocode", Reverse).WithName("reverse-geocode");
        api.MapGet("/parishes", (HttpContext http) => Results.Ok(Edition(http).Parishes)).WithName("parishes");
        api.MapGet("/parishes/{dicofre}/geometry", Geometry).WithName("geometry");
    }

    private static CaopDatasetService Edition(HttpContext context) =>
        (CaopDatasetService)context.Items[typeof(CaopDatasetService)]!;

    private static IResult Health(EditionState state, bool readiness)
    {
        var active = state.Active;
        return Results.Json(new
        {
            status = state.Status, live = true, ready = active != null,
            loaded = active != null, dataset = active?.Dataset, records = active?.Parishes.Count ?? 0,
            datasetCreatedAtUtc = active?.CreatedAtUtc, referenceDate = active?.ReferenceDate,
            version = typeof(ApiEndpoints).Assembly.GetName().Version!.ToString(3),
            timeUtc = DateTime.UtcNow
        }, statusCode: readiness && active is null ? 503 : 200);
    }

    private static IResult Geometry(HttpContext http, string dicofre)
    {
        if (!CaopDatasetService.IsCode(dicofre))
            return ApiErrors.Problem(http, 400, "invalid_dicofre", "Expected a six-character DICOFRE code.");
        return Edition(http).GeometryFor(dicofre) as IResult ??
            ApiErrors.Problem(http, 404, "parish_not_found", "The code does not exist in this edition.");
    }

    private static IResult Reverse(HttpContext http)
    {
        var lat = http.Request.Query["lat"];
        var lon = http.Request.Query["lon"];
        if (string.IsNullOrWhiteSpace(lat))
            return ApiErrors.Problem(http, 400, "missing_lat", "Missing required query parameter 'lat'.");
        if (string.IsNullOrWhiteSpace(lon))
            return ApiErrors.Problem(http, 400, "missing_lon", "Missing required query parameter 'lon'.");
        if (!double.TryParse(lat, NumberStyles.Float, CultureInfo.InvariantCulture, out var latitude)
            || !double.IsFinite(latitude) || latitude is < -90 or > 90)
            return ApiErrors.Problem(http, 400, "invalid_lat_range", "Latitude must be between -90 and 90.");
        if (!double.TryParse(lon, NumberStyles.Float, CultureInfo.InvariantCulture, out var longitude)
            || !double.IsFinite(longitude) || longitude is < -180 or > 180)
            return ApiErrors.Problem(http, 400, "invalid_lon_range", "Longitude must be between -180 and 180.");

        var result = Edition(http).ReverseGeocode(latitude, longitude);
        return result == null
            ? ApiErrors.Problem(http, 404, "outside_portugal", "No parish covered the coordinates.")
            : Results.Ok(result);
    }
}
