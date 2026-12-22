# Reverse Geocode API maintenance guide

Read [README.md](README.md) for the public contract and
[DEPLOYMENT.md](DEPLOYMENT.md) for configuration, verification and rollback.

## Runtime and ownership

The Git tag `v1.0.9` marks the Cloud baseline on `master`. See the
[release notes](RELEASE_NOTES.md) for the migration and regression checks.
The public API remains at `/api/v1`.

The solution contains an ASP.NET Core Web API and an xUnit test executable.
Both target `net10.0`. The current service uses Google and Microsoft portal
sign-in, SQLite token storage and HTTP Basic API credentials. Proposals under
`2027/` describe future work and are excluded from the application.

| Location | Responsibility |
| --- | --- |
| `Program.cs` | Create operational directories, configure Serilog and start the host |
| `Extensions/ServiceCollectionExtensions.cs` | Register options, OAuth, cookies, antiforgery, Data Protection, rate limits and Swagger |
| `Extensions/WebApplicationExtensions.cs` | Build the middleware pipeline, serve portal pages and map health and session routes |
| `Controllers/ReverseGeocodeController.cs` | Validate inputs and expose the two v1 queries |
| `Extensions/ProblemFactory.cs` | Create Problem Details for API and platform failures |
| `Services/CaopDatasetService.cs` | Read the export and query its NetTopologySuite STRtree |
| `Security/` | Validate credentials, limit requests and persist protected tokens |
| `Pathing/AppDataPaths.cs` | Resolve data and key directories |
| `wwwroot/` | Portal HTML, CSS, JavaScript and branding |
| `ReverseGeocodeApi.Tests/` | Controller, spatial, token store, middleware and portal regression tests |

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
- Malformed rows and unreadable WKT are logged and skipped. A successful load
  alone does not establish completeness. Compare the loaded count with
  `counts.rowsWritten` and inspect the warnings.
- `GET /health` reads current state without warming up the index. Restart the
  service after changing editions and verify the edition and record count.

## Authentication and request flow

1. The portal sends the browser to `/auth/google` or `/auth/microsoft`.
   External sign-in completes through `/auth/callback`. The portal uses a
   30-day sliding session cookie. Anonymous requests for `/tokens.html` are
   redirected to `/login.html` before HTML is served.
2. Authenticated browser calls read `/auth/me` and `/auth/client-token`.
   Fetch `GET /auth/antiforgery-token` and send its `requestToken` as
   `X-CSRF-TOKEN` with the session cookie on `POST /auth/client-token` and
   `POST /logout`. Invalid antiforgery tokens return `400 csrf_invalid`.
3. API requests go through the IP limit, Basic validation, then the client
   limit. These in-memory limits are per process. Keep raw tokens out of
   request claims, limiter keys and logs.
4. SQLite stores `Token`, `TokenHash`, `Email`, `CreatedAtUtc`, `LastSeenAtUtc`
   and `RevokedAtUtc` in `ApiClientTokens`. Data Protection protects the token
   value. The store can read legacy GUIDs and migrate them during issuance.
   A filtered unique index permits one active token per normalized email.
   Subsequent issuance reuses a readable token. An unreadable active token
   can be replaced during issuance. Retain the key ring across deployments.
5. Validation checks the database on each API request. Usage updates are
   limited to once per UTC day. Revocation keeps the historical row.
   Signing out of the portal does not revoke the API token.

## Maintenance checks

Use the solution-level commands in the README. The test project uses xUnit v3
with the VSTest adapter and `xunit.v3.mtp-off` to preserve `dotnet test`,
TRX logging and the optional `RunTestsOnBuild` target. Use a disposable
environment for tests. The store uses the `HOME` environment variable when set.

```sh
dotnet list ReverseGeocodeApi.sln package --vulnerable --include-transitive
dotnet list ReverseGeocodeApi.sln package --deprecated --include-transitive
dotnet list ReverseGeocodeApi.sln package --outdated
```

Check the target framework before accepting new major versions. Keep the
`Microsoft.Bcl.Cryptography` override until the OpenID Connect dependency
chain resolves a patched build without it. After changing Swagger dependencies,
check the Development document at `/swagger/v1/swagger.json` for both API paths
and the HTTP Basic security scheme.

For portal changes, check anonymous and authenticated access, antiforgery
rejection and the asset version placeholders. HTML is rendered by the portal
middleware. Register any new HTML page there and decide whether it needs a
session. Static file serving excludes HTML.
