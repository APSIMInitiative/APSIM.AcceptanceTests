using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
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
                ["Auth:Password"] = Environment.GetEnvironmentVariable("Ava_Auth__Password"),
                ["Auth:Username"] = Environment.GetEnvironmentVariable("Ava_Auth__Username"),
                ["Jwt:Issuer"] = Environment.GetEnvironmentVariable("Ava_Jwt__Issuer"),
                ["Jwt:Audience"] = Environment.GetEnvironmentVariable("Ava_Jwt__Audience"),
                ["Jwt:SigningKey"] = Environment.GetEnvironmentVariable("Ava_Jwt__SigningKey"),
                ["Jwt:TokenExpiryMinutes"] = Environment.GetEnvironmentVariable("Ava_Jwt__TokenExpiryMinutes")
            });

        builder.Services.AddProblemDetails();
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddHostedService<DatabaseManager>();
        builder.Services.AddSingleton<IAzurePoolCreator, AzurePoolCreator>();
        builder.Services.Configure<DatabaseFetchOptions>(builder.Configuration.GetSection("DatabaseFetch"));
        builder.Services.AddSingleton<IBlobContainerProvider, AzureBlobContainerProvider>();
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

        builder.Services.AddAuthorization();
        builder.Services.AddDataProtection();

        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
        {
            string issuer = builder.Configuration["Jwt:Issuer"] ??
                throw new InvalidOperationException("Jwt:Issuer is not configured.");
            string audience = builder.Configuration["Jwt:Audience"] ??
                throw new InvalidOperationException("Jwt:Audience is not configured.");
            string signingKey = builder.Configuration["Jwt:SigningKey"] ??
                throw new InvalidOperationException("Jwt:SigningKey is not configured.");

            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = issuer,
                ValidateAudience = true,
                ValidAudience = audience,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
                ValidateLifetime = true,
                ClockSkew = TimeSpan.FromMinutes(1),
                RoleClaimType = "role"
            };
        });

        builder.Services.AddAuthorization(options =>
        {
            options.AddPolicy("AdminOnly", policy =>
                policy.RequireRole("admin", "developer"));
        });

        builder.Services.Configure<SingleUseTokenOptions>(builder.Configuration.GetSection("SingleUseJwt"));
        builder.Services.AddScoped<SingleUseTokenService, SingleUseTokenService>();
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
