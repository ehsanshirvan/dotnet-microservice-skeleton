using Microsoft.Extensions.Options;

namespace Company.Service.Api.Configuration;

internal sealed class ServiceIdempotencyOptionsValidator : IValidateOptions<ServiceIdempotencyOptions>
{
    public ValidateOptionsResult Validate(string? name, ServiceIdempotencyOptions options)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(options.HeaderKeyName)) errors.Add("Idempotency:HeaderKeyName must be a non-empty HTTP header name.");
        if (options.RetentionPeriod <= TimeSpan.Zero) errors.Add("Idempotency:RetentionPeriod must be greater than zero.");
        if (string.IsNullOrWhiteSpace(options.DistributedCacheKeysPrefix)) errors.Add("Idempotency:DistributedCacheKeysPrefix must be non-empty.");
        if (options.DistributedLockTimeout <= TimeSpan.Zero) errors.Add("Idempotency:DistributedLockTimeout must be greater than zero.");
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}