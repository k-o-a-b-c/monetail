using System.Text.Json;
using Monetail.Windows.Client.Authentication;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Client;

public sealed class ClientSettingsStore(string directory)
{
    private readonly string path = Path.Combine(directory, "settings.json");
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public ApiEndpoint? Load()
    {
        var contents = AtomicFile.Read(path);
        if (contents is null) return null;

        try
        {
            var settings = JsonSerializer.Deserialize<Settings>(contents, JsonOptions);
            return settings is { Version: 1, ApiUrl: not null } ? ApiEndpoint.Parse(settings.ApiUrl) : null;
        }
        catch (JsonException) { return null; }
        catch (FormatException) { return null; }
    }

    public void Save(ApiEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        AtomicFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(new Settings(1, endpoint.Value), JsonOptions));
    }

    public async Task ConnectAsync(ApiEndpoint? previous, ApiEndpoint candidate, HttpClient http, ITokenStore tokens,
        CancellationToken token)
    {
        object? stamp;
        using (await tokens.AcquireAsync(token))
        {
            if (!Equals(previous, Load())) throw new AuthenticationContextChangedException();
            stamp = tokens.ReadStamp(previous ?? candidate);
        }

        await new MonetailApiClient(candidate, http).CheckConnectionAsync(token);

        using (await tokens.AcquireAsync(token))
        {
            token.ThrowIfCancellationRequested();
            if (!Equals(previous, Load()) || !Equals(stamp, tokens.ReadStamp(previous ?? candidate)))
                throw new AuthenticationContextChangedException();

            // 接続確認と対象の照合後に、従来の順序で設定を保存して旧認証を消去する。
            Save(candidate);
            if (!Equals(previous, candidate)) tokens.Clear();
        }
    }

    private sealed record Settings(int Version, string ApiUrl);
}
