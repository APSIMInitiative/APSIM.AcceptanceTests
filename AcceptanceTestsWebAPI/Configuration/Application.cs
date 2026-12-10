using System.ComponentModel;
using System.Net.Mail;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using AcceptanceTestsWebAPI.Data;
using AcceptanceTestsWebAPI.Requests;
using Microsoft.EntityFrameworkCore;

namespace AcceptanceTestsWebAPI.Configuration;

/// <summary>Builds the API application, applies migrations and configures its HTTP pipeline.</summary>
public class Application
{
    public static WebApplication CreateApplication(WebApplicationBuilder builder)
    {
        WebApplication app = builder.Build();

        if (!app.Environment.IsEnvironment("Testing"))
        {
            using var scope = app.Services.CreateScope();
            AcceptanceTestsDbContext db = scope.ServiceProvider.GetRequiredService<AcceptanceTestsDbContext>();
            db.Database.Migrate();
        }

        if (app.Environment.IsDevelopment())
        {
            app.UseSwagger();
            app.UseSwaggerUI(options =>
            {
                options.SwaggerEndpoint("/swagger/v1/swagger.json", "APSIM AcceptanceTests API v1");
                options.DocumentTitle = "APSIM AcceptanceTests API Documentation";
            });
        }

        app.UseHttpsRedirection();
        app.UseRateLimiter();
        
        /*
        app.UseAuthentication();
        app.UseAuthorization();

        // Replace existing pull-request endpoint mappings with this grouped version.
        RouteGroupBuilder pullRequestGroup = app.MapGroup("/pullrequest");
        pullRequestGroup.RequireAuthorization();

        pullRequestGroup.MapPost("/verify", PullRequestEndpoints.Verify);
        pullRequestGroup.MapPost("/open", PullRequestEndpoints.Open);
        pullRequestGroup.MapPost("/start", PullRequestEndpoints.Start);
        pullRequestGroup.MapPost("/complete", PullRequestEndpoints.JobComplete);
        pullRequestGroup.MapPost("/upload-sas", PullRequestEndpoints.GetUploadSas);
        pullRequestGroup.MapGet("/{pullRequest}/{commit}", PullRequestEndpoints.Get);
        pullRequestGroup.MapGet("/database-fetch/{pullRequest}/{commit}/{containerName}",PullRequestEndpoints.GetDatabaseFetch);
        pullRequestGroup.MapGet("/", PullRequestEndpoints.List);

        RouteGroupBuilder adminGroup = pullRequestGroup.MapGroup(string.Empty);
        adminGroup.RequireAuthorization("AdminOnly");
        adminGroup.MapDelete("/{pullRequest}/{commit}", PullRequestEndpoints.Delete);
        adminGroup.MapDelete("/", PullRequestEndpoints.DeleteAll);
        */

        return app;
    }

    private static string ResolveTemplateLogoUrl(string? configuredLogoUrl, string? baseUrl)
    {
        if (!string.IsNullOrWhiteSpace(configuredLogoUrl))
        {
            return configuredLogoUrl;
        }

        return "https://www.apsim.info/wp-content/uploads/2026/05/APSIM_transparent-154x100-1.png";
    }
}