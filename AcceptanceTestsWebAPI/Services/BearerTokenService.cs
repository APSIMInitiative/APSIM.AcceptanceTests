using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using AcceptanceTestsWebAPI.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace AcceptanceTestsWebAPI.Services;

public class BearerTokenOptions
{
    public string Issuer { get; set; } = string.Empty;
    public string Audience { get; set; } = string.Empty;
    public string SigningKey { get; set; } = string.Empty;
    public int LifetimeMinutes { get; set; } = 10;
}

public class BearerTokenService(AcceptanceTestsDbContext db, IOptions<BearerTokenOptions> optionsAccessor, TimeProvider timeProvider)
{
    public static class Purposes
    {
        public const string EndpointAccess = "endpoint-access";
        public const string AdminAccess = "admin-access";
        public const string Open = "open";
        public const string Start = "start";
    }

    public sealed record IssueResult(string Token, DateTimeOffset ExpiresOn);

    public enum ValidationResult
    {
        NotOneTimeToken = 0,
        Consumed = 1,
        Invalid = 2,
        WrongPurpose = 3,
        AlreadyUsedOrExpired = 4
    }

    public enum ReusableTokenValidationResult
    {
        Valid = 0,
        MissingOrInvalid = 1,
        WrongPurpose = 2,
        OneTimeTokenNotAllowed = 3
    }

    private const string PurposeClaim = "otp_purpose";
    private const string AccessPurposeClaim = "access_purpose";
    private const string TokenTypeClaim = "token_type";
    private const string OneTimeTokenType = "single_use";
    private const string EndpointAccessTokenType = "endpoint_access";
    private readonly JwtSecurityTokenHandler tokenHandler = new();
    private readonly BearerTokenOptions options = optionsAccessor.Value;

    public IssueResult IssueReusableToken(string purpose)
    {
        ValidateOptions();

        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTimeOffset expiresOn = now.AddMinutes(options.LifetimeMinutes);

        List<Claim> claims =
        [
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new Claim(AccessPurposeClaim, purpose),
            new Claim(TokenTypeClaim, EndpointAccessTokenType)
        ];

        byte[] keyBytes = Encoding.UTF8.GetBytes(options.SigningKey);
        SigningCredentials credentials = new(
            new SymmetricSecurityKey(keyBytes),
            SecurityAlgorithms.HmacSha256);

        JwtSecurityToken token = new(
            issuer: options.Issuer,
            audience: options.Audience,
            claims: claims,
            notBefore: now.UtcDateTime,
            expires: expiresOn.UtcDateTime,
            signingCredentials: credentials);

        string tokenValue = tokenHandler.WriteToken(token);
        return new IssueResult(tokenValue, expiresOn);
    }

    public async Task<IssueResult> IssueAsync(string purpose, CancellationToken cancellationToken)
    {
        ValidateOptions();

        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTimeOffset expiresOn = now.AddMinutes(options.LifetimeMinutes);
        string jti = Guid.NewGuid().ToString("N");

        List<Claim> claims =
        [
            new Claim(JwtRegisteredClaimNames.Jti, jti),
            new Claim(PurposeClaim, purpose),
            new Claim(TokenTypeClaim, OneTimeTokenType)
        ];

        byte[] keyBytes = Encoding.UTF8.GetBytes(options.SigningKey);
        SigningCredentials credentials = new(
            new SymmetricSecurityKey(keyBytes),
            SecurityAlgorithms.HmacSha256);

        JwtSecurityToken token = new(
            issuer: options.Issuer,
            audience: options.Audience,
            claims: claims,
            notBefore: now.UtcDateTime,
            expires: expiresOn.UtcDateTime,
            signingCredentials: credentials);

        string tokenValue = tokenHandler.WriteToken(token);

        BearerTokenEntity row = new()
        {
            Id = Guid.NewGuid(),
            Jti = jti,
            Purpose = purpose,
            CreatedAtUtc = now.UtcDateTime,
            ExpiresAtUtc = expiresOn.UtcDateTime,
            UsedAtUtc = null
        };

        await db.BearerTokens.AddAsync(row, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);

        return new IssueResult(tokenValue, expiresOn);
    }

    public async Task<ValidationResult> ConsumeIfOneTimeTokenAsync(
        string? authorizationHeader,
        string expectedPurpose,
        CancellationToken cancellationToken)
    {
        ValidateOptions();

        if (!TryGetBearerToken(authorizationHeader, out string tokenValue))
            return ValidationResult.NotOneTimeToken;

        if (!tokenHandler.CanReadToken(tokenValue))
            return ValidationResult.NotOneTimeToken;

        JwtSecurityToken parsed = tokenHandler.ReadJwtToken(tokenValue);
        bool hasManagedIssuer = string.Equals(parsed.Issuer, options.Issuer, StringComparison.Ordinal);
        bool hasManagedAudience = parsed.Audiences.Any(a => a == options.Audience);
        bool hasPurposeClaim = parsed.Claims.Any(c => c.Type == PurposeClaim);

        if (!hasManagedIssuer || !hasManagedAudience || !hasPurposeClaim)
            return ValidationResult.NotOneTimeToken;

        ClaimsPrincipal principal;
        try
        {
            TokenValidationParameters validation = new()
            {
                ValidateIssuer = true,
                ValidIssuer = options.Issuer,
                ValidateAudience = true,
                ValidAudience = options.Audience,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.SigningKey)),
                ValidateLifetime = true,
                ClockSkew = TimeSpan.FromSeconds(30)
            };

            principal = tokenHandler.ValidateToken(tokenValue, validation, out _);
        }
        catch
        {
            return ValidationResult.Invalid;
        }

        string? jti = principal.FindFirstValue(JwtRegisteredClaimNames.Jti);
        string? purpose = principal.FindFirstValue(PurposeClaim);

        if (string.IsNullOrWhiteSpace(jti) || string.IsNullOrWhiteSpace(purpose))
            return ValidationResult.Invalid;

        if (!string.Equals(purpose, expectedPurpose, StringComparison.Ordinal))
            return ValidationResult.WrongPurpose;

        DateTime nowUtc = timeProvider.GetUtcNow().UtcDateTime;

        int updated = await db.BearerTokens
            .Where(row =>
                row.Jti == jti &&
                row.Purpose == expectedPurpose &&
                row.UsedAtUtc == null &&
                row.ExpiresAtUtc >= nowUtc)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(row => row.UsedAtUtc, nowUtc),
                cancellationToken);

        if (updated == 1)
            return ValidationResult.Consumed;

        return ValidationResult.AlreadyUsedOrExpired;
    }

    public ReusableTokenValidationResult ValidateReusableToken(
        string? authorizationHeader,
        string expectedPurpose)
    {
        ValidateOptions();

        if (!TryGetBearerToken(authorizationHeader, out string tokenValue) ||
            !tokenHandler.CanReadToken(tokenValue))
        {
            return ReusableTokenValidationResult.MissingOrInvalid;
        }

        ClaimsPrincipal principal;
        try
        {
            TokenValidationParameters validation = new()
            {
                ValidateIssuer = true,
                ValidIssuer = options.Issuer,
                ValidateAudience = true,
                ValidAudience = options.Audience,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.SigningKey)),
                ValidateLifetime = true,
                ClockSkew = TimeSpan.FromSeconds(30)
            };

            principal = tokenHandler.ValidateToken(tokenValue, validation, out _);
        }
        catch
        {
            return ReusableTokenValidationResult.MissingOrInvalid;
        }

        string? tokenType = principal.FindFirstValue(TokenTypeClaim);
        if (string.Equals(tokenType, OneTimeTokenType, StringComparison.Ordinal))
            return ReusableTokenValidationResult.OneTimeTokenNotAllowed;

        string? purpose = principal.FindFirstValue(AccessPurposeClaim);
        if (!string.Equals(purpose, expectedPurpose, StringComparison.Ordinal))
            return ReusableTokenValidationResult.WrongPurpose;

        return ReusableTokenValidationResult.Valid;
    }

    private static bool TryGetBearerToken(string? authorizationHeader, out string tokenValue)
    {
        tokenValue = string.Empty;
        if (string.IsNullOrWhiteSpace(authorizationHeader))
            return false;

        const string prefix = "Bearer ";
        if (!authorizationHeader.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;

        tokenValue = authorizationHeader[prefix.Length..].Trim();
        return !string.IsNullOrWhiteSpace(tokenValue);
    }

    private void ValidateOptions()
    {
        if (string.IsNullOrWhiteSpace(options.Issuer) ||
            string.IsNullOrWhiteSpace(options.Audience) ||
            string.IsNullOrWhiteSpace(options.SigningKey))
        {
            throw new InvalidOperationException("BearerJwt options are not configured.");
        }

        if (options.SigningKey.Length < 32)
            throw new InvalidOperationException("BearerJwt:SigningKey must be at least 32 characters long.");

        if (options.LifetimeMinutes <= 0)
            throw new InvalidOperationException("BearerJwt:LifetimeMinutes must be greater than zero.");
    }
}
