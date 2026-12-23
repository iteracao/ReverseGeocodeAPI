using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

internal static class SmokeTest
{
    public static async Task Run(Package package, Uri endpoint, string email, string token)
    {
        foreach (var address in new[] { IPAddress.Loopback, IPAddress.IPv6Loopback })
        {
            // Pin the transport to loopback and retain the localhost host name for TLS.
            using var client = new HttpClient(new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                ConnectCallback = async (_, ct) =>
                {
                    var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                    try
                    {
                        await socket.ConnectAsync(address, endpoint.Port, ct);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch { socket.Dispose(); throw; }
                }
            }) { BaseAddress = endpoint, Timeout = TimeSpan.FromSeconds(60) };
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    using var response = await client.GetAsync("health");
                    response.EnsureSuccessStatusCode();
                    break;
                }
                catch (HttpRequestException) when (attempt < 9) { await Task.Delay(1000); }
            }
            Console.WriteLine($"{endpoint.Scheme.ToUpperInvariant()} health check passed on {address}.");
            if (address.Equals(IPAddress.Loopback)) continue;
            using var denied = await client.GetAsync("api/v1/datasets");
            if (denied.StatusCode != HttpStatusCode.Unauthorized ||
                !denied.Headers.WwwAuthenticate.Any(h => h.Scheme == "Basic"))
                throw new InvalidOperationException("Expected a Basic authentication challenge.");
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes($"{email}:{token}")));
            var datasets = await client.GetFromJsonAsync<JsonNode>("api/v1/datasets");
            var health = await client.GetFromJsonAsync<JsonNode>("health");
            if ((string?)datasets?["active"] != package.Edition || (string?)health?["status"] != "ok"
                || (int?)health?["records"] != package.Records || (bool?)health?["loaded"] != true)
                throw new InvalidOperationException("Unexpected dataset or record count.");
            if (package.Edition == "CAOP2025")
            {
                var location = await client.GetFromJsonAsync<JsonNode>("api/v1/reverse-geocode?lat=40.3479&lon=-8.5941");
                if ((string?)location?["dicofre"] != "060225")
                    throw new InvalidOperationException("The Cantanhede lookup failed.");
            }
            Console.WriteLine($"Authentication and {package.Edition} verified ({package.Records:N0} parishes).");
        }
    }
}
