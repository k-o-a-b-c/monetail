using System.Text.Json;
using System.Text.Json.Nodes;
using System.Net.Http.Json;
using System.Net;
using Monetail.Api.Features.Monetail.Ledgers;
using Xunit;

namespace Monetail.Api.Tests;

/// <summary>既存試験の入力値を確定HTTP契約で送信する。</summary>
internal static class BusinessRequest
{
    internal const string ConflictType = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#request_conflict";

    internal static async Task<LedgerResponse> ReadCreatedLedgerAsync(this HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var location = Assert.IsType<Uri>(response.Headers.Location);
        var id = Guid.ParseExact(location.OriginalString["/ledgers/".Length..], "D");
        Assert.Equal($"/ledgers/{id:D}", location.OriginalString);
        var list = (await response.Content.ReadFromJsonAsync<LedgerListResponse>())!;
        Assert.NotEqual(Guid.Empty, list.OrderRevision);
        return Assert.Single(list.Ledgers, row => row.LedgerId == id);
    }

    internal static async Task<string> CreateLedgerIdAsync(this HttpClient client, string name)
    {
        using var response = await client.PostBusinessAsync("/ledgers", new { name, requestId = Guid.NewGuid() });
        return (await response.ReadCreatedLedgerAsync()).LedgerId.ToString("D");
    }

    internal static async Task<HttpResponseMessage> PostBusinessAsync(this HttpClient client, string path, object? input)
    {
        using var request = Create("POST", path, input);
        return await client.SendAsync(request);
    }

    internal static async Task<HttpResponseMessage> PutBusinessAsync(this HttpClient client, string path, object? input)
    {
        using var request = Create("PUT", path, input);
        return await client.SendAsync(request);
    }

    internal static HttpRequestMessage Create(string method, string path, object? input)
    {
        if (method != "DELETE")
        {
            var request = new HttpRequestMessage(new HttpMethod(method), path);
            if (input is not null)
            {
                var body = JsonSerializer.SerializeToNode(input, JsonSerializerOptions.Web);
                if (method is "POST" or "PUT" && body is JsonObject json && json.TryGetPropertyValue("requestId", out var value))
                {
                    json.Remove("requestId");
                    request.Headers.TryAddWithoutValidation("Idempotency-Key", "\"" + value?.ToString() + "\"");
                }
                request.Content = JsonContent.Create(body);
            }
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
