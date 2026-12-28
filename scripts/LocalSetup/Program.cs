using System.Diagnostics;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using ReverseGeocodeApi.Security;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        bool interactive = args.Length == 0;
        bool pause = interactive && !Console.IsInputRedirected;
        try
        {
            if (!interactive && args is not ["--preview"] and not ["--preview", "--http" or "--both"] and not ["--verify-package"])
                throw new ArgumentException("Run without arguments for setup, or use --preview [--http|--both] or --verify-package.");
            if (interactive && !new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
            {
                if (Console.IsInputRedirected) throw new InvalidOperationException("Run interactively as administrator.");
                using var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
                    { UseShellExecute = true, Verb = "runas" })!;
                pause = false;
                await process.WaitForExitAsync();
                return process.ExitCode;
            }

            Console.WriteLine("ReverseGeocodeAPI Local  |  IIS setup");
            using var stream = Package.Open();
            var package = Package.Verify(stream);
            Console.WriteLine($"Release {package.Release}   {package.Edition}   {package.Records:N0} parishes");
            Console.WriteLine($"Release ZIP SHA-256: {package.Hash}");
            if (args is ["--verify-package"])
            {
                CheckExtraction(package, stream);
                return 0;
            }

            if (!interactive) Console.WriteLine("Preview only. No installation changes will be made.");
            Console.WriteLine($"Site and pool: {package.Name}\nFolder: {package.Folder}");
            Console.WriteLine("Network Service: Read and Execute on the application, Modify on Logs.");
            var setup = new IisSetup(package);
            var endpoints = SelectBindings(setup.CheckAndGetUsedPorts(), args);
            bool needsCertificate = endpoints.Any(uri => uri.Scheme == "https");
            if (endpoints.Any(uri => uri.Scheme == "http"))
                Console.WriteLine("HTTP sends Basic credentials unencrypted. Use only on this PC with a test identity.");
            foreach (var endpoint in endpoints)
                Console.WriteLine($"Health: {endpoint}health (IPv4 and IPv6 loopback only)");
            using var existing = needsCertificate ? LocalCertificate.Find() : null;
            if (needsCertificate)
                Console.WriteLine(existing == null
                    ? $"Create a temporary {LocalCertificate.LifetimeDays}-day localhost certificate and trust it for the current Windows user."
                    : $"Certificate: {existing.FriendlyName} ({existing.Thumbprint}), expires {existing.NotAfter:d}");
            if (!interactive) return 0;

            Console.Write("Technical email [api@localhost.local]: ");
            var email = Console.ReadLine()?.Trim();
            if (string.IsNullOrEmpty(email)) email = "api@localhost.local";
            if (email.Contains(':') || !MailAddress.TryCreate(email, out var address) || address.Address != email)
                throw new ArgumentException("Enter a valid email address without a display name.");
            Console.WriteLine("Setup will generate a random API token and store it in the restricted appsettings.json.");
            Console.Write("Install with these settings? [y/N] ");
            if (!string.Equals(Console.ReadLine()?.Trim(), "y", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("Cancelled. No changes made.");
                return 0;
            }

            var rollback = new Stack<Action>();
            try
            {
                using var created = needsCertificate && existing == null ? LocalCertificate.Create(package.Name, rollback) : null;
                var cert = existing ?? created;
                string token = GenerateToken();
                setup.Install(stream, endpoints, email, token, cert?.GetCertHash(), rollback);
                foreach (var endpoint in endpoints)
                {
                    await SmokeTest.Run(package, endpoint, email, token);
                    Console.WriteLine($"Ready: {endpoint}health");
                }
                Console.WriteLine($"Email: {email}\nToken: see Authentication.Token in {package.Settings}");
                if (cert != null) Console.WriteLine($"Certificate: {cert.Thumbprint} (expires {cert.NotAfter:d})");
            }
            catch
            {
                Console.Error.WriteLine("Setup failed. Rolling back newly created resources...");
                while (rollback.TryPop(out var undo))
                {
                    try { undo(); }
                    catch (Exception ex) { Console.Error.WriteLine($"Cleanup needs attention: {ex.Message}"); }
                }
                throw;
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Setup stopped: {ex.GetBaseException().Message}");
            return 1;
        }
        finally
        {
            if (pause) { Console.Write("Press Enter to close."); Console.ReadLine(); }
        }
    }

    private static List<Uri> SelectBindings(HashSet<int> used, string[] args)
    {
        bool interactive = args.Length == 0;
        if (interactive) Console.Write("IIS bindings [HTTPS], HTTP or BOTH: ");
        string? mode = interactive ? Console.ReadLine()?.Trim().ToUpperInvariant()
            : args.Length == 2 ? args[1][2..].ToUpperInvariant() : "HTTPS";
        string[] protocols = mode switch
        {
            "" or "HTTPS" => ["https"],
            "HTTP" => ["http"],
            "BOTH" => ["https", "http"],
            _ => throw new ArgumentException("Enter HTTPS, HTTP or BOTH.")
        };
        var endpoints = new List<Uri>();
        foreach (var protocol in protocols)
        {
            int port = protocol == "https" ? 8443 : 8080;
            while (used.Contains(port)) port++;
            if (port > 65535) throw new InvalidOperationException("No available port.");
            if (interactive)
            {
                Console.Write($"{protocol.ToUpperInvariant()} port [{port}]: ");
                if (Console.ReadLine()?.Trim() is { Length: > 0 } value &&
                    (!int.TryParse(value, out port) || port is < 1 or > 65535))
                    throw new ArgumentException("Enter a port between 1 and 65535.");
            }
            if (!used.Add(port)) throw new InvalidOperationException($"Port {port} is already in use.");
            endpoints.Add(new Uri($"{protocol}://localhost:{port}/"));
        }
        return endpoints;
    }

    private static string GenerateToken() =>
        RandomNumberGenerator.GetString(ApiTokenFormat.Alphabet, ApiTokenFormat.GeneratedLength);

    private static void CheckExtraction(Package package, Stream stream)
    {
        var temp = Directory.CreateTempSubdirectory("ReverseGeocodeAPI-check-");
        try
        {
            string token = ApiTokenFormat.Symbols + GenerateToken()[ApiTokenFormat.Symbols.Length..];
            package.Extract(stream, temp.FullName, "check@example.invalid", token);
            string json = File.ReadAllText(Path.Combine(temp.FullName, "appsettings.json"));
            if (!json.Contains(token, StringComparison.Ordinal) || ApiTokenFormat.Normalize(token) != token)
                throw new InvalidDataException("The generated API token must be directly usable from appsettings.json.");
            var settings = JsonNode.Parse(json)!;
            var auth = settings["Authentication"];
            var variables = XDocument.Load(Path.Combine(temp.FullName, "web.config")).Descendants("environmentVariable");
            if ((string?)auth?["Token"] != token || (string?)auth?["Email"] != "check@example.invalid"
                || variables.Count(v => (string?)v.Attribute("value") == "Production") != 2
                || !Directory.Exists(Path.Combine(temp.FullName, "Logs")))
                throw new InvalidDataException("Staged configuration check failed.");
            Console.WriteLine("Verified extraction and Production configuration.");
        }
        finally { temp.Delete(true); }
    }
}
