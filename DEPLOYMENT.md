# Install ReverseGeocodeAPI Local on .NET 10

Each release ships with a specific CAOP edition. Install each new CAOP edition
in a separate IIS site with its own application pool and physical directory.

## Quick install on this PC

For a **new local IIS site**, enable IIS on Windows x64, then install the
[.NET 10 Hosting Bundle](https://dotnet.microsoft.com/en-us/download/dotnet/10.0).
Restart Windows if required. Choose **one** deployment method and check the
download's SHA-256 against a trusted release checksum. No SDK is required.

### Manual deployment

1. Extract `*-Manual.zip` to a working directory. Open `INSTALL.txt`, which
   includes the certificate commands, IIS settings and verification steps.
2. Copy the versioned folder to `C:\`. For Local 1.0.2 the path is
   `C:\ReverseGeocodeAPI-Local-1.0.2`. Keep each version in its own folder.
3. Restrict permissions before entering the technical email and a fresh API token
   in the installed `appsettings.json`. Use the permissions below.
4. Create an IIS pool and site both named `ReverseGeocodeAPI-Local-1.0.2`.
   Set the pool identity to NetworkService. Set anonymous authentication
   to use the application pool identity. Choose the site bindings below.
5. Test `/health`, sign in to `/api/v1/datasets` and refresh `/health`.
   The initial `starting` status should change to `ok` with 3,049 records for CAOP 2025.

### Shared settings for manual and guided setup

The folder, site and pool follow the application release version. All three use
`ReverseGeocodeAPI-Local-<version>`. Give Administrators and SYSTEM Full control.
Grant Network Service Read and execute on the application and Modify on `Logs`
only. Remove broad inherited grants from the new folder. Other services running
as Network Service can also read the credentials. Use a trusted local machine.

Choose HTTPS, HTTP or both on one site. For each enabled protocol, bind both
`127.0.0.1` and `[::1]` to the same port. Use different ports for different
protocols. Clients must use the scheme and port from the binding they select.
Local 1.0.2 does not redirect between protocols or emit HSTS. IIS, proxies and
browser policies can still require HTTPS. If testing HTTP, keep Require SSL
and HTTP Redirect off for this isolated test site.

| Protocol | Example URL | Certificate |
|---|---|---|
| HTTPS (recommended) | `https://localhost:8443/health` | Required |
| HTTP (local tests) | `http://localhost:8080/health` | None |

Use HTTPS-only bindings for real credentials. HTTP sends Basic credentials
unencrypted even if a redirect follows. Only test it on loopback with a
disposable identity. For HTTPS use a trusted `localhost` certificate
with a private key in Local Machine > Personal. If necessary, create a 30-day
local test certificate and trust its public part for the current Windows user.
After testing, remove only that temporary certificate from both stores once no
site uses it. Expiration does not remove the entries. No firewall opening is needed.

### Optional guided setup

1. Double-click `*-Setup.exe` and approve elevation. Setup verifies the embedded
   ZIP, release version, empty credentials and CAOP export. It checks IIS, the
   hosting module, runtime and destination.
2. Choose HTTPS (default), HTTP or BOTH. Confirm each suggested free port and
   the technical email (default `api@localhost.local`). Enter `y` to proceed.
   HTTP-only setup skips certificates. For HTTPS, if no suitable trusted RSA
   certificate exists, setup creates the temporary certificate described above.
3. Setup creates the protected directory, checks the API binary version, writes
   a new random API token, sets Production and creates the pool, site and selected bindings.
4. Setup checks both loopback addresses, the Basic challenge, credentials,
   active dataset and record count. It checks Cantanhede for CAOP 2025.
   Open the displayed health URL. Read the credentials from `Authentication`
   in the installed `appsettings.json` as an administrator. Keep the token private.

To check the package and local prerequisites without installing, run
`.\ReverseGeocodeAPI-Local-1.0.2-win-x64-Setup.exe --preview` in a terminal.
Use `--preview --http` or `--preview --both` for the other modes. Setup
suggests free ports starting at 8443 for HTTPS and 8080 for HTTP. Preview may
need administrator access to read IIS.
Setup stops for an existing site, pool, folder or busy port. It never upgrades
an existing installation. On failure it attempts to roll back new resources
and reports cleanup errors. Keep the ZIP for manual deployment, upgrades or
access from other machines. The following manual steps are optional after setup.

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

Guided setup generates a 64-character random key without a prefix. For a
manual installation, run this in a private PowerShell 7.4+ session and copy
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
`Data`. The package script runs the API loader on the extracted files.

Use the supplied metadata format. Match `inputFile` to `Continente_<edition>.gpkg`
and `output.tsvGz` (or `output.tsv`) to the configured export. Set `output.sha256`
to the SHA-256 of that file as distributed, including compression. The package
requires this hash. `inputSha256` identifies the original GeoPackage.
The export must use EPSG 4326 and a UTC creation time. Both `featuresSeen` and
`rowsWritten` must equal the number of parishes, with no skipped geometries.
CAOP 2025 is also checked against the approved hashes and 3,049 records.

Packaging uses PowerShell 7.4 or newer on Windows. The script produces a framework-dependent Windows x64 release ZIP, a manual ZIP with versioned folder and guide, and a single-file setup executable, each with a SHA-256 file under `artifacts/local`. It validates empty credentials, the IIS handler, the version and the supplied CAOP export. The ZIP excludes `wwwroot` and installation-specific files. CI builds and verifies all three packages, then uploads them on Local branch pushes and manual runs. There is no deployment step.

To wrap an existing trusted ZIP without republishing the API, use
`pwsh -File ./scripts/build-manual.ps1 -Zip <release.zip> -Sha256 <trusted-hash>`
for manual installation or replace `build-manual.ps1` with `build-setup.ps1`
for the executable.
The build runs the executable with `--verify-package` to validate the embedded
ZIP, data and disposable configuration without modifying IIS or certificates.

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
