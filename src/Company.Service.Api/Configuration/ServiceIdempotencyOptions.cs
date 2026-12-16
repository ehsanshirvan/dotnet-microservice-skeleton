namespace Company.Service.Api.Configuration;

public sealed class ServiceIdempotencyOptions
{
    public const string SectionName = "Idempotency";
    public bool Enabled { get; set; }
    public string HeaderKeyName { get; set; } = "Idempotency-Key";

    public string TenantClaimType { get; set; } = string.Empty;
    public TimeSpan RetentionPeriod { get; set; } = TimeSpan.FromHours(48);
    public string DistributedCacheKeysPrefix { get; set; } = "Company.Service.Api:Idempotency:";
    public TimeSpan DistributedLockTimeout { get; set; } = TimeSpan.FromSeconds(5);
    public bool CacheOnlySuccessResponses { get; set; } = true;
    public bool IsIdempotencyOptional { get; set; }
}