using System.Reflection;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using ReverseGeocodeApi.Models;
using ReverseGeocodeApi.Security;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace ReverseGeocodeApi.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddReverseGeocodeServices(this IServiceCollection services)
    {
        services.AddControllers();
        services.AddSingleton<ProblemFactory>();
        services.AddOptions<CaopOptions>()
        .BindConfiguration("Caop")
        .Validate(o => !string.IsNullOrWhiteSpace(o.ActiveDataset), "Caop:ActiveDataset is required.")
        .Validate(o => !string.IsNullOrWhiteSpace(o.DataRoot), "Caop:DataRoot is required.")
        .Validate(
            o => string.Equals(o.CoordinateOrder, "LatLon", StringComparison.OrdinalIgnoreCase)
              || string.Equals(o.CoordinateOrder, "LonLat", StringComparison.OrdinalIgnoreCase),
            "Caop:CoordinateOrder must be 'LatLon' or 'LonLat'.")
        .ValidateOnStart();
        services.AddSingleton<Services.CaopDatasetService>();
        services.AddSingleton<Services.ICaopDatasetService>(sp => sp.GetRequiredService<Services.CaopDatasetService>());

        services.AddMemoryCache();

        services.AddOptions<RateLimitingOptions>()
            .BindConfiguration("RateLimiting")
            .Validate(o => o.RequestsPerIpPerMinute > 0, "RateLimiting:RequestsPerIpPerMinute must be positive.")
            .Validate(o => o.RequestsPerClientPerMinute > 0, "RateLimiting:RequestsPerClientPerMinute must be positive.")
            .ValidateOnStart();

        services.AddRateLimiter();
        services.AddOptions<RateLimiterOptions>().Configure<IOptions<RateLimitingOptions>>((options, limits) =>
        {
            var ipLimit = limits.Value.RequestsPerIpPerMinute;
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
            {
                var ipKey = $"ip:{httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";

                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: ipKey,
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = ipLimit,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });

            options.OnRejected = async (context, cancellationToken) =>
            {
                var logger = context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                    .CreateLogger("RateLimiting");
                var problemFactory = context.HttpContext.RequestServices.GetRequiredService<ProblemFactory>();

                logger.LogWarning(
                    "Rate limit exceeded for {Method} {Path} from {RemoteIp}",
                    context.HttpContext.Request.Method,
                    context.HttpContext.Request.Path,
                    context.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown");

                if (!context.HttpContext.Response.HasStarted)
                {
                    context.HttpContext.Response.Headers["Retry-After"] = "60";
                    await problemFactory.WriteAsync(
                        context.HttpContext,
                        StatusCodes.Status429TooManyRequests,
                        "Too many requests",
                        "Rate limit exceeded. Please retry later.",
                        "platform",
                        "rate_limit_ip_exceeded",
                        cancellationToken);
                }
            };
        });

        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen();
        services.AddOptions<SwaggerGenOptions>().Configure<IOptions<RateLimitingOptions>>((options, limits) =>
        {
            options.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "Reverse Geocode API",
                Version = "v1",
                Description = "Resolve mainland Portugal coordinates using CAOP boundaries. Use HTTP Basic over HTTPS with your email and API token. " +
                    $"Each instance allows {limits.Value.RequestsPerClientPerMinute} requests per client and {limits.Value.RequestsPerIpPerMinute} per IP per minute."
            });

            options.DocInclusionPredicate((_, apiDesc) =>
            {
                var path = apiDesc.RelativePath ?? "";
                return path.StartsWith("api/", StringComparison.OrdinalIgnoreCase);
            });

            var xmlFile = $"{Assembly.GetExecutingAssembly().GetName().Name}.xml";
            var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
            if (File.Exists(xmlPath))
            {
                options.IncludeXmlComments(xmlPath);
            }

            options.UseAllOfToExtendReferenceSchemas();
            options.SchemaFilter<ParishSchemaFilter>();
            options.OperationFilter<ResponseContentTypeFilter>();

            options.AddSecurityDefinition("Basic", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "basic",
                Description = "Username = configured technical e-mail. Password = non-empty GUID or case-sensitive API key. " +
                    $"Use at least {ApiTokenFormat.MinimumLength} characters from A-Z, a-z, 0-9 and `{ApiTokenFormat.Symbols}`."
            });

            options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("Basic", document)] = []
            });
        });

        return services;
    }
}
