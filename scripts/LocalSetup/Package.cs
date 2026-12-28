using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

internal sealed record Package(string Release, string Edition, int Records, string Hash)
{
    public string Name => $"ReverseGeocodeAPI-Local-{Release}";
    public string Folder => Path.Combine(@"C:\", Name);
    public string Settings => Path.Combine(Folder, "appsettings.json");

    public static Stream Open() => typeof(Package).Assembly.GetManifestResourceStream("local.zip")
        ?? throw new InvalidDataException("Missing release ZIP. Run scripts/build-setup.ps1.");

    public static Package Verify(Stream stream)
    {
        string hash = Convert.ToHexString(SHA256.HashData(stream));
        string? expected = typeof(Package).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "PayloadSha256").Value;
        if (!hash.Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Embedded release ZIP failed SHA-256 verification.");

        stream.Position = 0;
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        Stream Read(string name) => archive.GetEntry(name)?.Open()
            ?? throw new InvalidDataException($"Missing release file: {name}");
        JsonNode Json(string name)
        {
            using var file = Read(name);
            return JsonNode.Parse(file) ?? throw new InvalidDataException($"Empty {name}");
        }

        // The build takes the version from the release filename. Verify it against the payload.
        string release = typeof(Package).Assembly.GetName().Version!.ToString(3);
        if (Json("ReverseGeocodeApi.deps.json")["libraries"]?[$"ReverseGeocodeApi/{release}"] == null)
            throw new InvalidDataException($"The API in the ZIP does not match Local release {release}.");
        var settings = Json("appsettings.json");
        var auth = settings["Authentication"]!;
        var data = settings["Caop"]!;
        string edition = (string)data["ActiveDataset"]!;
        if (!Regex.IsMatch(edition, @"\ACAOP[A-Za-z0-9_-]+\z") ||
            (string?)data["DataRoot"] != "Data" || (string?)auth["Email"] != "" || (string?)auth["Token"] != "")
            throw new InvalidDataException("Expected a clean Local release with empty credentials and a CAOP edition.");

        var metadata = Json($"Data/{edition}/{data["MetadataFile"]}");
        int count = (int)metadata["counts"]!["rowsWritten"]!;
        using var export = Read($"Data/{edition}/{data["TsvFile"]}");
        if (count < 1 || !Convert.ToHexString(SHA256.HashData(export)).Equals(
            (string?)metadata["output"]!["sha256"], StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The CAOP export does not match its metadata.");
        using var exe = Read("ReverseGeocodeApi.exe");
        using var config = Read("web.config");
        var asp = XDocument.Load(config).Descendants("aspNetCore").Single();
        if ((string?)asp.Attribute("processPath") != @".\ReverseGeocodeApi.exe" || asp.Element("environmentVariables") != null)
            throw new InvalidDataException("Unexpected IIS configuration.");
        return new Package(release, edition, count, hash);
    }

    public void Extract(Stream stream, string folder, string email, string token)
    {
        stream.Position = 0;
        ZipFile.ExtractToDirectory(stream, folder);
        var binary = FileVersionInfo.GetVersionInfo(Path.Combine(folder, "ReverseGeocodeApi.dll"));
        if (binary.ProductName != "ReverseGeocodeAPI Local" || binary.FileVersion != $"{Release}.0")
            throw new InvalidDataException($"The application binary does not match Local release {Release}.");
        string file = Path.Combine(folder, "appsettings.json");
        var settings = JsonNode.Parse(File.ReadAllText(file))!;
        settings["Authentication"]!["Email"] = email;
        settings["Authentication"]!["Token"] = token;
        // This is a standalone JSON file. Keep '+' and '&' readable when copying the token.
        File.WriteAllText(file, settings.ToJsonString(new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }));

        string web = Path.Combine(folder, "web.config");
        var config = XDocument.Load(web);
        config.Descendants("aspNetCore").Single().Add(new XElement("environmentVariables",
            new[] { "DOTNET_ENVIRONMENT", "ASPNETCORE_ENVIRONMENT" }.Select(name =>
                new XElement("environmentVariable", new XAttribute("name", name), new XAttribute("value", "Production")))));
        config.Save(web);
        Directory.CreateDirectory(Path.Combine(folder, "Logs"));
    }
}
