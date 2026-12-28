using System.Collections.ObjectModel;
using System.Text.Json;
using Monetail.Windows.Authentication;

namespace Monetail.Windows.Client.Transport;

internal sealed class HistoryCandidateNames : Collection<string>
{
    protected override void InsertItem(int index, string item)
    {
        if (Count >= 100 || string.IsNullOrWhiteSpace(item) || item.Length > 100)
            throw new JsonException();
        base.InsertItem(index, item);
    }
}

internal sealed record HistorySuggestionsPayload(HistoryCandidateNames Suggestions, bool HasMore)
{
    internal string[] ValidatedNames()
    {
        if (Suggestions is null || HasMore && Suggestions.Count != 100 ||
            Suggestions.Distinct(StringComparer.Ordinal).Count() != Suggestions.Count)
            throw new ApiConnectionException();
        return Suggestions.ToArray();
    }
}
