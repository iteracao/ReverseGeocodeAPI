#:project ../ReverseGeocodeApi.csproj
#:property PublishAot=false

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ReverseGeocodeApi.Extensions;
using ReverseGeocodeApi.Models;
using ReverseGeocodeApi.Services;

// Use the extracted settings and the application's validators without starting a web server.
var folder = args.Single();
using var settings = new ConfigurationManager();
settings.SetBasePath(folder).AddJsonFile("appsettings.json");
using var services = new ServiceCollection()
    .AddSingleton<IConfiguration>(settings)
    .AddLogging(logging => logging.AddConsole())
    .AddReverseGeocodeServices()
    .PostConfigure<CaopOptions>(options => options.DataRoot = Path.Combine(folder, options.DataRoot))
    .BuildServiceProvider();
try
{
    services.GetRequiredService<ICaopDatasetService>().GetActiveDatasetInfo();
    return 0;
}
catch (InvalidDataException)
{
    // The loader already logged the validation failure.
    return 1;
}
