# ReverseGeocodeAPI Local for mainland Portugal

Resolve GPS coordinates to a parish (*freguesia*), municipality (*concelho*),
district (*distrito*) and INE/DICOFRE code. The bundled CAOP 2025 dataset
covers 3,049 parishes in mainland Portugal. Madeira and the Azores are outside its coverage.

This .NET 10 edition is based on Cloud `v1.0.9`. It runs locally with one technical identity. See [installation and configuration](DEPLOYMENT.md).

## Make a request

Set `Authentication:Email` and `Authentication:Token` in the installed copy of `appsettings.json`. Use the technical email as the HTTP Basic username and a non-empty GUID as the password over HTTPS. Both values are read at startup. Restart the application after changing them.

Clients send `Authorization: Basic base64(email:token)` using UTF-8. Keep the token and encoded header out of source control, URLs, logs and support messages.

Open `/` to reach the test page at `/tokens.html` without signing in. It shows the technical email and request examples. In Development, anyone who can reach the page can read and copy the configured GUID. Use test credentials there. In all other environments the server sends a fixed mask instead of the token.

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

Example response from the bundled dataset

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
export was built and can be null when metadata is missing.

### Dataset discovery and health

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

### Errors and request limits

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

Each application instance allows 300 API requests per IP and 100 per
authenticated client in fixed one-minute windows. Both limits apply. All callers using the single technical identity share the client limit.
The IP limit includes failed authentication attempts.

## Build and run

Install the .NET 10 SDK. From the repository root, run

```sh
dotnet restore ReverseGeocodeApi.sln
dotnet build ReverseGeocodeApi.sln -c Release --no-restore
dotnet test ReverseGeocodeApi.sln -c Release --no-build
```

Use a private development settings file or environment variables to supply the technical identity. Start the HTTPS profile from the solution root.

```sh
dotnet run --project ReverseGeocodeApi.csproj --launch-profile https
```

Swagger is available in Development only. [ReverseGeocodeApi.http](ReverseGeocodeApi.http) contains request examples. Keep `basicCredentials` in the private HTTP client environment.

## License and data

See [MIT license](license) and [third-party notices](THIRD_PARTY_NOTICES.md). The geographic export is derived from the Carta Administrativa Oficial de Portugal (CAOP 2025, mainland).
