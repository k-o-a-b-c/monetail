using System.Text.Json;

namespace Monetail.WinUI.Views.Workspace;

internal sealed class HomeLayoutSettings(string directory)
{
    internal const double DefaultTop = 0.6;
    internal const double DefaultLeft = 2d / 3;
    internal const double DefaultMemoWidth = 420;
    private const string MemoWidthKey = "memoPanelWidth";
    private const string MemoExpandedKey = "memoPanelExpanded";
    public event Action? Changed;

    private const string TopKey = "homeTopRatio";
    private const string LeftKey = "homeBottomLeftRatio";
    private readonly string path = Path.Combine(directory, "layout.json");

    public (double Top, double Left) Read()
    {
        try
        {
            var values = ReadValues();
            return (ReadRatio(values, TopKey, DefaultTop), ReadRatio(values, LeftKey, DefaultLeft));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return (DefaultTop, DefaultLeft);
        }
    }

    public void Save(bool height, double ratio)
    {
        if (!(ratio is > 0 and < 1))
            throw new ArgumentOutOfRangeException(nameof(ratio));
        var values = ReadValues();
        values[height ? TopKey : LeftKey] = JsonSerializer.SerializeToElement(ratio);
        Write(values);
    }

    public double MemoWidth => ReadMemo().Width;
    public bool MemoExpanded => ReadMemo().Expanded;

    private (double Width, bool Expanded) ReadMemo()
    {
        try
        {
            var values = ReadValues();
            var width = values.TryGetValue(MemoWidthKey, out var w) && w.ValueKind == JsonValueKind.Number &&
                w.TryGetDouble(out var dip) && double.IsFinite(dip) && dip > 0 ? dip : DefaultMemoWidth;
            return (width, !values.TryGetValue(MemoExpandedKey, out var e) || e.ValueKind != JsonValueKind.False);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return (DefaultMemoWidth, true);
        }
    }

    public void SetMemoLayout(double width, bool expanded)
    {
        if (!double.IsFinite(width) || width <= 0)
            throw new ArgumentOutOfRangeException(nameof(width));
        var values = ReadValues();
        values[MemoWidthKey] = JsonSerializer.SerializeToElement(width);
        values[MemoExpandedKey] = JsonSerializer.SerializeToElement(expanded);
        Write(values);
        Changed?.Invoke();
    }

    public void Reset()
    {
        var values = ReadValues();
        values[TopKey] = JsonSerializer.SerializeToElement(DefaultTop);
        values[LeftKey] = JsonSerializer.SerializeToElement(DefaultLeft);
        values[MemoWidthKey] = JsonSerializer.SerializeToElement(DefaultMemoWidth);
        values[MemoExpandedKey] = JsonSerializer.SerializeToElement(true);
        Write(values);
        Changed?.Invoke();
    }

    private static double ReadRatio(Dictionary<string, JsonElement> values, string key, double fallback) =>
        values.TryGetValue(key, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetDouble(out var ratio) && ratio is > 0 and < 1 ? ratio : fallback;

    private Dictionary<string, JsonElement> ReadValues()
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(stream) ?? [];
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            return [];
        }
    }

    private void Write(Dictionary<string, JsonElement> values)
    {
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, $".layout.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, values);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
