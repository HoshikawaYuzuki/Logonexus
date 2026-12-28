using System.Text.Json;

namespace Logonexus.Api.Services;

internal static class GoogleOAuthCredentialsConfiguration
{
    internal static void Load(ConfigurationManager configuration)
    {
        var clientId = configuration["Google:ClientId"];
        var clientSecret = configuration["Google:ClientSecret"];
        if (!string.IsNullOrWhiteSpace(clientId) && !string.IsNullOrWhiteSpace(clientSecret))
            return;
        if (!string.IsNullOrWhiteSpace(clientId) || !string.IsNullOrWhiteSpace(clientSecret))
            throw new InvalidOperationException("Google OAuth requires both ClientId and ClientSecret.");

        var path = configuration["Google:CredentialsFile"];
        if (string.IsNullOrWhiteSpace(path))
            return;

        string id;
        string secret;
        try
        {
            using var file = File.OpenRead(path);
            using var document = JsonDocument.Parse(file);
            // The checked-in empty object is the optional deployment default.
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && !document.RootElement.EnumerateObject().Any())
                return;
            var web = document.RootElement.GetProperty("web");
            id = web.GetProperty("client_id").GetString() ?? "";
            secret = web.GetProperty("client_secret").GetString() ?? "";
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(secret))
                throw new InvalidOperationException();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            // Do not include the path, JSON parser details or secret values in startup logs.
            throw new InvalidOperationException("Could not load the Google OAuth web client credentials file.");
        }

        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Google:ClientId"] = id,
            ["Google:ClientSecret"] = secret
        });
    }
}
