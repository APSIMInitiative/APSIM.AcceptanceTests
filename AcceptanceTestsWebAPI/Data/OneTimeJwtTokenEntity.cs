namespace AcceptanceTestsWebAPI.Data;

/// <summary>Tracks one-time JWT issuance and usage.</summary>
public class SingleUseTokenEntity
{
    public Guid Id { get; set; }
    public string Jti { get; set; } = string.Empty;
    public string Purpose { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime? UsedAtUtc { get; set; }
}