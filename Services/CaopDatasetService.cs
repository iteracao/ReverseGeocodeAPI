using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NetTopologySuite.Geometries;
using NetTopologySuite.Index.Strtree;
using NetTopologySuite.IO;
using ReverseGeocodeApi.Models;

namespace ReverseGeocodeApi.Services;

// A complete, read-only edition. Both indexes share the same records and geometries.
public sealed class CaopDatasetService
{
    private const string Header = "DICOFRE\tFREGUESIA\tCONCELHO\tDISTRITO\tAREA_HA\tDESCRICAO\tWKT_4326";
    private readonly Dictionary<string, FreguesiaRecord> _byCode = new(StringComparer.Ordinal);
    private readonly STRtree<FreguesiaRecord> _spatial = new();
    public string Dataset { get; }
    public string CreatedAtUtc { get; }
    public DateOnly ReferenceDate { get; }
    public ParishList Parishes { get; }
    public static bool IsCode(string value) => Regex.IsMatch(value, @"\A[0-9]{4}[A-Z0-9]{2}\z");

    public CaopDatasetService(CaopOptions options, string dataRoot, CancellationToken ct = default)
    {
        Dataset = options.ActiveDataset;
        var folder = Path.Combine(dataRoot, Dataset);
        using var metadata = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "metadata.json")));
        var meta = metadata.RootElement;
        var counts = meta.GetProperty("counts");
        var expected = counts.GetProperty("rowsWritten").GetInt32();
        var output = meta.GetProperty("output");
        var order = meta.GetProperty("coordinateOrder").GetString();
        CreatedAtUtc = meta.GetProperty("createdAtUtc").GetString() ?? "";
        ReferenceDate = DateOnly.ParseExact(meta.GetProperty("referenceDate").GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (Dataset != meta.GetProperty("dataset").GetString() ||
            (Dataset == "CAOP2025" && (expected != 3049 || ReferenceDate != new DateOnly(2025, 12, 31))) ||
            expected <= 0 || counts.GetProperty("featuresSeen").GetInt32() != expected ||
            counts.GetProperty("skippedNoGeom").GetInt32() != 0 ||
            counts.GetProperty("skippedBadGeom").GetInt32() != 0 ||
            order is not ("LatLon" or "LonLat") ||
            meta.GetProperty("srs").GetProperty("targetEpsg").GetInt32() != 4326 ||
            output.GetProperty("tsvGz").GetString() != "freguesias.tsv.gz" ||
            !CreatedAtUtc.EndsWith('Z') || !DateTimeOffset.TryParse(CreatedAtUtc, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var created) || ReferenceDate > DateOnly.FromDateTime(created.UtcDateTime))
            throw new InvalidDataException("Invalid edition metadata.");

        // Check the exact file we read, with a single handle and no concurrent writers.
        using var file = File.OpenRead(Path.Combine(folder, "freguesias.tsv.gz"));
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(file)), output.GetProperty("sha256").GetString(),
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Dataset checksum mismatch.");
        file.Position = 0;
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, new UTF8Encoding(false, true));
        if (reader.ReadLine() != Header)
            throw new InvalidDataException("Invalid dataset header.");

        var wkt = new WKTReader();
        var districts = new Dictionary<string, string>();
        var municipalities = new Dictionary<string, string>();
        var items = new List<Parish>();
        while (reader.ReadLine() is { } line)
        {
            ct.ThrowIfCancellationRequested();
            var fields = line.Split('\t', 7);
            if (fields.Length != 7 || fields.Any(string.IsNullOrWhiteSpace) ||
                !IsCode(fields[0]) || fields[6].Contains('\t') ||
                !double.TryParse(fields[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var area) ||
                !double.IsFinite(area) || area <= 0)
                throw new InvalidDataException("Invalid parish data.");

            var parish = new Parish(fields[0], fields[1], fields[2], fields[3]);
            CheckName(districts, parish.Dicofre[..2], parish.Distrito);
            CheckName(municipalities, parish.Dicofre[..4], parish.Concelho);
            var shape = wkt.Read(fields[6]);
            if (shape.SRID is not (0 or -1 or 4326))
                throw new InvalidDataException("Unexpected geometry coordinate system.");
            if (order == "LatLon") shape.Apply(SwapAxes.Instance);
            shape.SRID = 4326;
            if (shape is not (Polygon or MultiPolygon) || shape.IsEmpty ||
                !Mainland.Contains(shape.EnvelopeInternal) || !shape.IsValid)
                throw new InvalidDataException("Invalid parish geometry.");

            var record = new FreguesiaRecord(items.Count, parish, area, fields[5], shape);
            if (!_byCode.TryAdd(parish.Dicofre, record))
                throw new InvalidDataException("Duplicate DICOFRE.");
            items.Add(parish);
            _spatial.Insert(shape.EnvelopeInternal, record);
        }

        if (items.Count != expected)
            throw new InvalidDataException("Incomplete dataset.");
        _spatial.Build();
        Parishes = new ParishList(Dataset, items.Count, items.AsReadOnly());
    }

    private static void CheckName(Dictionary<string, string> names, string key, string name)
    {
        if (!names.TryAdd(key, name) && names[key] != name)
            throw new InvalidDataException("Conflicting administrative names.");
    }

    private static readonly Envelope Mainland = new(-9.7, -6.0, 36.8, 42.3);

    public ReverseGeocodeResult? ReverseGeocode(double lat, double lon)
    {
        if (!Mainland.Contains(lon, lat)) return null;
        var point = new Point(lon, lat) { SRID = 4326 };
        // Preserve the Cloud tie-break at a shared boundary.
        foreach (var record in _spatial.Query(point.EnvelopeInternal).OrderBy(r => r.Sequence))
        {
            if (!record.Geometry.Covers(point)) continue;
            return new ReverseGeocodeResult
            {
                Dataset = Dataset,
                DatasetCreatedAtUtc = CreatedAtUtc,
                Dicofre = record.Parish.Dicofre,
                Freguesia = record.Parish.Freguesia,
                Concelho = record.Parish.Concelho,
                Distrito = record.Parish.Distrito,
                AreaHa = record.AreaHa,
                Descricao = record.Descricao
            };
        }
        return null;
    }

    public ParishFeature? GeometryFor(string dicofre) =>
        _byCode.TryGetValue(dicofre, out var record)
            ? new ParishFeature(Dataset, ReferenceDate, record.Parish, record.Geometry)
            : null;

    // Normalise the source once. The spatial index and GeoJSON now both use X = longitude.
    private sealed class SwapAxes : ICoordinateSequenceFilter
    {
        public static readonly SwapAxes Instance = new();
        public bool Done => false;
        public bool GeometryChanged => true;
        public void Filter(CoordinateSequence sequence, int i)
        {
            var lat = sequence.GetX(i);
            sequence.SetX(i, sequence.GetY(i));
            sequence.SetY(i, lat);
        }
    }
}
