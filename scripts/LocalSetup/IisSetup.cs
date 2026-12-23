using Microsoft.Web.Administration;
using System.Net.NetworkInformation;
using System.Security.AccessControl;
using System.Security.Principal;

internal sealed class IisSetup(Package package)
{
    private readonly string name = package.Name;
    private const string Authentication = "system.webServer/security/authentication/";
    internal const ProcessModelIdentityType PoolIdentity = ProcessModelIdentityType.NetworkService;

    public HashSet<int> CheckAndGetUsedPorts()
    {
        if (Path.Exists(package.Folder))
            throw new IOException($"Folder already exists: {package.Folder}. Setup only supports new installations.");
        if (!File.Exists(Path.Combine(Environment.SystemDirectory, @"inetsrv\config\applicationHost.config")))
            throw new InvalidOperationException("Enable IIS, then install or repair the .NET 10 Hosting Bundle.");
        using var manager = new ServerManager();
        if (manager.Sites[name] != null || manager.ApplicationPools[name] != null)
            throw new InvalidOperationException($"{name} already exists in IIS. Setup will not replace any site or pool.");
        var modules = manager.GetApplicationHostConfiguration().GetSection("system.webServer/globalModules").GetCollection();
        string runtime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            @"dotnet\shared\Microsoft.AspNetCore.App");
        if (!modules.Any(m => (string)m["name"] == "AspNetCoreModuleV2")
            || !Directory.Exists(runtime) || !Directory.EnumerateDirectories(runtime, "10.0.*").Any())
            throw new InvalidOperationException("Install or repair the .NET 10 Hosting Bundle after enabling IIS.");
        var used = manager.Sites.SelectMany(s => s.Bindings)
            .Where(b => b.Protocol is "http" or "https")
            .Select(b => b.EndPoint.Port).ToHashSet();
        used.UnionWith(IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(ep => ep.Port));
        return used;
    }

    public void Install(Stream payload, IReadOnlyList<Uri> endpoints, string email, string token, byte[]? certHash, Stack<Action> rollback)
    {
        var used = CheckAndGetUsedPorts();
        foreach (var endpoint in endpoints)
        {
            if (!used.Add(endpoint.Port)) throw new InvalidOperationException($"Port {endpoint.Port} is in use.");
            if (endpoint.Scheme == "https") ArgumentNullException.ThrowIfNull(certHash);
        }
        Console.WriteLine($"Preparing {package.Folder} and granting Network Service access...");
        // Stage under a unique name. A same-volume rename refuses to merge into any existing folder.
        string staging = $"{package.Folder}.{Guid.NewGuid():N}.tmp";
        var folder = new DirectoryInfo(staging);
        folder.Create(Permissions(FileSystemRights.ReadAndExecute));
        rollback.Push(() =>
        {
            folder.Refresh();
            if (folder.Exists && folder.LinkTarget == null && (folder.FullName == staging || folder.FullName == package.Folder))
                folder.Delete(recursive: true);
        });
        package.Extract(payload, folder.FullName, email, token);
        new DirectoryInfo(Path.Combine(folder.FullName, "Logs")).SetAccessControl(
            Permissions(FileSystemRights.Modify));
        folder.MoveTo(package.Folder);

        Console.WriteLine($"Creating pool and site {name} on 127.0.0.1 and [::1]...");
        using var server = new ServerManager();
        var pool = server.ApplicationPools.Add(name);
        pool.ManagedRuntimeVersion = "";
        pool.ManagedPipelineMode = ManagedPipelineMode.Integrated;
        pool.Enable32BitAppOnWin64 = false;
        pool.ProcessModel.IdentityType = PoolIdentity;
        pool.AutoStart = true;
        var site = AddSite(server, endpoints, certHash);
        site.Applications["/"].ApplicationPoolName = name;
        site.ServerAutoStart = true;
        var config = server.GetApplicationHostConfiguration();
        var anonymous = config.GetSection(Authentication + "anonymousAuthentication", name);
        anonymous["enabled"] = true;
        anonymous["userName"] = "";
        foreach (var method in new[] { "basicAuthentication", "windowsAuthentication" })
            config.GetSection(Authentication + method, name)["enabled"] = false;
        server.CommitChanges();
        long siteId = site.Id;
        rollback.Push(() =>
        {
            using var manager = new ServerManager();
            var installed = manager.Sites[name];
            if (installed?.Id == siteId && installed.Applications["/"].VirtualDirectories["/"].PhysicalPath == package.Folder)
            {
                manager.Sites.Remove(installed);
                var installedPool = manager.ApplicationPools[name];
                if (installedPool != null && !manager.Sites.Any(s => s.Applications.Any(a => a.ApplicationPoolName == name)))
                    manager.ApplicationPools.Remove(installedPool);
                manager.CommitChanges();
            }
        });
    }

    private Site AddSite(ServerManager server, IReadOnlyList<Uri> endpoints, byte[]? certHash)
    {
        Site? site = null;
        foreach (var endpoint in endpoints)
        foreach (string ip in new[] { "127.0.0.1", "[::1]" })
        {
            string binding = $"{ip}:{endpoint.Port}:";
            if (site == null)
                site = endpoint.Scheme == "http"
                    ? server.Sites.Add(name, "http", binding, package.Folder)
                    : server.Sites.Add(name, binding, package.Folder, certHash, "My");
            else if (endpoint.Scheme == "http")
                site.Bindings.Add(binding, "http");
            else
                site.Bindings.Add(binding, certHash, "My");
        }
        return site ?? throw new InvalidOperationException("Select at least one binding.");
    }

    internal static DirectorySecurity Permissions(FileSystemRights access)
    {
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(true, false);
        void Grant(SecurityIdentifier sid, FileSystemRights rights) =>
            acl.AddAccessRule(new FileSystemAccessRule(sid, rights,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
        Grant(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl);
        Grant(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl);
        Grant(new SecurityIdentifier(WellKnownSidType.NetworkServiceSid, null), access);
        return acl;
    }
}
