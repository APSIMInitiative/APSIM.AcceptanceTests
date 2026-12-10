using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using AcceptanceTestsWebAPI.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace AcceptanceTestsWebAPI.Services;

public class SingleUseTokenOptions
{
    public string Issuer { get; set; } = string.Empty;
    public string Audience { get; set; } = string.Empty;
    public string SigningKey { get; set; } = string.Empty;
    public int LifetimeMinutes { get; set; } = 10;
}

public class SingleUseTokenService(AcceptanceTestsDbContext db, IOptions<SingleUseTokenOptions> optionsAccessor, TimeProvider timeProvider)
{
    public static class Purposes
    {
        public const string Open = "open";
        public const string Start = "start";
    }

    public sealed record IssueResult(string Token, DateTimeOffset ExpiresOn);

    public enum ValidationResult
    {
        NotSingleUseToken = 0,
        Consumed = 1,
        Invalid = 2,
        WrongPurpose = 3,
        AlreadyUsedOrExpired = 4
    }

    private const string PurposeClaim = "otp_purpose";
    private readonly JwtSecurityTokenHandler tokenHandler = new();
    private readonly SingleUseTokenOptions options = optionsAccessor.Value;

    public async Task<IssueResult> IssueAsync(string purpose, CancellationToken cancellationToken)
    {
        ValidateOptions();

        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTimeOffset expiresOn = now.AddMinutes(options.LifetimeMinutes);
        string jti = Guid.NewGuid().ToString("N");

        List<Claim> claims =
        [
            new Claim(JwtRegisteredClaimNames.Jti, jti),
            new Claim(PurposeClaim, purpose)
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

        SingleUseTokenEntity row = new()
        {
            Id = Guid.NewGuid(),
            Jti = jti,
            Purpose = purpose,
            CreatedAtUtc = now.UtcDateTime,
            ExpiresAtUtc = expiresOn.UtcDateTime,
            UsedAtUtc = null
        };

        await db.SingleUseTokens.AddAsync(row, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);

        return new IssueResult(tokenValue, expiresOn);
    }

    public async Task<ValidationResult> ConsumeIfSingleUseTokenAsync(
        string? authorizationHeader,
        string expectedPurpose,
        CancellationToken cancellationToken)
    {
        ValidateOptions();

        if (!TryGetBearerToken(authorizationHeader, out string tokenValue))
            return ValidationResult.NotSingleUseToken;

        if (!tokenHandler.CanReadToken(tokenValue))
            return ValidationResult.NotSingleUseToken;

        JwtSecurityToken parsed = tokenHandler.ReadJwtToken(tokenValue);
        bool hasManagedIssuer = string.Equals(parsed.Issuer, options.Issuer, StringComparison.Ordinal);
        bool hasManagedAudience = parsed.Audiences.Any(a => a == options.Audience);
        bool hasPurposeClaim = parsed.Claims.Any(c => c.Type == PurposeClaim);

        if (!hasManagedIssuer || !hasManagedAudience || !hasPurposeClaim)
            return ValidationResult.NotSingleUseToken;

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

        int updated = await db.SingleUseTokens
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
            throw new InvalidOperationException("SingleUseJwt options are not configured.");
        }

        if (options.SigningKey.Length < 32)
            throw new InvalidOperationException("SingleUseJwt:SigningKey must be at least 32 characters long.");

        if (options.LifetimeMinutes <= 0)
            throw new InvalidOperationException("SingleUseJwt:LifetimeMinutes must be greater than zero.");
    }
}