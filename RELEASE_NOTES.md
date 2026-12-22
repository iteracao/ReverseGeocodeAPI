# ReverseGeocodeAPI release notes

## v1.0.9 Cloud baseline

22 December 2026 · `master` · .NET 10 · API v1

This release records the Cloud service after the migration from .NET 8.
Existing clients can keep their URLs, Basic credentials and response handling.
The [API reference](README.md#api-reference) describes both v1 endpoints.

### Changes since 1.0.8

- The web application and tests now target `net10.0`. The build workflow
  uses the .NET 10 SDK.
- Updated Google authentication, OpenID Connect and Microsoft.Data.Sqlite
  to 10.0.16. Pinned Microsoft.Bcl.Cryptography to 10.0.16 to address a
  NuGet security advisory in the transitive dependency chain.
- Updated Serilog.Settings.Configuration, Swashbuckle and the test tooling.
  The OpenAPI document retains the HTTP Basic security scheme.
- The server checks the portal session before serving `/tokens.html`.
  Anonymous requests redirect to the login page. The static file handler
  cannot serve the HTML independently of the session check.
- Client rate-limit warnings no longer include the token. The raw GUID
  stays out of claims and cache keys. Command examples prompt for credentials.

### Cloud compatibility

Google and Microsoft sign-in, session cookies, antiforgery protection,
SQLite token storage and HTTP Basic API access remain in place. The API
keeps the existing request limits, status codes and response formats for
`GET /api/v1/reverse-geocode`, `GET /api/v1/datasets` and `GET /health`.
The first data query still loads the CAOP 2025 index into memory.

### Verification

| Check | Result |
| --- | --- |
| Release build with SDK 10.0.405 | 0 warnings and 0 errors |
| Full regression suite on .NET 10.0.16 | 21 passed, 0 failed, 0 skipped |
| NuGet audit of both projects, including transitive dependencies | No known vulnerabilities or deprecated packages reported by the configured sources |
| HTTP checks on loopback in Development and Production configurations | Health, portal, Swagger visibility, Basic access and 400, 401, 404 and 429 responses passed |
| CAOP 2025 | 3,049 records loaded. The README example returned Cantanhede, DICOFRE `060225` |
| Client request limit | Request 101 returned 429. The test token was absent from console and file logs |
| Upgrade from .NET 8 | With an isolated SQLite database and the same Data Protection keys, .NET 10 accepted a synthetic session and retrieved, validated, reused and revoked the existing token |
| Authenticated portal | Profile, token access, antiforgery rejection, valid POST requests and logout passed with the synthetic session |

### Operator notes

Use an ASP.NET Core 10 host and preserve the SQLite database and matching
Data Protection keys. Review historical rate-limit logs for possible token
exposure. See the [deployment guide](DEPLOYMENT.md) for the full checklist.

The checks used isolated credentials. Live Google and Microsoft sign-in
still need verification in the target environment. No Azure deployment
or deployment workflow ran as part of this checkpoint.
