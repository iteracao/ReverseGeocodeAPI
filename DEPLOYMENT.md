# Install ReverseGeocodeAPI Local on .NET 10

Each release ships with a specific CAOP edition. Install each new CAOP edition
in a separate IIS site with its own application pool and physical directory.

## 1. Prepare the host

- Build with the .NET 10 SDK. Install the latest serviced ASP.NET Core 10
  runtime on the host. For IIS, install the .NET 10 Hosting Bundle.
- Use Windows x64 for the supplied IIS package. Install IIS before the Hosting Bundle. Keep the generated `web.config` and use a dedicated application pool with No Managed Code, Integrated mode and anonymous access. Disable IIS Basic and Windows authentication so that ASP.NET Core can handle the Basic header. Use a valid HTTPS binding and restrict access to authorized networks at the host.

- Behind a reverse proxy, verify that the application sees the original HTTPS
  scheme, client address and path base. The pipeline processes forwarded
  addresses and protocols from trusted proxies. Check IP
  rate limits through the real proxy.
- Set `ASPNETCORE_ENVIRONMENT=Production` on the deployed host. Swagger and
  the developer exception page are enabled only in Development.

## 2. Configure the technical identity

Extract to a clean application directory. In the installed `appsettings.json`, fill in `Authentication:Email` and `Authentication:Token`. Use a valid technical email and a non-empty GUID generated outside the API. The distributed settings are empty. Keep source-controlled settings empty and restrict access to installed secrets. The process needs read access to application files and the CAOP data.

The standard optional `appsettings.{Environment}.json` overrides base values. Environment variables `Authentication__Email` and `Authentication__Token` override JSON. No external configuration path is required. Recycle the pool after rotating credentials.

An unavailable identity leaves the process running. Protected requests return `424 auth_not_configured` until both settings are valid at startup. With a configured identity, missing or incorrect Basic credentials return 401. The public `/health` endpoint reports CAOP state independently of authentication.

The application creates `Logs` at startup. If the root is read-only, pre-create `Logs` and grant Modify to the dedicated pool identity only on that subdirectory. Verify daily `Logs/api-*.log` output and the default retention of 30 files. Keep logs and installed settings outside any redistribution.

## 3. Build and package

Run these commands from the solution root in a clean checkout.

```sh
dotnet restore ReverseGeocodeApi.sln
dotnet build ReverseGeocodeApi.sln -c Release --no-restore
dotnet test ReverseGeocodeApi.sln -c Release --no-build
dotnet list ReverseGeocodeApi.sln package --vulnerable --include-transitive --no-restore
dotnet list ReverseGeocodeApi.sln package --deprecated --include-transitive --no-restore
pwsh -NoProfile -File ./scripts/package.ps1
```

Set `Caop:ActiveDataset` in the base `appsettings.json` before packaging.
The ZIP contains only `TsvFile` and `MetadataFile` from the selected folder under
`Data`. The package script runs the API loader on the extracted files.

Use the supplied metadata format. Match `inputFile` to `Continente_<edition>.gpkg`
and `output.tsvGz` (or `output.tsv`) to the configured export. Set `output.sha256`
to the SHA-256 of that file as distributed, including compression. The package
requires this hash. `inputSha256` identifies the original GeoPackage.
The export must use EPSG 4326 and a UTC creation time. Both `featuresSeen` and
`rowsWritten` must equal the number of parishes, with no skipped geometries.
CAOP 2025 is also checked against the approved hashes and 3,049 records.

Packaging uses PowerShell 7.4 or newer. The script publishes a framework-dependent Windows x64 ZIP and SHA-256 file under `artifacts/local`. It validates empty credentials, the IIS handler, the version and the supplied CAOP export. The ZIP excludes `wwwroot` and installation-specific files. Verify the SHA-256 against a trusted copy before extracting. CI validates pull requests and packages pushes on the Local branch. There is no deployment step.

### IIS and Kestrel

For IIS, deploy the folder as an ASP.NET Core application and retain the
generated `web.config`. For Kestrel, configure an HTTPS endpoint or a trusted
TLS-terminating proxy, set the working directory to the deployment folder and
start `dotnet ReverseGeocodeApi.dll` under the service identity.

## 4. Verify the deployment

- [ ] Verify public `GET /health` before the first data query. Expect HTTP 200, `starting` and zero records.
- [ ] Verify Basic authentication and the `401` challenge. With blank settings, expect `424` instead.
- [ ] Query `/api/v1/datasets` and compare the active edition with `Caop:ActiveDataset`.
- [ ] Confirm `ok` and 3,049 loaded records for CAOP 2025. Verify the [reference lookup](README.md), the parish list and the GeoJSON boundary for `060225`.
- [ ] In Production, verify that `/`, `/tokens.html`, `/swagger/index.html` and `/swagger/v1/swagger.json` return 404. Use `/health` for availability checks.
- [ ] In a controlled test, confirm 429 and `Retry-After: 60` when a fixed
      one-minute window exceeds 300 requests per IP or 100 per client.
      Check that no API token appears in rate-limit warnings.

## 5. Roll back

Retain the previous application, runtime requirements, protected configuration and approved CAOP edition. Stop traffic and the pool before selecting a replacement. Restore the previous directory and configuration if verification fails. Restart and repeat the acceptance checks before restoring traffic.
