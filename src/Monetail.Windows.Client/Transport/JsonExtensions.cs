using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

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
}
