using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace Company.Service.Infrastructure.Secrets;

internal sealed class VaultConfigurationProvider : ConfigurationProvider
{
    private readonly VaultOptions options;
    private readonly HttpMessageHandler? messageHandler;

    public VaultConfigurationProvider(VaultOptions options, HttpMessageHandler? messageHandler = null)
    {
        this.options = options;
        this.messageHandler = messageHandler;
    }

    public override void Load()
    {
        if (!options.Enabled) return;

        try
        {
            options.Validate();
            using var client = messageHandler is null
                ? new HttpClient()
                : new HttpClient(messageHandler, disposeHandler: false);
            client.Timeout = TimeSpan.FromSeconds(10);
            client.BaseAddress = new Uri(options.Address!.TrimEnd('/') + "/");

            var token = Authenticate(client);
            try
            {
                Data = ReadSecrets(client, token);
            }
            finally
            {
                RevokeToken(client, token);
            }
        }
        catch (Exception exception) when (exception is not InvalidOperationException)
        {
            if (options.FailOnError)
                throw new InvalidOperationException("Unable to load application configuration from HashiCorp Vault. Check Vault connectivity, AppRole credentials, and the configured KV v2 path.");

            Data = new Dictionary<string, string?>();
        }
    }

    private string Authenticate(HttpClient client)
    {
        var body = JsonSerializer.Serialize(new { role_id = options.RoleId, secret_id = options.SecretId });
        using var request = new HttpRequestMessage(HttpMethod.Post, "v1/auth/approle/login")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };

        using var response = client.Send(request);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Vault AppRole authentication failed with HTTP {(int)response.StatusCode}.");

        using var document = JsonDocument.Parse(response.Content.ReadAsStream());
        if (!document.RootElement.TryGetProperty("auth", out var auth)
            || !auth.TryGetProperty("client_token", out var token)
            || string.IsNullOrWhiteSpace(token.GetString()))
            throw new InvalidOperationException("Vault AppRole authentication response did not contain a client token.");

        return token.GetString()!;
    }

    private Dictionary<string, string?> ReadSecrets(HttpClient client, string token)
    {
        var mount = EscapePath(options.MountPath);
        var path = EscapePath(options.SecretPath);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"v1/{mount}/data/{path}");
        request.Headers.Add("X-Vault-Token", token);

        using var response = client.Send(request);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Vault KV v2 read failed with HTTP {(int)response.StatusCode}.");

        using var document = JsonDocument.Parse(response.Content.ReadAsStream());
        if (!document.RootElement.TryGetProperty("data", out var outer)
            || !outer.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Vault KV v2 response did not contain a data object.");

        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        Flatten(data, options.KeyPrefix.Trim(':'), values);
        return values;
    }

    private static void RevokeToken(HttpClient client, string token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "v1/auth/token/revoke-self");
            request.Headers.Add("X-Vault-Token", token);
            using var response = client.Send(request);
        }
        catch
        {
            // The token is short-lived and expires according to its Vault lease if revocation is unavailable.
            // Never log the request, response, token, or transport exception.
        }
    }

    private static string EscapePath(string path) =>
        string.Join("/", path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));

    private static void Flatten(JsonElement element, string prefix, IDictionary<string, string?> values)
    {
        foreach (var property in element.EnumerateObject())
        {
            var key = string.IsNullOrEmpty(prefix) ? property.Name : $"{prefix}:{property.Name}";
            switch (property.Value.ValueKind)
            {
                case JsonValueKind.Object:
                    Flatten(property.Value, key, values);
                    break;
                case JsonValueKind.Array:
                    var index = 0;
                    foreach (var item in property.Value.EnumerateArray())
                        FlattenValue(item, $"{key}:{index++}", values);
                    break;
                case JsonValueKind.Null:
                    values[key] = null;
                    break;
                default:
                    values[key] = property.Value.ToString();
                    break;
            }
        }
    }

    private static void FlattenValue(JsonElement element, string key, IDictionary<string, string?> values)
    {
        if (element.ValueKind == JsonValueKind.Object)
            Flatten(element, key, values);
        else if (element.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var item in element.EnumerateArray())
                FlattenValue(item, $"{key}:{index++}", values);
        }
        else
            values[key] = element.ValueKind == JsonValueKind.Null ? null : element.ToString();
    }
}