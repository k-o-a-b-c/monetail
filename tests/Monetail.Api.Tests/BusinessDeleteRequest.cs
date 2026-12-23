using System.Text.Json;
using System.Net.Http.Json;

namespace Monetail.Api.Tests;

/// <summary>既存試験の入力値をDELETEの確定HTTP契約で送信する。</summary>
internal static class BusinessDeleteRequest
{
    internal static HttpRequestMessage Create(string method, string path, object? input)
    {
        if (method != "DELETE")
        {
            var request = new HttpRequestMessage(new HttpMethod(method), path);
            if (input is not null) request.Content = JsonContent.Create(input);
            return request;
        }

        var query = new List<string>();
        string? key = null;
        if (input is not null)
        {
            foreach (var property in JsonSerializer.SerializeToElement(input).EnumerateObject())
            {
                var value = property.Value.ValueKind == JsonValueKind.String
                    ? property.Value.GetString()!
                    : property.Value.ToString();
                if (property.Name == "requestId") key = value;
                else query.Add(Uri.EscapeDataString(property.Name) + "=" + Uri.EscapeDataString(value));
            }
        }
        var target = new HttpRequestMessage(HttpMethod.Delete, query.Count == 0 ? path : path + "?" + string.Join("&", query));
        if (key is not null)
            target.Headers.TryAddWithoutValidation("Idempotency-Key", "\"" + key + "\"");
        return target;
    }
}
