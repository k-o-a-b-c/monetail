using System.Text.Json;
using Monetail.WinUI.Views.Workspace;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed class HomeLayoutSettingsTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("monetail-layout-").FullName;
    private string SettingsPath => Path.Combine(directory, "layout.json");

    [Fact]
    public void MissingOrCorruptSettingsUseDefaultsWithoutWriting()
    {
        var settings = new HomeLayoutSettings(directory);
        var defaults = (0.6, 2d / 3);
        Assert.Equal(defaults, settings.Read());
        Assert.False(File.Exists(SettingsPath));

        foreach (var invalid in new[] { "{", "[]", """{"homeTopRatio":1,"homeBottomLeftRatio":"0.9"}""" })
        {
            File.WriteAllText(SettingsPath, invalid);
            Assert.Equal(defaults, settings.Read());
            Assert.Equal(invalid, File.ReadAllText(SettingsPath));
        }
    }

    [Fact]
    public void AdjustmentAndResetPreserveOtherKeysAndFiles()
    {
        var settings = new HomeLayoutSettings(directory);
        var otherFile = Path.Combine(directory, "other-settings.json");
        File.WriteAllText(otherFile, "unrelated");
        File.WriteAllText(SettingsPath, """{"homeTopRatio":0.4,"other":{"mode":"keep"}}""");
        settings.Save(height: false, ratio: 0.7);
        Assert.Equal((0.4, 0.7), new HomeLayoutSettings(directory).Read());
        AssertOtherKey();

        settings.Reset();
        Assert.Equal((0.6, 2d / 3), new HomeLayoutSettings(directory).Read());
        AssertOtherKey();
        Assert.Equal("unrelated", File.ReadAllText(otherFile));

        void AssertOtherKey()
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(SettingsPath));
            Assert.Equal("keep", document.RootElement.GetProperty("other").GetProperty("mode").GetString());
        }
    }

    [Fact]
    public void PanelAndReportShareTheFileAndResetRestoresAllFiveSettings()
    {
        var settings = new HomeLayoutSettings(directory);
        File.WriteAllText(SettingsPath, """{"homeTopRatio":0.4,"memoPanelWidth":-3,"memoPanelExpanded":"broken","other":1}""");
        Assert.True(settings.MemoExpanded);
        Assert.Equal(HomeLayoutSettings.DefaultMemoWidth, settings.MemoWidth);
        var changes = 0;
        settings.Changed += () => changes++;
        settings.SetMemoLayout(515, false);
        settings.Save(height: false, ratio: 0.7);
        settings.SetReportNameWidth(237.5);
        var reopened = new HomeLayoutSettings(directory);
        Assert.Equal((0.4, 0.7), reopened.Read());
        Assert.Equal(515, reopened.MemoWidth);
        Assert.False(reopened.MemoExpanded);
        Assert.Equal(237.5, reopened.ReportNameWidth);
        settings.Reset();
        Assert.Equal(HomeLayoutSettings.DefaultReportNameWidth, reopened.ReportNameWidth);
        Assert.Equal(2, changes);
        Assert.Equal((0.6, 2d / 3), reopened.Read());
        Assert.Equal(HomeLayoutSettings.DefaultMemoWidth, reopened.MemoWidth);
        Assert.True(reopened.MemoExpanded);
        using var json = JsonDocument.Parse(File.ReadAllBytes(SettingsPath));
        Assert.Equal(1, json.RootElement.GetProperty("other").GetInt32());
    }

    [Theory]
    [InlineData("{\"homeTopRatio\":0.75}")]
    [InlineData("{\"reportNameWidth\":0}")]
    [InlineData("{\"reportNameWidth\":-5}")]
    [InlineData("{\"reportNameWidth\":\"250\"}")]
    [InlineData("{\"reportNameWidth\":1e999}")]
    [InlineData("{")]
    public void MissingOrInvalidReportWidthUsesDefaultWithoutRewritingSettings(string contents)
    {
        var settings = new HomeLayoutSettings(directory);
        Assert.Equal(160d, settings.ReportNameWidth);
        Assert.False(File.Exists(SettingsPath));
        File.WriteAllText(SettingsPath, contents);
        Assert.Equal(160d, settings.ReportNameWidth);
        Assert.Equal(contents, File.ReadAllText(SettingsPath));
        foreach (var invalid in new[] { 0d, -1d, double.NaN, double.PositiveInfinity })
            Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetReportNameWidth(invalid));
        Assert.Equal(contents, File.ReadAllText(SettingsPath));
    }

    [Fact]
    public void UnreadableLayoutUsesDefaultsButCannotSilentlyClaimResetSucceeded()
    {
        var settings = new HomeLayoutSettings(directory);
        Directory.CreateDirectory(SettingsPath);
        var other = Path.Combine(SettingsPath, "keep.txt");
        File.WriteAllText(other, "unrelated");

        Assert.Equal((0.6, 2d / 3), settings.Read());
        Assert.Equal(HomeLayoutSettings.DefaultReportNameWidth, settings.ReportNameWidth);
        var error = Record.Exception(() => settings.Reset());
        Assert.True(error is IOException or UnauthorizedAccessException);
        Assert.Equal("unrelated", File.ReadAllText(other));
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    public void Dispose() => Directory.Delete(directory, recursive: true);
}
