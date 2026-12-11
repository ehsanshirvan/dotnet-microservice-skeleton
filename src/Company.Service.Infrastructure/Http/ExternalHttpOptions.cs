using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;
using Polly;

namespace Company.Service.Infrastructure.Http;

internal sealed class ExternalHttpOptions
{
    public const string Section = "ExternalHttp";
    public OutboundPolicy Default { get; set; } = new();
    public Dictionary<string, ExternalClientOptions> Clients { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

internal sealed class ExternalClientOptions
{
    [Required]
    public string? BaseUrl { get; set; }
    public bool OptOut { get; set; }
    public OutboundPolicyOverride? Resilience { get; set; }
}

internal sealed class OutboundPolicy
{
    public int MaxRetryAttempts { get; set; } = 3;
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(2);
    public DelayBackoffType BackoffType { get; set; } = DelayBackoffType.Exponential;
    public bool UseJitter { get; set; } = true;
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(10);
    public TimeSpan TotalTimeout { get; set; } = TimeSpan.FromSeconds(30);
    public double FailureRatio { get; set; } = 0.1;
    public int MinimumThroughput { get; set; } = 100;
    public TimeSpan SamplingDuration { get; set; } = TimeSpan.FromSeconds(30);
    public TimeSpan BreakDuration { get; set; } = TimeSpan.FromSeconds(5);
    public int PermitLimit { get; set; } = 1000;

    public OutboundPolicy Apply(OutboundPolicyOverride? changes) => new()
    {
        MaxRetryAttempts = changes?.MaxRetryAttempts ?? MaxRetryAttempts,
        RetryDelay = changes?.RetryDelay ?? RetryDelay,
        BackoffType = changes?.BackoffType ?? BackoffType,
        UseJitter = changes?.UseJitter ?? UseJitter,
        AttemptTimeout = changes?.AttemptTimeout ?? AttemptTimeout,
        TotalTimeout = changes?.TotalTimeout ?? TotalTimeout,
        FailureRatio = changes?.FailureRatio ?? FailureRatio,
        MinimumThroughput = changes?.MinimumThroughput ?? MinimumThroughput,
        SamplingDuration = changes?.SamplingDuration ?? SamplingDuration,
        BreakDuration = changes?.BreakDuration ?? BreakDuration,
        PermitLimit = changes?.PermitLimit ?? PermitLimit
    };
}

internal sealed class OutboundPolicyOverride
{
    public int? MaxRetryAttempts { get; set; }
    public TimeSpan? RetryDelay { get; set; }
    public DelayBackoffType? BackoffType { get; set; }
    public bool? UseJitter { get; set; }
    public TimeSpan? AttemptTimeout { get; set; }
    public TimeSpan? TotalTimeout { get; set; }
    public double? FailureRatio { get; set; }
    public int? MinimumThroughput { get; set; }
    public TimeSpan? SamplingDuration { get; set; }
    public TimeSpan? BreakDuration { get; set; }
    public int? PermitLimit { get; set; }
}

internal sealed class ExternalHttpOptionsValidator(IReadOnlyCollection<string> clientNames) : IValidateOptions<ExternalHttpOptions>
{
    public ValidateOptionsResult Validate(string? name, ExternalHttpOptions options)
    {
        var errors = new List<string>();
        ValidatePolicy(options.Default, "ExternalHttp:Default", errors);
        foreach (var clientName in clientNames)
        {
            var path = $"ExternalHttp:Clients:{clientName}";
            if (!options.Clients.TryGetValue(clientName, out var client))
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
            else
                ValidatePolicy(options.Default.Apply(client.Resilience), $"{path}:Resilience", errors);
        }

        foreach (var clientName in options.Clients.Keys)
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
