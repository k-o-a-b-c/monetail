using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Monetail.Windows.Authentication;

namespace Monetail.Windows.Client.Transport;

public sealed partial class MonetailApiClient
{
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
}
