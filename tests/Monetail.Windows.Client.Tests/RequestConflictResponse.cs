using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace Monetail.Windows.Client.Tests;

internal static class RequestConflictResponse
{
    internal const string Body = """{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#request_conflict","title":"要求の競合","status":422,"detail":"要求を確認してください。"}""";

    internal static HttpResponseMessage Create(HttpContent? content = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.UnprocessableEntity)
        {
            Content = content ?? new StringContent(Body, Encoding.UTF8)
        };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/problem+json");
        return response;
    }
}
