# Install ReverseGeocodeAPI Local on .NET 10

Each release ships with a specific CAOP edition. Install each new CAOP edition
in a separate IIS site with its own application pool and physical directory.

## Quick install on this PC

For a **new local IIS site**, enable IIS on Windows x64, then install the
[.NET 10 Hosting Bundle](https://dotnet.microsoft.com/en-us/download/dotnet/10.0).
Restart Windows if required. Verify the SHA-256 of the `*-Manual.zip` against
the release checksum. No SDK is required.

1. Extract the ZIP and open `INSTALL.txt` for the IIS steps.
2. Copy the versioned folder to `C:\`. For Local 1.0.3 the path is
   `C:\ReverseGeocodeAPI-Local-1.0.3`. Keep each version in its own folder.
3. Restrict permissions before entering the technical email and a fresh API token
   in the installed `appsettings.json`. Use the permissions below.
4. Create an IIS pool and site both named `ReverseGeocodeAPI-Local-1.0.3`.
   Set the pool identity to NetworkService. Set anonymous authentication
   to use the application pool identity. Use the site bindings below.
5. Test `/health`, sign in to `/api/v1/datasets` and refresh `/health`.
   The initial `starting` status should change to `ok` with 3,049 records for CAOP 2025.

### Permissions and bindings

The folder, site and pool follow the application release version. All three use
`ReverseGeocodeAPI-Local-<version>`. Give Administrators and SYSTEM Full control.
Grant Network Service Read and execute on the application and Modify on `Logs`
only. Remove broad inherited grants from the new folder. Other services running
as Network Service can also read the credentials. Use a trusted local machine.

For a local check, bind HTTP to `127.0.0.1` and `[::1]` on a free port such
as 8080. Open `http://localhost:8080/health`. Keep HTTP on loopback only
and use disposable credentials. No certificate is needed for this check.

Before network access, the customer's infrastructure team supplies and
installs the certificate, configures the HTTPS binding for the service
hostname in IIS or a trusted reverse proxy, and restricts network access.
Verify the certificate with a client before sending credentials. Remove
unused HTTP bindings and replace test credentials. The API does not
redirect HTTP to HTTPS.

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

Extract to a clean application directory. In the installed `appsettings.json`, fill in `Authentication:Email` and `Authentication:Token`. Use a valid technical email and a unique API token. The distributed settings are empty. Keep source-controlled settings empty and restrict access to installed secrets. The process needs read access to application files and the CAOP data.

To generate a 64-character random key without a prefix, run the following
in a private PowerShell 7.4+ session and copy
the result into `Authentication:Token`.

```powershell
$alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_.~!@#$%&*+=?'
-join (1..64 | ForEach-Object { $alphabet[[Security.Cryptography.RandomNumberGenerator]::GetInt32($alphabet.Length)] })
```

API keys are case-sensitive and require at least 32 characters. Use only
`A-Z`, `a-z`, `0-9` and `-_.~!@#$%&*+=?`. The colon is reserved for the
separator between the email and token in Basic authentication.
Values that parse as GUIDs retain the original GUID comparison rules.
The all-zero GUID is invalid.

The standard optional `appsettings.{Environment}.json` overrides base values. Environment variables `Authentication__Email` and `Authentication__Token` override JSON. No external configuration path is required. Recycle the pool after rotating credentials.

An unavailable identity leaves the process running. Protected requests return `424 auth_not_configured` until both settings are valid at startup. With a configured identity, missing or incorrect Basic credentials return 401. The public `/health` endpoint reports CAOP state independently of authentication.

The application creates `Logs` at startup. If the root is read-only, pre-create `Logs` and grant Modify to the dedicated pool identity only on that subdirectory. Verify daily `Logs/api-*.log` output and the default retention of 30 files. Keep logs and installed settings outside any redistribution.

### Request limits

Set the following section in the installed `appsettings.json`. These are the
values supplied with Local.

```json
{
  "RateLimiting": {
    "RequestsPerIpPerMinute": 3000,
    "RequestsPerClientPerMinute": 1000
  }
}
```

Each value must be a positive integer. If a key is missing, the application
uses the previous limit for that key (300 per IP or 100 per client).
Environment variables `RateLimiting__RequestsPerIpPerMinute` and
`RateLimiting__RequestsPerClientPerMinute` override JSON. Recycle the IIS
pool or restart the process after changes.

Each process counts API requests per IP before authentication and per
technical identity after authentication. All callers sharing the credentials
share the client quota, even across different IPs. Each counter uses a fixed
one-minute window. The public `/health` endpoint is exempt.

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
`Data`. The package script validates the extracted files and runs the packaged DLL
with the .NET runtime on HTTP loopback using disposable credentials. It
checks public health, missing configuration, the Basic challenge, all four
API routes, rate limiting and sensitive data in console output and log files.
It leaves IIS and certificate stores untouched.

To repeat the check on a trusted manual ZIP, run

```powershell
dotnet run --file ./scripts/VerifyPackage.cs -c Release --no-launch-profile -- artifacts/local/ReverseGeocodeAPI-Local-1.0.3-win-x64-Manual.zip
```

Use the supplied metadata format. Match `inputFile` to `Continente_<edition>.gpkg`
and `output.tsvGz` (or `output.tsv`) to the configured export. Set `output.sha256`
to the SHA-256 of that file as distributed, including compression. The package
requires this hash. `inputSha256` identifies the original GeoPackage.
The export must use EPSG 4326 and a UTC creation time. Both `featuresSeen` and
`rowsWritten` must equal the number of parishes, with no skipped geometries.
CAOP 2025 is also checked against the approved hashes and 3,049 records.

Packaging uses PowerShell 7.4 or newer on Windows. The script writes the
manual Windows x64 ZIP and its SHA-256 file under `artifacts/local`.
The ZIP contains `INSTALL.txt` and the versioned application folder with
empty credentials. CI verifies and uploads these two files on Local branch
pushes and manual runs. Deployment is manual.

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
      one-minute window exceeds the configured IP or client limit.
      Check that no API token appears in rate-limit warnings.

## 5. Roll back

Retain the previous application, runtime requirements, protected configuration and approved CAOP edition. Stop traffic and the pool before selecting a replacement. Restore the previous directory and configuration if verification fails. Restart and repeat the acceptance checks before restoring traffic.
