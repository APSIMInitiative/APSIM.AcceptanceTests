using AcceptanceTestsWebAPI.Configuration;
using AcceptanceTestsWebAPI.Requests;
using AcceptanceTestsWebAPI.Services;

static async ValueTask<object?> RequireEndpointOrAdminTokenAsync(
    EndpointFilterInvocationContext context,
    EndpointFilterDelegate next)
{
    var bearerTokenService = context.HttpContext.RequestServices.GetRequiredService<BearerTokenService>();
    string? authorizationHeader = context.HttpContext.Request.Headers.Authorization;
    BearerTokenService.ReusableTokenValidationResult endpointResult = bearerTokenService.ValidateReusableToken(
        authorizationHeader,
        BearerTokenService.Purposes.EndpointAccess);

    BearerTokenService.ReusableTokenValidationResult adminResult = bearerTokenService.ValidateReusableToken(
        authorizationHeader,
        BearerTokenService.Purposes.AdminAccess);

    if (endpointResult != BearerTokenService.ReusableTokenValidationResult.Valid &&
        adminResult != BearerTokenService.ReusableTokenValidationResult.Valid)
    {
        return Results.Unauthorized();
    }

    return await next(context);
}

static async ValueTask<object?> RequireAdminTokenAsync(
    EndpointFilterInvocationContext context,
    EndpointFilterDelegate next)
{
    var bearerTokenService = context.HttpContext.RequestServices.GetRequiredService<BearerTokenService>();
    string? authorizationHeader = context.HttpContext.Request.Headers.Authorization;
    BearerTokenService.ReusableTokenValidationResult adminResult = bearerTokenService.ValidateReusableToken(
        authorizationHeader,
        BearerTokenService.Purposes.AdminAccess);

    if (adminResult != BearerTokenService.ReusableTokenValidationResult.Valid)
        return Results.Unauthorized();

    return await next(context);
}

// Load environment variables from .env file.
dotenv.net.DotEnv.Load();
WebApplicationBuilder builder = Builder.CreateBuilder(args);
WebApplication app = Application.CreateApplication(builder);

app.MapGet("/api", Generic.Default)
    .AllowAnonymous()
    .Produces(StatusCodes.Status200OK);

app.MapGet("/api/health", Generic.Health)
    .AllowAnonymous()
    .Produces(StatusCodes.Status200OK);

app.MapPost("/api/auth", PullRequestEndpoints.Auth)
    .AllowAnonymous()
    .Produces(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status401Unauthorized)
    .ProducesProblem(StatusCodes.Status500InternalServerError);

app.MapPost("/api/pr/verify", PullRequestEndpoints.Verify)
    .AllowAnonymous()
    .Produces(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status400BadRequest)
    .Produces(StatusCodes.Status403Forbidden)
    .ProducesProblem(StatusCodes.Status500InternalServerError);

app.MapPost("/api/pr/open", PullRequestEndpoints.Open)
    .AllowAnonymous()
    .WithSummary("Open a pull request and return its run ID and initial upload SAS.")
    .Produces(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status400BadRequest)
    .Produces(StatusCodes.Status401Unauthorized)
    .Produces(StatusCodes.Status404NotFound)
    .ProducesProblem(StatusCodes.Status500InternalServerError);

app.MapPost("/api/pr/start", PullRequestEndpoints.Start)
    .AllowAnonymous()
    .Produces(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status400BadRequest)
    .Produces(StatusCodes.Status409Conflict)
    .Produces(StatusCodes.Status404NotFound)
    .ProducesProblem(StatusCodes.Status500InternalServerError);

app.MapPost("/api/pr/jobcomplete", PullRequestEndpoints.JobComplete)
    .AllowAnonymous()
    .AddEndpointFilter(RequireEndpointOrAdminTokenAsync)
    .Produces(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status400BadRequest)
    .Produces(StatusCodes.Status401Unauthorized)
    .Produces(StatusCodes.Status409Conflict)
    .Produces(StatusCodes.Status404NotFound)
    .ProducesProblem(StatusCodes.Status500InternalServerError);

app.MapGet("/api/pr/fetch", PullRequestEndpoints.GetDatabaseFetch)
    .AllowAnonymous()
    .AddEndpointFilter(RequireEndpointOrAdminTokenAsync)
    .WithSummary("Get database fetch status for a pull request run")
    .Produces<PullRequestEndpoints.DatabaseFetchResponse>(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status401Unauthorized)
    .Produces(StatusCodes.Status404NotFound)
    .ProducesProblem(StatusCodes.Status500InternalServerError);

app.MapGet("/api/pr/get", PullRequestEndpoints.Get)
    .AllowAnonymous()
    .AddEndpointFilter(RequireEndpointOrAdminTokenAsync)
    .Produces(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status400BadRequest)
    .Produces(StatusCodes.Status401Unauthorized)
    .Produces(StatusCodes.Status404NotFound)
    .ProducesProblem(StatusCodes.Status500InternalServerError);

app.MapGet("/api/pr/list", PullRequestEndpoints.List)
    .AllowAnonymous()
    .AddEndpointFilter(RequireEndpointOrAdminTokenAsync)
    .Produces(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status400BadRequest)
    .Produces(StatusCodes.Status401Unauthorized)
    .Produces(StatusCodes.Status404NotFound)
    .ProducesProblem(StatusCodes.Status500InternalServerError);

app.MapGet("/api/test/delete", PullRequestEndpoints.Delete)
    .AllowAnonymous()
    .AddEndpointFilter(RequireAdminTokenAsync)
    .Produces(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status400BadRequest)
    .Produces(StatusCodes.Status401Unauthorized)
    .Produces(StatusCodes.Status404NotFound)
    .ProducesProblem(StatusCodes.Status500InternalServerError);

app.MapGet("/api/test/deleteall", PullRequestEndpoints.DeleteAll)
    .AllowAnonymous()
    .AddEndpointFilter(RequireAdminTokenAsync)
    .Produces(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status400BadRequest)
    .Produces(StatusCodes.Status401Unauthorized)
    .Produces(StatusCodes.Status404NotFound)
    .ProducesProblem(StatusCodes.Status500InternalServerError);

app.Run();
