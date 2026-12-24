using System.Net;
using System.Text;

namespace Monetail.Windows.Client.Tests;

internal static class StoreProblemResponse
{
    internal const string Body = """{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#store_unavailable","title":"保存先を利用できません。","status":503,"detail":"サーバー本文・SQLは表示しません。","extension":{"items":["未知の項目"]}}""";

    internal static HttpResponseMessage Create() => new(HttpStatusCode.ServiceUnavailable)
    {
        Content = new StringContent(Body, Encoding.UTF8, "application/problem+json")
    };
}
