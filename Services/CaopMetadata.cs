using System.Text.Json;

namespace ReverseGeocodeApi.Services;

internal sealed record CaopMetadata(int Rows, string CreatedAtUtc, string? Sha256)
{
    public static CaopMetadata Read(string path, string edition, string fileName)
    {
        using var stream = File.OpenRead(path);
        using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var root = doc.RootElement;
        var source = root.GetProperty("inputFile").GetString();
        if (!string.Equals(source, $"Continente_{edition}.gpkg", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("CAOP source and active edition do not match.");

        if (root.TryGetProperty("layer", out var layer) &&
            (layer.GetProperty("name").GetString() != "cont_freguesias" ||
             layer.GetProperty("geomType").GetString() is not ("wkbPolygon" or "wkbMultiPolygon")))
            throw new InvalidDataException("Invalid CAOP parish layer.");

        var output = root.GetProperty("output");
        var gzip = fileName.EndsWith(".tsv.gz", StringComparison.OrdinalIgnoreCase);
        if ((!gzip && !fileName.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase)) ||
            output.GetProperty(gzip ? "tsvGz" : "tsv").GetString() != fileName ||
            output.TryGetProperty(gzip ? "tsv" : "tsvGz", out _))
            throw new InvalidDataException("CAOP output and configured TSV do not match.");

        var counts = root.GetProperty("counts");
        var rows = counts.GetProperty("rowsWritten").GetInt32();
        if (rows <= 0 || counts.GetProperty("featuresSeen").GetInt32() != rows ||
            counts.GetProperty("skippedNoGeom").GetInt32() != 0 ||
            counts.GetProperty("skippedBadGeom").GetInt32() != 0)
            throw new InvalidDataException("Incomplete CAOP export or inconsistent metadata counts.");

        if (root.GetProperty("srs").GetProperty("targetEpsg").GetInt32() != 4326)
            throw new InvalidDataException("Expected a WGS 84 export (EPSG 4326).");

        var created = root.GetProperty("createdAtUtc");
        if (!created.TryGetDateTimeOffset(out var stamp) || stamp.Offset != TimeSpan.Zero ||
            !(created.GetString()!.EndsWith('Z') || created.GetString()!.EndsWith("+00:00", StringComparison.Ordinal)))
            throw new InvalidDataException("Invalid UTC export timestamp.");

        // inputSha256 identifies the source GeoPackage, not the distributed TSV.
        if (root.TryGetProperty("inputSha256", out var sourceHash))
            ValidateHash(sourceHash);
        var sha256 = output.TryGetProperty("sha256", out var hash) ? ValidateHash(hash) : null;
        return new CaopMetadata(rows, created.GetString()!, sha256);
    }

    private static string ValidateHash(JsonElement value)
    {
        var hash = value.GetString();
        if (hash is not { Length: 64 } || !hash.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("Invalid SHA-256 in CAOP metadata.");
        return hash;
    }
}
