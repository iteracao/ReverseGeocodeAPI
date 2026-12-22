using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using ReverseGeocodeApi.Models;
using ReverseGeocodeApi.Services;

namespace ReverseGeocodeApi.Tests;

public sealed class EditionTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private const string First = "POLYGON ((-9 40,-8 40,-8 41,-9 41,-9 40),(-8.8 40.2,-8.8 40.4,-8.6 40.4,-8.6 40.2,-8.8 40.2))";
    private const string Second = "POLYGON ((-8 40,-7 40,-7 41,-8 41,-8 40))";
    private static readonly CaopOptions Options = new("CAOP2025-test");

    private void Write(string fault = "")
    {
        var folder = _root.CreateSubdirectory(Options.ActiveDataset);
        var path = Path.Combine(folder.FullName, "freguesias.tsv.gz");
        using (var stream = new GZipStream(File.Create(path), CompressionLevel.Fastest))
        using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
        {
            writer.WriteLine("DICOFRE\tFREGUESIA\tCONCELHO\tDISTRITO\tAREA_HA\tDESCRICAO\tWKT_4326");
            writer.WriteLine("010101\tOne\tA\tB\t10\tOne\t" + First);
            var code = fault == "duplicate" ? "010101" : "0101FA";
            var name = fault == "hierarchy" ? "X" : "A";
            var shape = fault == "geometry" ? "POLYGON ((-8 40,-7 41,-7 40,-8 41,-8 40))" :
                fault == "srid" ? "SRID=3763;" + Second : Second;
            writer.WriteLine($"{code}\tTwo\t{name}\tB\t20\tTwo\t{shape}");
        }

        int count = fault == "count" ? 3 : 2;
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        var manifest = new
        {
            dataset = fault == "edition" ? "CAOP2024" : Options.ActiveDataset,
            referenceDate = fault == "future" ? "2026-02-01" : "2025-12-31", createdAtUtc = "2026-01-01T00:00:00Z",
            coordinateOrder = fault == "axes" ? "LatLon" : "LonLat",
            counts = new { rowsWritten = count, featuresSeen = count, skippedBadGeom = 0, skippedNoGeom = 0 },
            output = new { tsvGz = "freguesias.tsv.gz", sha256 = fault == "hash" ? "" : hash },
            srs = new { targetEpsg = fault == "srs" ? 0 : 4326 }
        };
        File.WriteAllText(Path.Combine(folder.FullName, "metadata.json"), JsonSerializer.Serialize(manifest));
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("count")]
    [InlineData("geometry")]
    [InlineData("axes")]
    [InlineData("srs")]
    [InlineData("hierarchy")]
    [InlineData("edition")]
    [InlineData("hash")]
    [InlineData("srid")]
    [InlineData("future")]
    public void InvalidCandidateDoesNotAlterLoadedEdition(string fault)
    {
        Write();
        var original = new CaopDatasetService(Options, _root.FullName);
        Write(fault);
        Assert.Throws<InvalidDataException>(() => new CaopDatasetService(Options, _root.FullName));
        Assert.Equal(2, original.Parishes.Count);
        Assert.Equal("0101FA", original.ReverseGeocode(40.5, -7.5)?.Dicofre);
        Assert.NotNull(original.GeometryFor("0101FA"));
    }

    [Fact]
    public void SharedEdgeKeepsSourceOrderAndHolesAreExcluded()
    {
        Write();
        var data = new CaopDatasetService(Options, _root.FullName);
        Assert.Equal("010101", data.ReverseGeocode(40.5, -8.000001)?.Dicofre);
        Assert.Equal("010101", data.ReverseGeocode(40.5, -8)?.Dicofre);
        Assert.Equal("0101FA", data.ReverseGeocode(40.5, -7.999999)?.Dicofre);
        Assert.Null(data.ReverseGeocode(40.3, -8.7));
    }

    [Fact]
    public async Task SinglePolygonKeepsItsInteriorRing()
    {
        Write();
        var feature = new CaopDatasetService(Options, _root.FullName).GeometryFor("010101");
        Assert.NotNull(feature);
        var http = new DefaultHttpContext { RequestAborted = TestContext.Current.CancellationToken };
        using var buffer = new MemoryStream();
        http.Response.Body = buffer;
        await feature.ExecuteAsync(http);
        await http.Response.BodyWriter.FlushAsync(TestContext.Current.CancellationToken);
        using var document = JsonDocument.Parse(buffer.ToArray());
        var shape = document.RootElement.GetProperty("geometry");
        Assert.Equal("Polygon", shape.GetProperty("type").GetString());
        Assert.Equal(2, shape.GetProperty("coordinates").GetArrayLength());
    }

    public void Dispose() => _root.Delete(true);
}
