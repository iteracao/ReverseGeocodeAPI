using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ReverseGeocodeApi.Models;
using ReverseGeocodeApi.Services;

namespace ReverseGeocodeApi.Tests.Services;

public sealed class CaopDatasetServiceTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("caop-test-");
    private const string Header = "DICOFRE\tFREGUESIA\tCONCELHO\tDISTRITO\tAREA_HA\tDESCRICAO\tWKT_4326";
    private const string Polygon = "POLYGON ((40 -9,40 -8,41 -8,41 -9,40 -9))";
    private const string First = "060334\tFirst\tCity\tDistrict\t10.5\tFirst\t" + Polygon;
    private const string Second = "0603FA\tSecond\tCity\tDistrict\t12.5\tSecond\tPOLYGON ((41 -9,41 -8,42 -8,42 -9,41 -9))";
    private const string TwoRows = Header + "\n" + First + "\n" + Second;
    private string Metadata => Path.Combine(_root.FullName, "fixture", "metadata.json");

    public void Dispose() => _root.Delete(true);

    private CaopDatasetService Service(string order = "LatLon", string file = "freguesias.tsv") =>
        new(Options.Create(new CaopOptions
        {
            DataRoot = _root.FullName, ActiveDataset = "fixture", CoordinateOrder = order, TsvFile = file
        }), NullLogger<CaopDatasetService>.Instance);

    private void WriteDataset(string text, int rows = 2, bool gzip = false)
    {
        var folder = _root.CreateSubdirectory("fixture");
        var name = gzip ? "freguesias.tsv.gz" : "freguesias.tsv";
        var path = Path.Combine(folder.FullName, name);
        if (gzip)
        {
            using var stream = new GZipStream(File.Create(path), CompressionLevel.Optimal);
            stream.Write(Encoding.UTF8.GetBytes(text));
        }
        else File.WriteAllText(path, text);

        File.WriteAllText(Metadata, JsonSerializer.Serialize(new
        {
            inputFile = "Continente_fixture.gpkg",
            srs = new { targetEpsg = 4326 },
            createdAtUtc = "2026-03-05T00:00:00Z",
            counts = new { featuresSeen = rows, rowsWritten = rows, skippedNoGeom = 0, skippedBadGeom = 0 },
            output = new Dictionary<string, string> { [gzip ? "tsvGz" : "tsv"] = name }
        }));
    }

    private static void AssertUnavailable(CaopDatasetService service)
    {
        Assert.Throws<InvalidDataException>(() => service.GetActiveDatasetInfo());
        Assert.False(service.IsLoaded);
        Assert.Equal(0, service.LoadedRecordCount);
        Assert.Null(service.LoadedDatasetCreatedAtUtc);
    }

    [Fact]
    public void OutsidePortugal_DoesNotLoadMissingEdition()
    {
        var service = Service();
        Assert.Null(service.ReverseGeocode(51.5, -0.12));
        Assert.False(service.IsLoaded);
        AssertUnavailable(service);
    }

    [Theory]
    [InlineData("0603FA", "060334")]
    [InlineData("0603FA", "0603fa")]
    [InlineData("0603FA", "603FA")]
    [InlineData("Second", " First ")]
    [InlineData("Second", " ")]
    [InlineData("City", "Other")]
    [InlineData("District", "Other")]
    [InlineData("12.5", "")]
    [InlineData("12.5", "unknown")]
    [InlineData("12.5", "NaN")]
    [InlineData("12.5", "Infinity")]
    [InlineData("12.5", "0")]
    [InlineData("12.5", "-1")]
    [InlineData("12.5", "12,5")]
    [InlineData("12.5", "12\t5")]
    [InlineData("12.5\t", "")]
    public void InvalidSecondRow_RejectsWholeEdition(string before, string after)
    {
        WriteDataset(Header + "\n" + First + "\n" + Second.Replace(before, after));
        AssertUnavailable(Service());
    }

    [Theory]
    [InlineData("bad WKT")]
    [InlineData(Polygon + " trailing text")]
    [InlineData(Polygon + " " + Polygon)]
    [InlineData("SRID=3857;" + Polygon)]
    [InlineData("POLYGON ((40 -9,41 -8,NaN -8,40 -9))")]
    [InlineData("POLYGON EMPTY")]
    [InlineData("MULTIPOLYGON EMPTY")]
    [InlineData("POINT (40 -8)")]
    [InlineData("POLYGON ((40 -9,41 -8,41 -9,40 -8,40 -9))")]
    [InlineData("POLYGON ((40 -9,41 -8,40 -8,41 -9))")]
    [InlineData("POLYGON ((40 -9,41 -8,44 -8,40 -9))")]
    [InlineData("POLYGON ((-9 40,-8 40,-8 41,-9 40))")]
    public void InvalidGeometry_IsRejected(string wkt)
    {
        WriteDataset(Header + "\n" + First.Replace(Polygon, wkt), 1);
        AssertUnavailable(Service());
    }

    [Theory]
    [InlineData("DICOFRE", "OTHER")]
    [InlineData("WKT_4326", "WKT_3857")]
    [InlineData(Second, "\n" + Second)]
    [InlineData("\n" + Second, "")]
    [InlineData("\n" + Second, "\n" + Second + "\n060335\tThird\tCity\tDistrict\t3\tThird\t" + Polygon)]
    public void InvalidStructureOrCount_IsRejected(string before, string after)
    {
        WriteDataset(TwoRows.Replace(before, after));
        AssertUnavailable(Service());
    }

    [Theory]
    [InlineData("Continente_fixture", "Continente_other")]
    [InlineData("freguesias.tsv", "different.tsv")]
    [InlineData("4326", "3857")]
    [InlineData("featuresSeen\":2", "featuresSeen\":3")]
    [InlineData("skippedNoGeom\":0", "skippedNoGeom\":1")]
    [InlineData("skippedBadGeom\":0", "skippedBadGeom\":1")]
    [InlineData("\"srs\":", "\"layer\":{\"name\":\"other\",\"geomType\":\"wkbMultiPolygon\"},\"srs\":")]
    [InlineData("\"srs\":", "\"inputSha256\":\"wrong\",\"srs\":")]
    [InlineData("\"srs\":", "\"srs\":{},\"srs\":")]
    [InlineData("createdAtUtc", "missing")]
    [InlineData("00:00:00Z", "00:00:00")]
    [InlineData("\"tsv\":", "\"sha256\":\"bad\",\"tsv\":")]
    [InlineData("\"tsv\":", "\"sha256\":\"0000000000000000000000000000000000000000000000000000000000000000\",\"tsv\":")]
    public void InconsistentMetadata_IsRejected(string before, string after)
    {
        WriteDataset(TwoRows);
        File.WriteAllText(Metadata, File.ReadAllText(Metadata).Replace(before, after));
        AssertUnavailable(Service());
    }

    [Theory]
    [InlineData("crc")]
    [InlineData("truncated")]
    public void DamagedGzip_IsRejectedEvenWithoutHash(string fault)
    {
        WriteDataset(TwoRows, gzip: true);
        var path = Path.Combine(_root.FullName, "fixture", "freguesias.tsv.gz");
        var data = File.ReadAllBytes(path);
        if (fault == "crc") data[^8] ^= 1;
        else data = data[..^8];
        File.WriteAllBytes(path, data);
        AssertUnavailable(Service(file: "freguesias.tsv.gz"));
    }

    [Theory]
    [InlineData(false, "060334")]
    [InlineData(true, "0603FA")]
    public void SharedEdge_UsesSourceOrderOnlyOnTheBoundary(bool reverse, string expected)
    {
        WriteDataset(reverse ? Header + "\n" + Second + "\n" + First : TwoRows);
        var service = Service();

        Assert.Equal("060334", service.ReverseGeocode(40.999999, -8.5)?.Dicofre);
        Assert.Equal(expected, service.ReverseGeocode(41, -8.5)?.Dicofre);
        Assert.Equal("0603FA", service.ReverseGeocode(41.000001, -8.5)?.Dicofre);
    }

    [Fact]
    public void InvalidReplacement_DoesNotChangeAlreadyLoadedIndexes()
    {
        WriteDataset(TwoRows);
        var original = Service();
        original.GetActiveDatasetInfo();

        WriteDataset(Header + "\n" + First);
        AssertUnavailable(Service());

        Assert.Equal(2, original.ListParishes().Count);
        Assert.Equal("0603FA", original.ReverseGeocode(41.5, -8.5)?.Dicofre);
        Assert.Equal("0603FA", original.GetParishGeometry("0603FA")?.Id);
    }

    [Fact]
    public void FailedLoad_NeverServesPartialResults_AndCanRecover()
    {
        var service = Service();
        WriteDataset(Header + "\n" + First);
        Assert.Throws<InvalidDataException>(() => service.GetParishGeometry("060334"));
        Assert.Throws<InvalidDataException>(() => service.ListParishes());
        Assert.Throws<InvalidDataException>(() => service.ReverseGeocode(40.5, -8.5));
        WriteDataset(TwoRows);
        File.Delete(Metadata);
        AssertUnavailable(service);
        WriteDataset(TwoRows);
        Assert.Equal("060334", service.ReverseGeocode(40.5, -8.5)?.Dicofre);
        Assert.Equal("0603FA", service.GetParishGeometry("0603FA")?.Id);
        Assert.Equal(2, service.LoadedRecordCount);
    }

    [Theory]
    [InlineData("LatLon", "POLYGON ((40 -9,40 -8,41 -8,41 -9,40 -9),(40.2 -8.8,40.4 -8.8,40.4 -8.6,40.2 -8.6,40.2 -8.8))")]
    [InlineData("LonLat", "POLYGON ((-9 40,-8 40,-8 41,-9 41,-9 40),(-8.8 40.2,-8.8 40.4,-8.6 40.4,-8.6 40.2,-8.8 40.2))")]
    public void Geometry_PreservesPolygonHolesAndOriginalLookup(string order, string wkt)
    {
        WriteDataset(Header + "\n" + First.Replace(Polygon, wkt), 1);
        var service = Service(order);
        var feature = service.GetParishGeometry("060334");
        Assert.NotNull(feature);
        Assert.Equal("fixture", feature.Properties.Dataset);
        Assert.Equal("Polygon", feature.Geometry.Type);
        var rings = Assert.IsAssignableFrom<IEnumerable<IEnumerable<double[]>>>(feature.Geometry.Coordinates).ToArray();
        Assert.Equal(2, rings.Length);
        Assert.Equal(new double[] { -9, 40 }, rings[0].First());
        Assert.Null(service.ReverseGeocode(40.3, -8.7));
        Assert.Equal("060334", service.ReverseGeocode(40, -9)?.Dicofre);
    }
}
