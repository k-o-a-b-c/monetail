using System.Net.Http.Json;
using Monetail.Windows.Authentication;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckTaxRateConnectionCache()
    {
        using var fixture = new SyntheticConnection(saved: true);
        using var connection = fixture.CreateConnection();
        Check(connection.LoadSettings(), "税率キャッシュ検証は既存の接続設定を使用");
        var ledgerId = Guid.NewGuid();
        var previous = connection.Session;
        var previousApi = connection.Api;
        var initial = await previousApi.ListTaxRatesAsync(ledgerId);
        Check(ReferenceEquals(initial, await previousApi.ListTaxRatesAsync(ledgerId)) && fixture.TaxRatesRequests == 1,
            "認証済みの同じ接続では税率履歴を共有する");

        await connection.ConnectAsync(ApiEndpoint.Parse("https://tax-cache-other.example.test"), CancellationToken.None);
        Check(!ReferenceEquals(previous, connection.Session), "接続先変更で新しい認証セッションを開始する");
        try { await previousApi.ListTaxRatesAsync(ledgerId); throw new InvalidOperationException("旧接続の税率キャッシュが使用されました。"); }
        catch (AuthenticationContextChangedException) { }
        Check(fixture.OtherServerRequests.SequenceEqual((string[])["/.well-known/openid-configuration"]) && !fixture.OtherServerAuthenticated,
            "税率キャッシュの切替で元の認証を変更先へ送らない");

        fixture.Tokens.Current = new("synthetic-access", "synthetic-refresh", DateTimeOffset.UtcNow.AddMinutes(10));
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.TaxRatesHandler = (_, _) => pending.Task;
        var api = connection.Api;
        var old = api.ListTaxRatesAsync(ledgerId);
        Check(fixture.TaxRatesRequests == 2, "新しい接続では元のキャッシュを使用せず取得する");
        connection.Dispose();
        pending.SetResult(new() { Content = JsonContent.Create(new { rates = Array.Empty<object>() }) });
        try { await old; throw new InvalidOperationException("破棄後の税率応答が採用されました。"); }
        catch (AuthenticationContextChangedException) { }
        try { await api.ListTaxRatesAsync(ledgerId); throw new InvalidOperationException("破棄後に税率履歴を取得しました。"); }
        catch (AuthenticationContextChangedException) { }
        Check(fixture.TaxRatesRequests == 2, "接続破棄後の読取を拒否する");
    }
}
