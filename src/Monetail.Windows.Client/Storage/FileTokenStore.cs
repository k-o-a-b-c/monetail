using System.Security.Cryptography;
using System.Text.Json;
using Monetail.Windows.Client.Authentication;

namespace Monetail.Windows.Client;

public sealed class FileTokenStore(string directory, IDataProtector protector) : ITokenStore
{
    private readonly string path = Path.GetFullPath(Path.Combine(directory, "authentication.dat"));

    public TokenSet? Load(ApiEndpoint endpoint)
    {
        var loaded = Load(endpoint, out var corrupt);
        if (!corrupt) return loaded;
        using var lease = TryAcquire() ?? throw new IOException("認証情報を別の処理が使用しています。");
        loaded = Load(endpoint, out corrupt);
        if (corrupt) Clear();
        return loaded;
    }

    public TokenSet? Load(ApiEndpoint endpoint, out bool corrupt)
    {
        corrupt = false;
        ArgumentNullException.ThrowIfNull(endpoint);
        var encrypted = AtomicFile.Read(path);
        if (encrypted is null) return null;

        byte[]? plaintext = null;
        try
        {
            plaintext = protector.Unprotect(encrypted);
            var payload = JsonSerializer.Deserialize<Payload>(plaintext);
            if (payload is { Version: 1 } && payload.AccessTokenExpiresAtUtc != default &&
                !string.IsNullOrWhiteSpace(payload.ApiUrl) && !string.IsNullOrWhiteSpace(payload.AccessToken))
            {
                if (payload.ApiUrl != endpoint.Value) throw new AuthenticationContextChangedException();
                return new TokenSet(payload.AccessToken, payload.RefreshToken, payload.AccessTokenExpiresAtUtc);
            }
        }
        catch (CryptographicException) { }
        catch (JsonException) { }
        finally
        {
            if (plaintext is not null) CryptographicOperations.ZeroMemory(plaintext);
        }
        corrupt = true;
        return null;
    }

    public object? ReadStamp(ApiEndpoint endpoint)
    {
        // 読取開始時点との照合にのみ使う。認証トークンや照合値は記録しない。
        var encrypted = AtomicFile.Read(path);
        return encrypted is null ? null : Convert.ToHexString(SHA256.HashData(encrypted));
    }

    public IDisposable? TryAcquire()
    {
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        try
        {
            // ファイルは残してハンドルだけを閉じる。置換や削除で別のロックを作らない。
            return new FileStream(Path.Combine(directory, "authentication.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException error) when (IsSharingViolation(error)) { return null; }
    }

    public async ValueTask<IDisposable> AcquireAsync(CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (TryAcquire() is { } lease) return lease;
            await Task.Delay(TimeSpan.FromMilliseconds(25), token).ConfigureAwait(false);
        }
    }

    private static bool IsSharingViolation(IOException error) =>
        (error.HResult & 0xffff) == 32 ||
        (OperatingSystem.IsLinux() && (error.HResult & 0xffff) == 11);

    public void Save(ApiEndpoint endpoint, TokenSet tokens)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(tokens);
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(new Payload(1, endpoint.Value,
            tokens.AccessToken, tokens.RefreshToken, tokens.AccessTokenExpiresAtUtc));
        try
        {
            // ディスクへ渡すのは暗号化後のデータだけ。一時ファイルも平文にしない。
            var encrypted = protector.Protect(plaintext);
            AtomicFile.Write(path, encrypted);
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    public void Clear()
    {
        try { File.Delete(path); }
        catch (DirectoryNotFoundException) { }
    }

    private sealed class Payload(int version, string apiUrl, string accessToken,
        string? refreshToken, DateTimeOffset accessTokenExpiresAtUtc)
    {
        public int Version { get; } = version;
        public string ApiUrl { get; } = apiUrl;
        public string AccessToken { get; } = accessToken;
        public string? RefreshToken { get; } = refreshToken;
        public DateTimeOffset AccessTokenExpiresAtUtc { get; } = accessTokenExpiresAtUtc;
    }
}
