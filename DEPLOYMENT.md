# Deploy Reverse Geocode API on .NET 10

This guide covers the existing service with Google and Microsoft sign-in,
HTTP Basic API access and SQLite. See the [API reference](README.md) for
requests and responses.

The [Cloud 1.0.9 checkpoint](RELEASE_NOTES.md) is identified by the Git tag
`v1.0.9`. Creating or fetching this tag does not deploy the application.
The Azure workflow requires a separate manual run.

## 1. Prepare the host

- Build with the .NET 10 SDK. Install the latest serviced ASP.NET Core 10
  runtime on the host. For IIS, install the .NET 10 Hosting Bundle.
- For Azure App Service, verify the runtime stack supports .NET 10 before
  switching traffic. The repository workflow builds a framework-dependent app.
- Configure a public HTTPS origin and a valid certificate. For IIS, use a
  dedicated application pool with No Managed Code, Integrated mode and
  anonymous access to the application. ASP.NET Core handles authentication.
- Behind a reverse proxy, verify that the application sees the original HTTPS
  scheme, client address and path base. The pipeline processes forwarded
  addresses and protocols from trusted proxies. Check callback URLs and IP
  rate limits through the real proxy.
- Set `ASPNETCORE_ENVIRONMENT=Production` on the deployed host. Swagger and
  the developer exception page are enabled only in Development.

## Authentication

Register the following callbacks with the respective identity providers.
Use the externally visible HTTPS origin and include any application path base.

| Provider | Callback | Environment variables |
| --- | --- | --- |
| Google | `/signin-google` | `Authentication__Google__ClientId`, `Authentication__Google__ClientSecret` |
| Microsoft | `/signin-microsoft` | `Authentication__Microsoft__ClientId`, `Authentication__Microsoft__ClientSecret` |

All four values are required at startup. `Authentication__Microsoft__TenantId`
defaults to `common`. Select the tenant that matches the app registration.
For local development the HTTPS profile uses `https://localhost:7099`.
The application handles the subsequent portal redirect at `/auth/callback`.

Use host settings or a secret store. Keep real credentials out of tracked
files and deployment archives. `appsettings.Development.json` is ignored by
Git and excluded from build and publish output.

## 2. Preserve operational data

| Path | Access | Contents |
| --- | --- | --- |
| `Data/CAOP2025/` | Read | `freguesias.tsv.gz` and `metadata.json` |
| `wwwroot/` | Read | Portal pages, scripts, styles and icons |
| `Logs/` | Read and write | Serilog daily files with a default limit of 30 files |
| `App_Data/` or `HOME/data/` | Read and write | `clienttokens.db`, SQLite sidecar files and `keys/` |

When the process has a non-empty `HOME` environment variable, the application
uses the `data` subdirectory there. Otherwise it uses `App_Data` under the
content root. Check the actual service identity and effective path.

Back up the SQLite database consistently, including any pending WAL changes.
Keep the Data Protection key ring with the backup and restrict access to both.
The key ring is required to recover existing protected tokens and cookies.
Preserve the application name `ReverseGeocodeApi` and the key directory when
moving hosts. Use a separate data directory for staging.

Logs may include email addresses, coordinates and resolved locations. Limit
access and apply the organization's retention policy. Earlier builds could
include token values in per-client rate-limit warnings. Review access to
historical logs and revoke affected tokens if exposure is confirmed.

## 3. Build and package

Run these commands from the solution root in a clean checkout.

```sh
dotnet restore ReverseGeocodeApi.sln
dotnet build ReverseGeocodeApi.sln -c Release --no-restore
dotnet test ReverseGeocodeApi.sln -c Release --no-build
dotnet list ReverseGeocodeApi.sln package --vulnerable --include-transitive --no-restore
dotnet list ReverseGeocodeApi.sln package --deprecated --include-transitive --no-restore
dotnet publish ReverseGeocodeApi.csproj -c Release --no-build -o ./publish
```

Use a fresh output directory for each release. Confirm the application
binaries, `appsettings.json`, CAOP files and portal assets are present.
Keep development settings, tests, operational data, logs and previous build
directories outside the package.

### IIS and Kestrel

For IIS, deploy the folder as an ASP.NET Core application and retain the
generated `web.config`. For Kestrel, configure an HTTPS endpoint or a trusted
TLS-terminating proxy, set the working directory to the deployment folder and
start `dotnet ReverseGeocodeApi.dll` under the service identity.

### Azure App Service

The [GitHub Actions workflow](.github/workflows/reversegeocodeapi.yml) runs
manually via `workflow_dispatch`. It restores, builds, tests, packages the
web project and deploys to the configured Azure Web App using a repository
secret. Confirm the selected ref, destination, credentials, runtime stack
and persistent storage before starting the workflow. The deploy job follows
a successful build.

## 4. Verify the deployment

- [ ] `GET /health` returns 200. Before the first data query, `starting` and
      zero records are expected. The first lookup loads the CAOP index into
      memory and takes longer than subsequent requests.
- [ ] Anonymous `GET /` and `GET /tokens.html` redirect to the login page.
      `GET /login.html` and `GET /legal.html` render with their assets.
- [ ] Both providers complete sign-in and redirect to the credentials page.
      Retrieve or issue a token for a test user. Confirm sign-out works.
- [ ] With an authenticated session, `GET /auth/antiforgery-token` succeeds.
      Requests to `POST /auth/client-token` and `POST /logout` without a
      valid `X-CSRF-TOKEN` return 400.
- [ ] Missing, invalid and revoked Basic credentials return 401.
- [ ] Authenticated `GET /api/v1/datasets` names the approved edition.
      After loading, verify `GET /health` reports `loaded: true` and the
      expected count, 3,049 for the included CAOP 2025 export.
- [ ] `GET /api/v1/reverse-geocode?lat=40.3479&lon=-8.5941` with valid
      credentials returns `060225` for Cantanhede on CAOP 2025. Missing or
      out-of-range values return 400. An uncovered point returns 404.
- [ ] Check the logs for skipped rows, configuration errors or failed writes.
      Verify that Swagger is unavailable in Production.
- [ ] In a controlled test, confirm 429 and `Retry-After: 60` when a fixed
      one-minute window exceeds 300 requests per IP or 100 per client.
      Check that no API token appears in rate-limit warnings.

## 5. Roll back

Retain the previous application, runtime requirements, configuration and
approved CAOP edition. If validation fails, stop new traffic, restore the
previous release and its configuration, and verify storage paths before
restarting. Restore the database and matching keys only when necessary,
accounting for tokens issued or revoked since the backup. Repeat the checks
above before returning traffic.

Contact [Iteração](mailto:info@iteracao.pt) with the failing route, status,
timestamp and trace ID. Omit credentials and personal data.
