namespace ReverseGeocodeApi.Controllers;

using Microsoft.AspNetCore.Mvc;
using ReverseGeocodeApi.Extensions;
using ReverseGeocodeApi.Models;
using ReverseGeocodeApi.Services;

/// <summary>
/// Provides reverse-geocoding endpoints backed by official CAOP freguesia boundaries.
/// </summary>
/// <remarks>
/// All endpoints under <c>/api/v1</c> require HTTP Basic authentication.
/// Use the configured technical e-mail as the Basic username and the configured GUID token as the Basic password.
/// Error responses use RFC 7807 Problem Details JSON with <c>category</c> and <c>code</c> extensions.
/// </remarks>
[ApiController]
[Route("api/v1")]
[Produces("application/json", "application/problem+json")]
[Tags("Reverse Geocode")]
public sealed class ReverseGeocodeController : ControllerBase
{
    private readonly Services.ICaopDatasetService _service;
    private readonly ILogger<ReverseGeocodeController> _logger;
    private readonly ProblemFactory _problemFactory;

    public ReverseGeocodeController(
        Services.ICaopDatasetService service,
        ILogger<ReverseGeocodeController> logger,
        ProblemFactory problemFactory)
    {
        _service = service;
        _logger = logger;
        _problemFactory = problemFactory;
    }

    /// <summary>
    /// Resolves decimal GPS coordinates to a mainland parish, municipality, district and DICOFRE code.
    /// </summary>
    /// <param name="lat">Required latitude in decimal degrees from -90 to 90. Example 40.3479.</param>
    /// <param name="lon">Required longitude in decimal degrees from -180 to 180. Example -8.5941.</param>
    /// <returns>The matched administrative division for the supplied coordinates.</returns>
    /// <response code="200">Matched parish, administrative names and area in hectares.</response>
    /// <response code="400">Missing or invalid coordinates (missing_lat, missing_lon, invalid_lat_range, invalid_lon_range).</response>
    /// <response code="401">Missing or invalid Basic credentials.</response>
    /// <response code="404">No mainland parish matched (outside_portugal).</response>
    /// <response code="424">Technical credentials unavailable at startup (auth_not_configured).</response>
    /// <response code="429">IP or client limit exceeded. Retry after 60 seconds.</response>
    [HttpGet("reverse-geocode")]
    [ProducesResponseType(typeof(ReverseGeocodeResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status424FailedDependency)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public IActionResult ReverseGeocode([FromQuery] double? lat, [FromQuery] double? lon)
    {

        if (lat is null)
        {
            _logger.LogWarning("Missing reverse geocode latitude");
            return _problemFactory.CreateActionResult(
                HttpContext,
                StatusCodes.Status400BadRequest,
                "Invalid request",
                "Missing required query parameter 'lat'.",
                "api",
                "missing_lat");
        }

        if (lon is null)
        {
            _logger.LogWarning("Missing reverse geocode longitude");
            return _problemFactory.CreateActionResult(
                HttpContext,
                StatusCodes.Status400BadRequest,
                "Invalid request",
                "Missing required query parameter 'lon'.",
                "api",
                "missing_lon");
        }

        if (!double.IsFinite(lat.Value))
        {
            _logger.LogWarning("Non-finite reverse geocode latitude");
            return _problemFactory.CreateActionResult(
                HttpContext,
                StatusCodes.Status400BadRequest,
                "Invalid latitude",
                "Query parameter 'lat' must be a finite number between -90 and 90.",
                "api",
                "invalid_lat_range");
        }

        if (lat is < -90 or > 90)
        {
            _logger.LogWarning("Invalid reverse geocode latitude");
            return _problemFactory.CreateActionResult(
                HttpContext,
                StatusCodes.Status400BadRequest,
                "Invalid latitude",
                "Query parameter 'lat' must be between -90 and 90.",
                "api",
                "invalid_lat_range");
        }

        if (!double.IsFinite(lon.Value))
        {
            _logger.LogWarning("Non-finite reverse geocode longitude");
            return _problemFactory.CreateActionResult(
                HttpContext,
                StatusCodes.Status400BadRequest,
                "Invalid longitude",
                "Query parameter 'lon' must be a finite number between -180 and 180.",
                "api",
                "invalid_lon_range");
        }

        if (lon is < -180 or > 180)
        {
            _logger.LogWarning("Invalid reverse geocode longitude");
            return _problemFactory.CreateActionResult(
                HttpContext,
                StatusCodes.Status400BadRequest,
                "Invalid longitude",
                "Query parameter 'lon' must be between -180 and 180.",
                "api",
                "invalid_lon_range");
        }

        var result = _service.ReverseGeocode(lat.Value, lon.Value);
        if (result == null)
        {
            _logger.LogInformation("Reverse geocode returned no match");

            return _problemFactory.CreateActionResult(
                HttpContext,
                StatusCodes.Status404NotFound,
                "No match found",
                "No Portuguese administrative area was found for the supplied coordinates.",
                "api",
                "outside_portugal");
        }

        _logger.LogInformation("Reverse geocode resolved using {Dataset}", result.Dataset);

        return Ok(result);
    }

    /// <summary>
    /// Lists the active dataset and the datasets available under the configured data root.
    /// </summary>
    /// <returns>Active edition, creation timestamp and available folders. The first request loads the active edition into memory.</returns>
    /// <response code="200">Active edition, export timestamp and available folders.</response>
    /// <response code="401">Missing or invalid Basic credentials.</response>
    /// <response code="424">Technical credentials unavailable at startup (auth_not_configured).</response>
    /// <response code="429">IP or client limit exceeded. Retry after 60 seconds.</response>
    [HttpGet("datasets")]
    [ProducesResponseType(typeof(DatasetListResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status424FailedDependency)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public IActionResult ListDatasets()
    {
        var list = _service.ListDatasets();
        var active = _service.GetActiveDatasetInfo();

        _logger.LogInformation(
            "Active dataset: {Dataset}. Available count: {Count}",
            active.DatasetName,
            list.Count);

        return Ok(new DatasetListResponse
        {
            Active = active.DatasetName,
            ActiveCreatedAtUtc = active.CreatedAtUtc,
            Available = list
        });
    }

    /// <summary>Lists all parishes of the active CAOP edition with their municipality and district.</summary>
    /// <response code="200">Parish count, codes and administrative names.</response>
    /// <response code="401">Missing or invalid Basic credentials.</response>
    /// <response code="424">Technical credentials unavailable at startup (auth_not_configured).</response>
    /// <response code="429">IP or client limit exceeded. Retry after 60 seconds.</response>
    [HttpGet("parishes")]
    [ProducesResponseType(typeof(ParishListResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status424FailedDependency)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public IActionResult ListParishes() => Ok(_service.ListParishes());

    /// <summary>Returns the complete parish boundary as a GeoJSON Feature in WGS 84 longitude, latitude order.</summary>
    /// <param name="dicofre">Four digits followed by two digits or uppercase letters, e.g. 060225 or 0302FA.</param>
    /// <response code="200">GeoJSON Feature with a Polygon or MultiPolygon. The example boundary is fictional.</response>
    /// <response code="400">Invalid code format (invalid_dicofre).</response>
    /// <response code="401">Missing or invalid Basic credentials.</response>
    /// <response code="404">Code absent from this edition (parish_not_found).</response>
    /// <response code="424">Technical credentials unavailable at startup (auth_not_configured).</response>
    /// <response code="429">IP or client limit exceeded. Retry after 60 seconds.</response>
    [HttpGet("parishes/{dicofre}/geometry")]
    [Produces("application/geo+json")]
    [ProducesResponseType(typeof(ParishFeature), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status424FailedDependency)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public IActionResult GetParishGeometry([FromRoute] string dicofre)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(dicofre, @"\A[0-9]{4}[0-9A-Z]{2}\z"))
            return _problemFactory.CreateActionResult(HttpContext, StatusCodes.Status400BadRequest,
                "Invalid DICOFRE", "Expected a six-character DICOFRE code.", "api", "invalid_dicofre");

        var feature = _service.GetParishGeometry(dicofre);
        if (feature is null)
            return _problemFactory.CreateActionResult(HttpContext, StatusCodes.Status404NotFound,
                "Parish not found", "The code does not exist in this edition.", "api", "parish_not_found");

        return Ok(feature);
    }
}
