using System.IO.Pipelines;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Monetail.Windows.Authentication;

namespace Monetail.Windows.Client.Transport;

public sealed partial class MonetailApiClient
{
    private const string RecordRevisionType = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#revision_conflict";

    private static Guid RequireRecordRevision(HttpResponseMessage response, HttpMethod method, Guid? id)
    {
        var media = response.Content.Headers.ContentType;
        if (id is not Guid target || method != HttpMethod.Put && method != HttpMethod.Delete ||
            !string.Equals(media?.MediaType, "application/problem+json", StringComparison.OrdinalIgnoreCase) ||
            media!.Parameters.Any(p => string.Equals(p.Name, "charset", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(p.Value?.Trim('"'), "utf-8", StringComparison.OrdinalIgnoreCase)))
            throw new ApiConnectionException();
        return target;
    }

    // 409のlatestだけに拡張用の受け皿を加える。DTO・詳細GET用設定に未知値は残さない。
    internal static JsonSerializerOptions RecordRevisionOptions(JsonSerializerOptions detailOptions) =>
        WithValidatedExtensions(detailOptions, typeof(ReceiptInfo), typeof(ReceiptGroupInfo), typeof(ReceiptDetailInfo), typeof(TransferInfo));

    internal static JsonSerializerOptions WithValidatedExtensions(JsonSerializerOptions detailOptions, params Type[] types)
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (!types.Contains(info.Type))
                return;
            var pending = new ConditionalWeakTable<object, Dictionary<string, JsonElement>>();
            var extra = info.CreateJsonPropertyInfo(typeof(Dictionary<string, JsonElement>), "extensionData");
            extra.IsExtensionData = true;
            extra.Get = owner => pending.GetOrCreateValue(owner);
            extra.Set = (owner, value) => pending.AddOrUpdate(owner, (Dictionary<string, JsonElement>)value!);
            info.Properties.Add(extra);
            info.OnDeserialized = owner =>
            {
                if (pending.TryGetValue(owner, out var fields))
                {
                    foreach (var value in fields.Values)
                        ValidateStrings(value);
                    pending.Remove(owner);
                }
            };
        });
        return new(detailOptions) { TypeInfoResolver = resolver };
    }

    // JsonSerializerのStream読取はBOMを許すため、非seekableな本文も先頭を消費せず確認する。
    private static async Task<T> ReadStreamedJsonAsync<T>(HttpContent content, JsonSerializerOptions options, CancellationToken token) where T : class
    {
        await using var stream = await content.ReadAsStreamAsync(token);
        var reader = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
        try
        {
            var first = await reader.ReadAsync(token);
            var buffer = first.Buffer;
            var invalid = buffer.IsEmpty || buffer.FirstSpan[0] == 0xef;
            reader.AdvanceTo(buffer.Start);
            if (invalid)
                throw new ApiConnectionException();
            return await JsonSerializer.DeserializeAsync<T>(reader, options, token) ?? throw new JsonException();
        }
        finally
        {
            await reader.CompleteAsync();
        }
    }

    // 外側・latestとも未知拡張だけを個別に検証し、全体を中間DOMにしない。
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
    private sealed record RecordRevisionProblem<T>(string Type, int Status, string Title, string Detail, T Latest) where T : class
    {
        [JsonExtensionData] public Dictionary<string, JsonElement>? Extensions { get; set; }

        internal T ReadLatest()
        {
            if (Type != RecordRevisionType || Status != (int)HttpStatusCode.Conflict || Latest is null)
                throw new ApiConnectionException();
            if (Extensions is not null)
                foreach (var (key, value) in Extensions)
                {
                    if (key is "field" or "errors" or "permissions")
                        throw new ApiConnectionException();
                    ValidateStrings(value);
                }
            return Latest;
        }
    }
}
