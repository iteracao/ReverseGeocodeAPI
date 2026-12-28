# ReverseGeocodeAPI Local for mainland Portugal

Resolve GPS coordinates to a parish (*freguesia*), municipality (*concelho*),
district (*distrito*) and INE/DICOFRE code.

Each release ships with a specific CAOP edition. Local 1.0.2 includes CAOP 2025,
covering 3,049 parishes in mainland Portugal. Madeira and the Azores are outside
its coverage. Each new CAOP edition requires a separate installation.

This .NET 10 edition is based on Cloud `v1.0.9`. It runs locally with one technical identity. See [installation and configuration](DEPLOYMENT.md).

## Local IIS setup

On Windows x64 with IIS and the .NET 10 Hosting Bundle, extract the verified
`*-Manual.zip` from the release and follow `INSTALL.txt`. It includes a
ready-to-copy folder named for the release, such as `ReverseGeocodeAPI-Local-1.0.2`.
For guided setup, the optional `*-Setup.exe` includes the same application
and data. See [local deployment](DEPLOYMENT.md#quick-install-on-this-pc).

Use the scheme and port of the binding your client selects. For example, a site
with HTTP on 8080 and HTTPS on 8443 accepts `http://localhost:8080/health` and
`https://localhost:8443/health`. The Local API does not redirect between them.
IIS and upstream proxies can still enforce their own policies. Basic credentials
are unencrypted over HTTP. Use HTTP only for isolated local tests with disposable
credentials and use HTTPS for network access.

## Quick start on Windows

Use PowerShell 7 or later. The examples use the local HTTPS launch profile.
For another installation, replace `$baseUri` with its configured base URL, including
any application path and omitting the trailing slash. If you need to start
the service first, see [Build and run](#build-and-run).

### 1. Check the service

```powershell
$baseUri = 'https://localhost:7099'
Invoke-RestMethod -Uri "$baseUri/health"
```

A running service returns HTTP 200. The initial `starting` status is normal
until a data query loads the index. This public check does not validate
credentials. Outside Development, the site root returns 404.

### 2. Look up a location

All four `/api/v1` routes use HTTP Basic. For HTTPS, run the following in
the same terminal. When prompted, use the technical email as the username
and the API token as the password. Obtain them from the operator or, for
local development, from your private `appsettings.Development.json`.

```powershell
$auth = @{ Authentication = 'Basic'; Credential = (Get-Credential) }
$location = Invoke-RestMethod @auth -Uri "$baseUri/api/v1/reverse-geocode?lat=40.3479&lon=-8.5941"
$location
```

Expect HTTP 200, Cantanhede and DICOFRE `060225` with CAOP 2025.
See the [complete JSON response](#coordinate-lookup) below.

For an isolated HTTP test only, PowerShell 7 requires an explicit opt-in.
Use a test identity and keep this command on loopback.

```powershell
Invoke-RestMethod -Uri 'http://localhost:8080/api/v1/datasets' -NoProxy -MaximumRedirection 0 -Authentication Basic -Credential (Get-Credential) -AllowUnencryptedAuthentication
```

### 3. Check the dataset and retrieve the boundary

Reuse the credentials in the same terminal. The last request uses the
parish code returned by the coordinate lookup.

```powershell
Invoke-RestMethod @auth -Uri "$baseUri/api/v1/datasets"
$parishes = Invoke-RestMethod @auth -Uri "$baseUri/api/v1/parishes"
$parishes.count
$parishes.items | Where-Object { $_.dicofre -eq $location.dicofre }
$feature = Invoke-RestMethod @auth -Uri "$baseUri/api/v1/parishes/$($location.dicofre)/geometry"
$feature.geometry.type
```

The bundled edition contains 3,049 mainland parishes. To draw the boundary
on a map, use the coordinates in `$feature.geometry.coordinates` in
longitude, latitude order.

### Swagger in Development

Open [Swagger UI](https://localhost:7099/swagger/index.html) or the site root.
Select **Authorize**, enter the technical email and token, then select
**Try it out** on an operation. For the lookup, enter `40.3479` for `lat`
and `-8.5941` for `lon`, then select **Execute**.
The OpenAPI document is available at `/swagger/v1/swagger.json` in Development only.

### Other HTTP clients

Send `Authorization: Basic base64(email:token)` over HTTPS. Encode the UTF-8
bytes of the email, a colon and the token together. Keep the token and
encoded header out of source control, URLs, logs and support messages.

Existing non-empty GUIDs remain valid. New API keys are case-sensitive and
require at least 32 characters. Use only `A-Z`, `a-z`, `0-9` and
`-_.~!@#$%&*+=?`. No prefix is required. Copy the full key without spaces. See the
[installation guide](DEPLOYMENT.md#2-configure-the-technical-identity) for key generation.

## API reference

| GET route | Access | Result |
| --- | --- | --- |
| `/api/v1/reverse-geocode?lat=40.3479&lon=-8.5941` | Basic | First matching parish in the active dataset |
| `/api/v1/datasets` | Basic | `active`, `activeCreatedAtUtc` and `available` dataset folders |
| `/health` | Public | Application status and in-memory dataset state |
| `/api/v1/parishes` | Basic | All parish codes and administrative names |
| `/api/v1/parishes/{dicofre}/geometry` | Basic | Complete GeoJSON Feature for one parish |

### Coordinate lookup

Send both parameters in decimal degrees with a decimal point. Latitude
ranges from −90 to 90 and longitude from −180 to 180. Values must be finite.
A point on a shared boundary may be covered by multiple polygons. The first
matching row in the dataset wins.

Example HTTP 200 response from the bundled dataset

```json
{
  "dataset": "CAOP2025",
  "datasetCreatedAtUtc": "2026-03-05T14:27:35.1782843Z",
  "dicofre": "060225",
  "freguesia": "Cantanhede",
  "concelho": "Cantanhede",
  "distrito": "Coimbra",
  "areaHa": 4176.01,
  "descricao": "Cantanhede"
}
```

Keep `dicofre` as a string. Codes may start with zero or contain letters,
such as `0302FA`. Allow full official names, which can exceed 50 characters.
`areaHa` is the area in hectares. `datasetCreatedAtUtc` describes when the
export was built. If the active edition fails validation, queries that need
it return `500 internal_error`. Health remains available with `loaded: false`
and zero records until a complete load succeeds.

### Dataset discovery and health

`GET /api/v1/datasets` lists the active edition and the available dataset folders.

```json
{
  "active": "CAOP2025",
  "activeCreatedAtUtc": "2026-03-05T14:27:35.1782843Z",
  "available": ["CAOP2025"]
}
```

The first dataset query or coordinate lookup within the mainland precheck
loads the spatial index. `GET /health` returns HTTP 200 without loading it.
Expect `status: starting`, `loaded: false` and `records: 0` before the first
load. After a successful load, check `status: ok`, `loaded: true`, `dataset`
and `records` against the approved export. The response also includes
`datasetCreatedAtUtc` and `timeUtc`.

### Parish list and boundaries

`GET /api/v1/parishes` returns `dataset`, `count` and `items`. Each item contains exactly four text fields.

```json
{"dicofre":"060225","freguesia":"Cantanhede","concelho":"Cantanhede","distrito":"Coimbra"}
```

`GET /api/v1/parishes/060225/geometry` returns `application/geo+json`. The Feature `id` is the DICOFRE string. Its `properties` contain the four fields above plus `dataset` and `datasetCreatedAtUtc`. Its `geometry` contains a Polygon or MultiPolygon with all parts, holes and original vertices, in WGS 84 [longitude, latitude] order. Use four digits followed by two uppercase ASCII letters or digits. Preserve leading zeros and letters such as `0302FA`.

Both queries use the same in-memory export as reverse geocoding. Either may trigger the first load.

## Errors and request limits

Application errors use `application/problem+json` with `type`, `title`,
`status`, `detail`, `instance`, `traceId`, `category` and `code`. Use the
machine-readable code and trace ID for support. Framework binding errors
can return standard validation details instead.

| HTTP | Example codes | Client action |
| --- | --- | --- |
| 400 | `missing_lat`, `missing_lon`, `invalid_lat_range`, `invalid_lon_range`, `invalid_dicofre` | Check coordinates or code |
| 401 | `auth_missing_header`, `auth_invalid_basic`, `auth_invalid_credentials` | Check Basic credentials |
| 404 | `outside_portugal`, `parish_not_found` | Check mainland coverage and the active edition |
| 424 | `auth_not_configured` | Configure both technical credentials and restart the application |
| 429 | `rate_limit_ip_exceeded`, `rate_limit_client_exceeded` | Respect `Retry-After: 60` |
| 500 | `internal_error` | Report the trace ID to the operator |

For example, these selected fields from a 424 response indicate that the
service could not load a valid technical identity at startup.

```json
{
  "title": "Failed dependency",
  "status": 424,
  "detail": "API authentication is not configured.",
  "category": "platform",
  "code": "auth_not_configured"
}
```

For a 401, check the credentials sent by the client. For a 424, ask the
operator to verify the [service settings](DEPLOYMENT.md#2-configure-the-technical-identity)
and restart the application.

The Local package sets limits of 3,000 requests per IP and 1,000 per
authenticated client in fixed one-minute windows per instance. Both limits
apply. All callers using the single technical identity share the client
limit. The IP limit includes failed authentication attempts.
[Configure both limits](DEPLOYMENT.md#request-limits) in `appsettings.json`
and restart the application to apply changes.

## Build and run

Install the .NET 10 SDK. From the repository root, run

```sh
dotnet restore ReverseGeocodeApi.sln
dotnet build ReverseGeocodeApi.sln -c Release --no-restore
dotnet test ReverseGeocodeApi.sln -c Release --no-build
```

Set `Authentication:Email` and `Authentication:Token` in the private `appsettings.Development.json` or use environment variables. Restart after changing either value. Start the HTTPS profile from the solution root.

```sh
dotnet run --project ReverseGeocodeApi.csproj --launch-profile https
```

The source repository also includes `ReverseGeocodeApi.http` with request examples. Keep `basicCredentials` in the private HTTP client environment.

## License and data

See [MIT license](license) and [third-party notices](THIRD_PARTY_NOTICES.md). The geographic export is derived from the Carta Administrativa Oficial de Portugal (CAOP 2025, mainland).
