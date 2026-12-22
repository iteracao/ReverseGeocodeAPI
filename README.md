# Reverse Geocode API for mainland Portugal

![.NET](https://img.shields.io/badge/.NET-10.0-purple)
![Dataset](https://img.shields.io/badge/Data-CAOP%202025-green)
![License](https://img.shields.io/badge/License-MIT-green)

Resolve GPS coordinates to a parish (*freguesia*), municipality (*concelho*),
district (*distrito*) and INE/DICOFRE code. The bundled CAOP 2025 dataset
covers 3,049 parishes in mainland Portugal. Madeira and the Azores are outside
its coverage.

[Cloud release 1.0.9](RELEASE_NOTES.md) · [Developer portal](https://reversegeocodeapi-hsadd5g3bjabbmft.westeurope-01.azurewebsites.net/) · [Deployment guide](DEPLOYMENT.md) · [Architecture and maintenance](AI_CONTEXT.md)

## Make a request

1. Open the portal over HTTPS and sign in with Google or Microsoft.
2. On the credentials page, generate or retrieve the active GUID for your email.
3. Use your email as the HTTP Basic username. Paste the GUID at the password prompt.

```bash
curl --user 'you@example.com' 'https://reversegeocodeapi-hsadd5g3bjabbmft.westeurope-01.azurewebsites.net/api/v1/reverse-geocode?lat=40.3479&lon=-8.5941'
```

Clients send `Authorization: Basic base64(email:token)` using UTF-8. Keep
the token and encoded header out of source control, URLs, logs and support
messages. The browser session grants access to the portal. API calls require
the Basic header even when signed in.

## API reference

| GET route | Access | Result |
| --- | --- | --- |
| `/api/v1/reverse-geocode?lat=40.3479&lon=-8.5941` | Basic | First matching parish in the active dataset |
| `/api/v1/datasets` | Basic | `active`, `activeCreatedAtUtc` and `available` dataset folders |
| `/health` | Public | Application status and in-memory dataset state |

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

### Errors and request limits

Application errors use `application/problem+json` with `type`, `title`,
`status`, `detail`, `instance`, `traceId`, `category` and `code`. Use the
machine-readable code and trace ID for support. Framework binding errors
can return standard validation details instead.

| HTTP | Example codes | Client action |
| --- | --- | --- |
| 400 | `missing_lat`, `missing_lon`, `invalid_lat_range`, `invalid_lon_range` | Check coordinates |
| 401 | `auth_missing_header`, `auth_invalid_basic`, `auth_invalid_credentials` | Check Basic credentials and revocation |
| 404 | `outside_portugal` | Check mainland coverage and the active edition |
| 429 | `rate_limit_ip_exceeded`, `rate_limit_client_exceeded` | Respect `Retry-After: 60` |
| 500 | `internal_error` | Report the trace ID to the operator |

Each application instance allows 300 API requests per IP and 100 per
authenticated client in fixed one-minute windows. Both limits apply.
The IP limit includes failed authentication attempts.

## Build and run

Install the .NET 10 SDK. From the repository root, run

```sh
dotnet restore ReverseGeocodeApi.sln
dotnet build ReverseGeocodeApi.sln -c Release --no-restore
dotnet test ReverseGeocodeApi.sln -c Release --no-build
```

Configure Google and Microsoft secrets as described in the
[deployment guide](DEPLOYMENT.md#authentication). Use the HTTPS profile
for development.

```sh
dotnet run --project ReverseGeocodeApi.csproj --launch-profile https
```

Open [the local portal](https://localhost:7099/) or
[Swagger UI](https://localhost:7099/swagger). Swagger runs only in Development.
[ReverseGeocodeApi.http](ReverseGeocodeApi.http) contains local request examples. Define the private HTTP client variable `basicCredentials` as the Base64 encoding of the UTF-8 string `email:token`.

## Support and license

Contact [Iteração](mailto:info@iteracao.pt). The source code uses the
[MIT license](license). Territorial data comes from the Direção-Geral do
Território's Carta Administrativa Oficial de Portugal (CAOP).
