# Reverse Geocode API maintenance guide

Read [README.md](README.md) for the public contract and
[DEPLOYMENT.md](DEPLOYMENT.md) for configuration, verification and rollback.

## Runtime and ownership

The Git tag `v1.0.9` marks the Cloud baseline on `master`. See the
[release notes](RELEASE_NOTES.md) for Local changes.
The public API remains at `/api/v1`. Keep Swagger UI and the root redirect exclusive to Development. Maintain client examples in the README and HTTP file. The application does not serve a separate test page or a `wwwroot` directory.

The solution contains an ASP.NET Core Web API and an xUnit test executable.
Both target `net10.0`. Maintain the existing controllers, Problem Details, standard configuration, Serilog and on-demand loading.

| Location | Responsibility |
| --- | --- |
| `Program.cs` | Create the log directory, configure Serilog and start the host |
| `Extensions/ServiceCollectionExtensions.cs` | Register MVC, CAOP, rate limits and Swagger |
| `Extensions/WebApplicationExtensions.cs` | Configure middleware, controllers, health and error routes |
| `Controllers/ReverseGeocodeController.cs` | Validate inputs and expose all four v1 queries |
| `Extensions/ProblemFactory.cs` | Create Problem Details for API and platform failures |
| `Services/CaopDatasetService.cs` | Read the export and query its NetTopologySuite STRtree |
| `Security/` | Validate the configured technical identity and limit requests |
| `ReverseGeocodeApi.Tests/` | Check preserved behavior, intentional removals and new Local features |

## Spatial data

- `Caop:DataRoot` defaults to `Data`, relative to the application binaries.
  The supplied settings select `CAOP2025/freguesias.tsv.gz` and `metadata.json`.
- The configured edition loads once per process, under a lock. Dataset listing
  enumerates directories. An available directory may still have missing files.
- The export contains DICOFRE, parish, municipality, district, area, description
  and WKT. Keep codes as strings and retain all polygon components and holes.
- The current export uses EPSG 4326 with X = latitude and Y = longitude.
  Keep `Caop:CoordinateOrder` set to `LatLon` for this dataset. `LonLat` is
  supported for other exports. Verify with a known point after changing exports.
- The mainland precheck runs before loading data. The index narrows candidates,
  then `Covers` includes polygon boundaries. Source order resolves ties.
- The loader publishes the spatial index and DICOFRE dictionary together only
  after validating the metadata, export, geometry and record count. Any invalid
  row rejects the edition. Both indexes reference the same parish records.
- `GET /health` reads current state without warming up the index. Restart the
  service after changing editions and verify the edition and record count.

## Authentication and request flow

Local 1.0.3 leaves protocol selection to the host bindings and client URL.
Keep API and health routes free of automatic scheme redirects and app-level
HSTS. Use loopback bindings and disposable credentials for HTTP tests.

The Basic middleware captures the technical credentials from `Authentication` at startup. Preserve non-empty GUID normalization and compare other keys exactly. The manual guide uses the alphabet in `Security/ApiTokenFormat.cs` to generate a 64-character key without a prefix. Missing or invalid settings cause HTTP 424 for API requests. Use HTTP 401 for invalid caller credentials once configured. Keep `/health` public.
API requests go through the IP limit, Basic validation, then the client
   limit. These in-memory limits are per process. Keep raw tokens out of
   request claims, limiter keys and logs.

Distribute only the manual Windows x64 ZIP and its SHA-256 file. Keep HTTP checks on loopback. The customer's infrastructure team supplies certificates and configures HTTPS.

## Maintenance checks

Use the solution-level commands in the README. The test project uses xUnit v3
with the VSTest adapter and `xunit.v3.mtp-off` to preserve `dotnet test`,
TRX logging and the optional `RunTestsOnBuild` target. Use a disposable
environment for tests.

```sh
dotnet list ReverseGeocodeApi.sln package --vulnerable --include-transitive
dotnet list ReverseGeocodeApi.sln package --deprecated --include-transitive
dotnet list ReverseGeocodeApi.sln package --outdated
```

Check the target framework before accepting new major versions. Verify all four API paths and Basic security in the Development Swagger document. Keep installation settings, proposals and diagnostic material out of all packages.
