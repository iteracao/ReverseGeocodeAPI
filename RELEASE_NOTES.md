# ReverseGeocodeAPI Local 1.0.0

Based on the .NET 10 Cloud baseline `v1.0.9` at `1ab4c4d2ab2db8ab52e2d5776e2d2b94931e8191`.

- Replaced interactive sign-in and SQLite token management with one configured technical identity. Basic authentication retains the existing GUID format.
- Removed the standalone test page and its static assets. Development opens Swagger UI at `/`. The [usage guide](README.md) includes PowerShell 7 examples for all four API operations.
- Added `424 auth_not_configured` for protected API requests when startup settings are missing or invalid. Invalid caller credentials still return 401.
- Preserved the original MVC lookup, dataset discovery, public health response, on-demand loading, request limits and Problem Details.
- Added the flat parish list and complete GeoJSON boundaries for the same active dataset.
- Prepared manual IIS distribution with a ZIP and SHA-256. See [installation and acceptance checks](DEPLOYMENT.md).
