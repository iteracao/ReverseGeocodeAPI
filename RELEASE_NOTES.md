# ReverseGeocodeAPI Local 1.0.2

- Local setup generates a 64-character random API token without a prefix.
  Existing non-empty GUIDs remain valid. For custom keys, use at least 32
  characters from `A-Z`, `a-z`, `0-9` and `-_.~!@#$%&*+=?`. Keys are
  case-sensitive. Continue using the technical email and token with HTTP Basic.
- Configure `RateLimiting:RequestsPerIpPerMinute` and
  `RateLimiting:RequestsPerClientPerMinute` in `appsettings.json`. New packages
  allow 3,000 requests per IP and 1,000 per technical identity per minute.
  Missing keys retain the previous limits of 300 and 100 respectively.
  Restart the service after changes.
- The Windows x64 packages include CAOP 2025 for all 3,049 mainland parishes.
  Choose the guided IIS installer, the manual installation ZIP or the
  application ZIP. Verify the matching SHA-256 file before installation.
  Use HTTPS for live credentials.

## ReverseGeocodeAPI Local 1.0.1

- IIS or Kestrel bindings determine the available protocols. API and health
  requests keep the client's scheme. The application no longer redirects HTTP
  to HTTPS or sends HSTS. Use HTTPS for real Basic credentials.
- Manual and guided packages use a versioned folder, pool and IIS site. Setup
  supports HTTPS, HTTP for loopback testing, or both on distinct ports.
- The [deployment guide](DEPLOYMENT.md) covers Network Service permissions,
  certificate selection and verification.

## ReverseGeocodeAPI Local 1.0.0

Based on the .NET 10 Cloud baseline `v1.0.9` at `1ab4c4d2ab2db8ab52e2d5776e2d2b94931e8191`.

- Replaced interactive sign-in and SQLite token management with one configured technical identity. Basic authentication retains the existing GUID format.
- Removed the standalone test page and its static assets. Development opens Swagger UI at `/`. The [usage guide](README.md) includes PowerShell 7 examples for all four API operations.
- Added `424 auth_not_configured` for protected API requests when startup settings are missing or invalid. Invalid caller credentials still return 401.
- Preserved the original MVC lookup, dataset discovery, public health response, on-demand loading, request limits and Problem Details.
- Added the flat parish list and complete GeoJSON boundaries for the same active dataset.
- Prepared manual IIS distribution with a ZIP and SHA-256. See [installation and acceptance checks](DEPLOYMENT.md).
