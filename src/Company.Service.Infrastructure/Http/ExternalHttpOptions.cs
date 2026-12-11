using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;
using Polly;

namespace Company.Service.Infrastructure.Http;

internal sealed class ExternalHttpOptions
{
    public const string Section = "ExternalHttp";
    public OutboundPolicySettings Default { get; set; } = new();
    public Dictionary<string, ExternalClientOptions> Clients { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

internal sealed class ExternalClientOptions
{
    [Required]
    public string? BaseUrl { get; set; }
    public bool OptOut { get; set; }
    public OutboundPolicySettings? Resilience { get; set; }
}

internal sealed record OutboundPolicy(
    int MaxRetryAttempts,
    TimeSpan RetryDelay,
    DelayBackoffType BackoffType,
    bool UseJitter,
    TimeSpan AttemptTimeout,
    TimeSpan TotalTimeout,
    double FailureRatio,
    int MinimumThroughput,
    TimeSpan SamplingDuration,
    TimeSpan BreakDuration,
    int PermitLimit);

internal sealed class OutboundPolicySettings
{
    [Required] public int? MaxRetryAttempts { get; set; }
    [Required] public TimeSpan? RetryDelay { get; set; }
    [Required] public DelayBackoffType? BackoffType { get; set; }
    [Required] public bool? UseJitter { get; set; }
    [Required] public TimeSpan? AttemptTimeout { get; set; }
    [Required] public TimeSpan? TotalTimeout { get; set; }
    [Required] public double? FailureRatio { get; set; }
    [Required] public int? MinimumThroughput { get; set; }
    [Required] public TimeSpan? SamplingDuration { get; set; }
    [Required] public TimeSpan? BreakDuration { get; set; }
    [Required] public int? PermitLimit { get; set; }

    // The full default is validated before any policy is constructed. Overrides may omit any member.
    public OutboundPolicy Apply(OutboundPolicySettings? changes) => new(
        (changes?.MaxRetryAttempts ?? MaxRetryAttempts)!.Value,
        (changes?.RetryDelay ?? RetryDelay)!.Value,
        (changes?.BackoffType ?? BackoffType)!.Value,
        (changes?.UseJitter ?? UseJitter)!.Value,
        (changes?.AttemptTimeout ?? AttemptTimeout)!.Value,
        (changes?.TotalTimeout ?? TotalTimeout)!.Value,
        (changes?.FailureRatio ?? FailureRatio)!.Value,
        (changes?.MinimumThroughput ?? MinimumThroughput)!.Value,
        (changes?.SamplingDuration ?? SamplingDuration)!.Value,
        (changes?.BreakDuration ?? BreakDuration)!.Value,
        (changes?.PermitLimit ?? PermitLimit)!.Value);
}

internal sealed class ExternalHttpOptionsValidator(IReadOnlyCollection<string> clientNames) : IValidateOptions<ExternalHttpOptions>
{
    public ValidateOptionsResult Validate(string? name, ExternalHttpOptions options)
    {
        var errors = new List<string>();
        var requiredDefaults = new List<ValidationResult>();
        var defaults = options.Default ?? new OutboundPolicySettings();
        var clients = options.Clients ?? new Dictionary<string, ExternalClientOptions>(StringComparer.OrdinalIgnoreCase);
        var hasDefaults = Validator.TryValidateObject(defaults, new ValidationContext(defaults),
            requiredDefaults, validateAllProperties: true);
        foreach (var member in requiredDefaults.SelectMany(failure => failure.MemberNames))
            errors.Add($"'ExternalHttp:Default:{member}' is required.");

        if (hasDefaults)
            ValidatePolicy(defaults.Apply(null), "ExternalHttp:Default", errors);
        foreach (var clientName in clientNames)
        {
            var path = $"ExternalHttp:Clients:{clientName}";
            if (!clients.TryGetValue(clientName, out var client) || client is null)
            {
                errors.Add($"Missing configuration '{path}'.");
                continue;
            }

            var annotations = new List<ValidationResult>();
            if (!Validator.TryValidateObject(client, new ValidationContext(client), annotations, validateAllProperties: true)
                || client.BaseUrl != client.BaseUrl?.Trim()
                || !Uri.TryCreate(client.BaseUrl, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
                || string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo)
                || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) )
            {
                errors.Add($"'{path}:BaseUrl' must be an absolute HTTP(S) base URL without user info, query or fragment.");
            }

            if (client.OptOut && client.Resilience is not null)
                errors.Add($"'{path}:OptOut' cannot be combined with a resilience override.");
            else if (hasDefaults && client.Resilience is not null)
                ValidatePolicy(defaults.Apply(client.Resilience), $"{path}:Resilience", errors);
        }

        foreach (var clientName in clients.Keys)
            if (!clientNames.Contains(clientName, StringComparer.OrdinalIgnoreCase))
                errors.Add($"'ExternalHttp:Clients:{clientName}' does not match a discovered client.");

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    private static void ValidatePolicy(OutboundPolicy policy, string path, List<string> errors)
    {
        void Require(bool valid, string property, string message)
        {
            if (!valid)
                errors.Add($"'{path}:{property}' {message}.");
        }

        var minimumTimeout = TimeSpan.FromMilliseconds(10);
        var maximumTimeout = TimeSpan.FromDays(1);
        Require(policy.MaxRetryAttempts >= 0, nameof(policy.MaxRetryAttempts), "must be non-negative");
        Require(policy.RetryDelay >= TimeSpan.Zero && policy.RetryDelay <= policy.TotalTimeout, nameof(policy.RetryDelay), "must be non-negative and no longer than TotalTimeout");
        Require(Enum.IsDefined(policy.BackoffType), nameof(policy.BackoffType), "must be Constant, Linear or Exponential");
        Require(policy.AttemptTimeout >= minimumTimeout && policy.AttemptTimeout <= policy.TotalTimeout, nameof(policy.AttemptTimeout), "must be at least 10 milliseconds and no longer than TotalTimeout");
        Require(policy.TotalTimeout >= minimumTimeout && policy.TotalTimeout <= maximumTimeout, nameof(policy.TotalTimeout), "must be between 10 milliseconds and one day");
        Require(policy.FailureRatio is > 0 and <= 1, nameof(policy.FailureRatio), "must be greater than zero and at most one");
        Require(policy.MinimumThroughput >= 2, nameof(policy.MinimumThroughput), "must be at least 2");
        Require(policy.SamplingDuration >= TimeSpan.FromMilliseconds(500) && policy.SamplingDuration <= maximumTimeout
            && policy.AttemptTimeout <= policy.SamplingDuration / 2, nameof(policy.SamplingDuration),
            "must be between 500 milliseconds and one day, and at least twice AttemptTimeout");
        Require(policy.BreakDuration >= TimeSpan.FromMilliseconds(500) && policy.BreakDuration <= maximumTimeout, nameof(policy.BreakDuration), "must be between 500 milliseconds and one day");
        Require(policy.PermitLimit > 0, nameof(policy.PermitLimit), "must be positive");
    }
}
