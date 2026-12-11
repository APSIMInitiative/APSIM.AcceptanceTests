using System.Threading.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;
using AcceptanceTestsWebAPI.Data;
using AcceptanceTestsWebAPI.Services;

namespace AcceptanceTestsWebAPI.Configuration;

/// <summary>Registers API services, persistence, background workers and rate-limiting policies.</summary>
public class Builder
{
    public static WebApplicationBuilder CreateBuilder(string[] args)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

        // Configure logging with UTC timestamps.
        builder.Logging.ClearProviders();
        builder.Logging.AddSimpleConsole(options =>
        {
            options.TimestampFormat = "yyyy-MM-dd HH:mm:ss UTC ";
            options.UseUtcTimestamp = true;
            options.SingleLine = true;
        });

        // Add environment variables to configuration (mapped from Env__Var__Name to Section:Key).
        builder.Configuration
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["BearerJwt:Issuer"] = Environment.GetEnvironmentVariable("Ava_Jwt__Issuer"),
                ["BearerJwt:Audience"] = Environment.GetEnvironmentVariable("Ava_Jwt__Audience"),
                ["BearerJwt:SigningKey"] = Environment.GetEnvironmentVariable("Ava_Jwt__SigningKey"),
                ["BearerJwt:TokenExpiryMinutes"] = Environment.GetEnvironmentVariable("Ava_Jwt__TokenExpiryMinutes"),
                ["AzureBatch:PrimaryAccessKey"] = Environment.GetEnvironmentVariable("AZURE_BATCH_KEY"),
                ["DatabaseFetch:StorageAccountKey"] = Environment.GetEnvironmentVariable("AZURE_STORAGE_KEY1"),
                ["ValidationPasswords:Soybean"] = Environment.GetEnvironmentVariable("SOYBEAN_PASSWORD"),
                ["ValidationPasswords:Cornsoy"] = Environment.GetEnvironmentVariable("CORNSOY_PASSWORD"),
                ["ValidationPasswords:Swim"] = Environment.GetEnvironmentVariable("SWIM_PASSWORD"),
                ["ValidationPasswords:Maize"] = Environment.GetEnvironmentVariable("MAIZE_PASSWORD"),
                ["ValidationPasswords:Rice"] = Environment.GetEnvironmentVariable("RICE_PASSWORD"),
                ["ValidationPasswords:ThinzarRyegrass"] = Environment.GetEnvironmentVariable("THINZAR_RYEGRASS_PASSWORD"),
                ["ValidationPasswords:UomWinterSpring"] = Environment.GetEnvironmentVariable("UOM_WINTER_SPRING_PASSWORD")
            });

        builder.Services.AddProblemDetails();
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddHostedService<DatabaseManager>();
        builder.Services.Configure<DatabaseFetchOptions>(builder.Configuration.GetSection("DatabaseFetch"));
        builder.Services.AddSingleton<IDatabaseBlobFetcher, DatabaseBlobFetcher>();

        builder.Services.AddSwaggerGen(options =>
        {
            options.SwaggerDoc("v1", new OpenApiInfo
            {
                Version = "v1",
                Title = "APSIM AcceptanceTests API",
                Description = "API for tracking acceptance-test job attempts, task completion and database downloads."
            });
        });

        builder.Services.AddDbContext<AcceptanceTestsDbContext>(options =>
            options.UseSqlite(builder.Configuration.GetConnectionString("AcceptanceTestsDb")));

        builder.Services.AddDataProtection();

        builder.Services.Configure<BearerTokenOptions>(builder.Configuration.GetSection("BearerJwt"));
        builder.Services.AddScoped<BearerTokenService, BearerTokenService>();
        builder.Services.AddSingleton(TimeProvider.System);

        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = static (context, cancellationToken) =>
            {
                context.HttpContext.Response.Headers.RetryAfter = "60";
                return ValueTask.CompletedTask;
            };

            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
                RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: GetClientIpPartitionKey(httpContext),
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 300,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        AutoReplenishment = true
                    }));

            options.AddPolicy("auth-token", httpContext =>
                RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: GetClientIpPartitionKey(httpContext),
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 8,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        AutoReplenishment = true
                    }));

            options.AddPolicy("public-downloads", httpContext =>
                RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: GetClientIpPartitionKey(httpContext),
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 60,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        AutoReplenishment = true
                    }));

            options.AddPolicy("authenticated-api", httpContext =>
                RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: GetClientIpPartitionKey(httpContext),
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 180,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        AutoReplenishment = true
                    }));
        });

        return builder;
    }

    private static string GetClientIpPartitionKey(HttpContext httpContext)
    {
        var clientIp = httpContext.Connection.RemoteIpAddress?.ToString();
        return string.IsNullOrWhiteSpace(clientIp) ? "unknown" : clientIp;
    }
}
