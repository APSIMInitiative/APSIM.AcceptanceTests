using AcceptanceTestsWebAPI.Services;

namespace AcceptanceTestsWebAPI.Utilities;

/// <summary>
/// Handles sending jobs to Azure Cloud Service during APSIM Validation runs.
/// </summary>
public class BearerToken
{
    public static bool IsReusableTokenValidForAnyPurpose(BearerTokenService service, string? authorizationHeader, params string[] purposes)
    {
        return purposes.Any(purpose => service.ValidateReusableToken(authorizationHeader, purpose) == BearerTokenService.ReusableTokenValidationResult.Valid);
    }

    public static async Task<IResult?> ValidateBearerOrOneTimeTokenAsync(BearerTokenService service, string? authorizationHeader, string expectedPurpose, CancellationToken cancellationToken)
    {
        BearerTokenService.ReusableTokenValidationResult reusableResult = service.ValidateReusableToken(authorizationHeader, BearerTokenService.Purposes.EndpointAccess);
        if (reusableResult == BearerTokenService.ReusableTokenValidationResult.Valid)
            return null;

        bool isAdminToken = IsReusableTokenValidForAnyPurpose(service, authorizationHeader, BearerTokenService.Purposes.AdminAccess);
        if (isAdminToken)
            return null;

        BearerTokenService.ValidationResult result = await service.ConsumeIfOneTimeTokenAsync(authorizationHeader, expectedPurpose, cancellationToken);
        if (result == BearerTokenService.ValidationResult.Consumed)
            return null;

        return Results.Unauthorized();
    }

}
