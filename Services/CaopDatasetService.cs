namespace ReverseGeocodeApi.Services;

using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using NetTopologySuite.Geometries;
using NetTopologySuite.Index.Strtree;
using NetTopologySuite.IO;
using ReverseGeocodeApi.Models;


/// <summary>
/// Loads CAOP datasets from disk and answers reverse-geocoding queries.
/// V1: In-memory, no database.
/// </summary>
public sealed class CaopDatasetService : ICaopDatasetService
{
    private readonly ILogger<CaopDatasetService> _logger;
    private readonly CaopOptions _options;

    private volatile LoadedDataset? _active;
    private readonly object _loadLock = new();

    public CaopDatasetService(IOptions<CaopOptions> options, ILogger<CaopDatasetService> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>
    /// Gets the configured active dataset name.
    /// </summary>
    public string ActiveDatasetName => _options.ActiveDataset ?? "";

    /// <summary>
    /// Gets a value indicating whether the active dataset has already been loaded into memory.
    /// </summary>
    public bool IsLoaded => _active != null;

    /// <summary>
    /// Gets the number of loaded records in the active dataset, or zero if it has not been loaded yet.
    /// </summary>
    public int LoadedRecordCount => _active?.Records.Count ?? 0;

    /// <summary>
    /// Gets the active dataset creation timestamp in UTC, when available and after loading.
    /// </summary>
    public string? LoadedDatasetCreatedAtUtc => _active?.CreatedAtUtc;

    public DatasetInfo GetActiveDatasetInfo()
    {
        var dataset = GetActiveOrLoad();
        return new DatasetInfo
        {
            DatasetName = dataset.DatasetName,
            CreatedAtUtc = dataset.CreatedAtUtc
        };
    }

    internal LoadedDataset GetActiveOrLoad()
    {
        var current = _active;
        if (current != null) return current;

        lock (_loadLock)
        {
            current = _active;
            if (current != null) return current;

            try
            {
                current = LoadDataset(Req(_options.ActiveDataset, "Caop:ActiveDataset"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                or JsonException or KeyNotFoundException or TopologyException or InvalidOperationException or FormatException or ArgumentException)
            {
                var reason = ex switch
                {
                    InvalidDataException => ex.Message,
                    DirectoryNotFoundException => "Edition directory is missing.",
                    FileNotFoundException => "Metadata or TSV file is missing.",
                    JsonException or KeyNotFoundException or FormatException => "Invalid or incomplete metadata.",
                    DecoderFallbackException => "Invalid UTF-8 data.",
                    _ => ex.GetType().Name
                };
                _logger.LogError("CAOP load failed for {Dataset}: {Reason}", ActiveDatasetName, reason);
                throw new InvalidDataException("CAOP edition could not be loaded.", ex);
            }
            _active = current;
            return current;
        }
    }

    public IReadOnlyList<string> ListDatasets()
    {
        var root = ResolveDataRoot();
        if (!Directory.Exists(root)) return Array.Empty<string>();
        return Directory.GetDirectories(root)
            .Select(Path.GetFileName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToArray()!;
    }

    public ParishListResponse ListParishes()
    {
        var ds = GetActiveOrLoad();
        return new ParishListResponse(ds.DatasetName, ds.Records.Count,
            ds.Records.Values.Select(r => new ParishInfo(r.Dicofre, r.Freguesia, r.Concelho, r.Distrito)));
    }

    public ParishFeature? GetParishGeometry(string dicofre)
    {
        var ds = GetActiveOrLoad();
        if (!ds.Records.TryGetValue(dicofre, out var record)) return null;

        var properties = new ParishProperties(ds.DatasetName, ds.CreatedAtUtc, record.Dicofre,
            record.Freguesia, record.Concelho, record.Distrito);
        object coordinates = record.Geometry switch
        {
            Polygon polygon => PolygonCoordinates(polygon),
            MultiPolygon multi => multi.Geometries.Cast<Polygon>().Select(PolygonCoordinates),
            _ => throw new InvalidDataException("Expected a polygonal parish boundary.")
        };
        return new ParishFeature(record.Dicofre, properties, new ParishGeometry(record.Geometry.GeometryType, coordinates));
    }

    private IEnumerable<IEnumerable<double[]>> PolygonCoordinates(Polygon polygon)
    {
        yield return RingCoordinates(polygon.Shell, exterior: true);
        foreach (var hole in polygon.Holes)
            yield return RingCoordinates(hole, exterior: false);
    }

    private IEnumerable<double[]> RingCoordinates(LinearRing ring, bool exterior)
    {
        // Convert only the output. The original geometry and spatial index keep their source axes.
        var swap = !string.Equals(_options.CoordinateOrder, "LonLat", StringComparison.OrdinalIgnoreCase);
        var counterClockwise = swap ? !ring.IsCCW : ring.IsCCW;
        var points = ring.CoordinateSequence;
        for (var i = 0; i < points.Count; i++)
        {
            var index = counterClockwise == exterior ? i : points.Count - 1 - i;
            var x = points.GetX(index);
            var y = points.GetY(index);
            yield return swap ? [y, x] : [x, y];
        }
    }

    public ReverseGeocodeResult? ReverseGeocode(double lat, double lon)
    {
        if (!IsInsidePortugalPrecheck(lat, lon))
            return null;

        var ds = GetActiveOrLoad();
        var point = CreatePoint(lat, lon);
        var pointEnvelope = point.EnvelopeInternal;

        var candidates = ds.SpatialIndex.Query(pointEnvelope)
            .OrderBy(c => c.Sequence);

        foreach (var candidate in candidates)
        {
            var r = candidate.Record;
            if (!r.Envelope.Contains(point.Coordinate)) continue;

            if (r.Geometry.Covers(point))
            {
                return new ReverseGeocodeResult
                {
                    Dataset = ds.DatasetName,
                    DatasetCreatedAtUtc = ds.CreatedAtUtc,
                    Dicofre = r.Dicofre,
                    Freguesia = r.Freguesia,
                    Concelho = r.Concelho,
                    Distrito = r.Distrito,
                    AreaHa = r.AreaHa,
                    Descricao = r.Descricao
                };
            }
        }

        return null;
    }

    private static bool IsInsidePortugalPrecheck(double lat, double lon)
    {
        // Broad safety bounds for mainland Portugal; avoids expensive spatial lookup for obvious misses.
        // Intentional: dataset covers mainland Portugal only.
        // Azores and Madeira are excluded — no geometric data is present for those territories.
        var inContinental = lat >= 36.8 && lat <= 42.3 && lon >= -9.7 && lon <= -6.0;
        return inContinental;
    }

    private LoadedDataset LoadDataset(string datasetName)
    {
        var folder = ResolveDatasetFilePath(ResolveDataRoot(), datasetName, "edition");
        var metaPath = ResolveDatasetFilePath(folder, _options.MetadataFile, "metadata");
        var dataPath = ResolveDatasetFilePath(folder, _options.TsvFile, "TSV");
        var metadata = CaopMetadata.Read(metaPath, datasetName, _options.TsvFile);
        using var file = File.OpenRead(dataPath);
        if (metadata.Sha256 != null)
        {
            var hash = Convert.ToHexString(SHA256.HashData(file));
            if (!hash.Equals(metadata.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("CAOP export SHA-256 mismatch.");
            file.Position = 0;
        }

        _logger.LogInformation("Loading dataset {Dataset}", datasetName);
        using var gzip = dataPath.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? new CheckedGZipStream(file) : null;
        using var reader = new StreamReader((Stream?)gzip ?? file, new UTF8Encoding(false, true), false);
        const string header = "DICOFRE\tFREGUESIA\tCONCELHO\tDISTRITO\tAREA_HA\tDESCRICAO\tWKT_4326";
        if (reader.ReadLine()?.TrimStart('\uFEFF') != header)
            throw new InvalidDataException("Unexpected CAOP TSV header.");

        var wktReader = new WKTReader { IsStrict = true, IsOldNtsCoordinateSyntaxAllowed = false };
        var records = new Dictionary<string, FreguesiaRecord>(StringComparer.Ordinal);
        var districts = new Dictionary<string, string>();
        var municipalities = new Dictionary<string, string>();
        var names = new HashSet<(string Municipality, string Parish)>();
        var spatialIndex = new STRtree<IndexedFreguesiaRecord>();
        var lineNo = 1;
        while (reader.ReadLine() is { } line)
        {
            lineNo++;
            var fields = line.Split('\t');
            if (fields.Length != 7 || fields.Any(string.IsNullOrWhiteSpace))
                throw new InvalidDataException($"Missing or extra TSV fields at line {lineNo}.");

            var code = fields[0];
            if (!FreguesiaRecord.IsValidCode(code) || records.ContainsKey(code))
                throw new InvalidDataException($"Invalid or duplicate DICOFRE at line {lineNo}.");

            if (!MatchesName(districts, code[..2], fields[3]) ||
                !MatchesName(municipalities, code[..4], fields[2]) ||
                !names.Add((code[..4], fields[1].Trim().Normalize().ToUpperInvariant())))
                throw new InvalidDataException($"Inconsistent administrative names at line {lineNo}.");

            if (!double.TryParse(fields[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var area) ||
                !double.IsFinite(area) || area <= 0)
                throw new InvalidDataException($"Invalid area at line {lineNo}.");

            var geometry = ReadGeometry(wktReader, fields[6], lineNo);
            var record = new FreguesiaRecord
            {
                Dicofre = code, Freguesia = fields[1], Concelho = fields[2], Distrito = fields[3],
                AreaHa = area, Descricao = fields[5], Geometry = geometry, Envelope = geometry.EnvelopeInternal
            };
            records.Add(code, record);
            spatialIndex.Insert(record.Envelope, new IndexedFreguesiaRecord(records.Count, record));
        }

        gzip?.CheckLength();
        if (records.Count != metadata.Rows)
            throw new InvalidDataException($"Expected {metadata.Rows} CAOP records, read {records.Count}.");

        spatialIndex.Build();
        _logger.LogInformation("Loaded dataset {Dataset}: {Count} records", datasetName, records.Count);
        return new LoadedDataset(datasetName, metadata.CreatedAtUtc, records, spatialIndex);
    }

    private static bool MatchesName(Dictionary<string, string> names, string prefix, string value)
    {
        var name = value.Trim().Normalize();
        return names.TryAdd(prefix, name) || names[prefix] == name;
    }

    private Geometry ReadGeometry(WKTReader reader, string wkt, int lineNo)
    {
        Geometry geometry;
        try
        {
            // WKTReader stops after the first geometry, even if the field contains more data.
            var text = wkt.AsSpan().Trim();
            var start = text.IndexOf('(');
            if (start < 0 || !(text[..start].TrimEnd().Equals("POLYGON", StringComparison.OrdinalIgnoreCase) ||
                text[..start].TrimEnd().Equals("MULTIPOLYGON", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException($"Expected 2D polygon WKT at line {lineNo}.");

            var depth = 0;
            for (var i = start; i < text.Length; i++)
            {
                if (text[i] == '(') depth++;
                if (text[i] == ')') depth--;
                if (depth == 0 && i != text.Length - 1)
                    throw new InvalidDataException($"Trailing WKT data at line {lineNo}.");
            }
            geometry = reader.Read(wkt);
        }
        catch (Exception ex) when (ex is ParseException or ArgumentException or FormatException or OverflowException)
        {
            throw new InvalidDataException($"Invalid WKT at line {lineNo}.");
        }

        if (geometry is not (Polygon or MultiPolygon) || geometry.IsEmpty || !geometry.IsValid ||
            geometry is MultiPolygon multi && multi.Geometries.Any(part => part.IsEmpty))
            throw new InvalidDataException($"Invalid or empty polygon at line {lineNo}.");

        var box = geometry.EnvelopeInternal;
        var lonLat = string.Equals(_options.CoordinateOrder, "LonLat", StringComparison.OrdinalIgnoreCase);
        if (!(lonLat
            ? IsInsidePortugalPrecheck(box.MinY, box.MinX) && IsInsidePortugalPrecheck(box.MaxY, box.MaxX)
            : IsInsidePortugalPrecheck(box.MinX, box.MinY) && IsInsidePortugalPrecheck(box.MaxX, box.MaxY)))
            throw new InvalidDataException($"Coordinates outside mainland bounds at line {lineNo}.");

        return geometry;
    }

    // GZipStream verifies CRC when the trailer is present. Also reject a missing or truncated trailer.
    private sealed class CheckedGZipStream(FileStream file) : GZipStream(file, CompressionMode.Decompress, leaveOpen: true)
    {
        private long _bytes;

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = base.Read(buffer, offset, count);
            _bytes += read;
            return read;
        }

        public void CheckLength()
        {
            Span<byte> size = stackalloc byte[4];
            BaseStream.Seek(-size.Length, SeekOrigin.End);
            BaseStream.ReadExactly(size);
            if (System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(size) != (uint)_bytes)
                throw new InvalidDataException("Invalid gzip trailer or truncated export.");
        }
    }

    private string ResolveDataRoot()
    {
        var root = Req(_options.DataRoot, "Caop:DataRoot");
        if (Path.IsPathRooted(root)) return root;
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, root));
    }

    private Point CreatePoint(double lat, double lon)
    {
        // Note: WKT uses X,Y. Our builder exports coordinates as (lat, lon) => X=lat, Y=lon.
        // Allow overriding if needed.
        var order = _options.CoordinateOrder ?? "";
        return string.Equals(order, "LonLat", StringComparison.OrdinalIgnoreCase)
            ? new Point(lon, lat) { SRID = 4326 }
            : new Point(lat, lon) { SRID = 4326 };
    }

    private static string Req(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"Missing configuration value: {name}");
        return value;
    }

    private static string ResolveDatasetFilePath(string datasetDir, string fileName, string label)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            throw new InvalidOperationException($"{label} filename is required.");

        if (fileName is "." or ".." || Path.IsPathRooted(fileName))
            throw new InvalidOperationException($"{label} filename must be relative to dataset directory.");

        if (fileName.Contains(Path.DirectorySeparatorChar) || fileName.Contains(Path.AltDirectorySeparatorChar))
            throw new InvalidOperationException($"{label} filename must not contain path separators.");

        var datasetDirFull = Path.GetFullPath(datasetDir);
        var separator = Path.DirectorySeparatorChar.ToString();
        var datasetDirFullWithSep = datasetDirFull.EndsWith(separator, StringComparison.Ordinal)
            ? datasetDirFull
            : datasetDirFull + separator;

        var candidatePath = Path.GetFullPath(Path.Combine(datasetDirFull, fileName));
        if (!candidatePath.StartsWith(datasetDirFullWithSep, StringComparison.Ordinal))
            throw new InvalidOperationException($"{label} filename resolves outside dataset directory.");

        return candidatePath;
    }
}

public sealed record LoadedDataset(
    string DatasetName,
    string? CreatedAtUtc,
    IReadOnlyDictionary<string, FreguesiaRecord> Records,
    STRtree<IndexedFreguesiaRecord> SpatialIndex);

public sealed record IndexedFreguesiaRecord(
    int Sequence,
    FreguesiaRecord Record);


