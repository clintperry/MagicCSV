using MagicCSV.Core;

namespace MagicCSV.Core.Tests;

public sealed class AppSettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "magiccsv-tests-" + Guid.NewGuid().ToString("N"));
    private string SettingsPath => Path.Combine(_dir, "nested", "settings.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Missing_file_gives_defaults()
    {
        var settings = AppSettings.Load(SettingsPath);
        Assert.Equal(AppSettings.DefaultFontFamily, settings.FontFamily);
        Assert.Equal(AppSettings.DefaultFontSize, settings.FontSize);
    }

    [Fact]
    public void Save_then_load_round_trips()
    {
        new AppSettings { FontFamily = "Consolas", FontSize = 14 }.Save(SettingsPath);
        Assert.Equal(new AppSettings { FontFamily = "Consolas", FontSize = 14 }, AppSettings.Load(SettingsPath));
    }

    [Fact]
    public void Corrupt_file_gives_defaults()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, "{ not json");
        Assert.Equal(new AppSettings(), AppSettings.Load(SettingsPath));
    }

    [Fact]
    public void Out_of_range_values_are_normalized()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, """{ "FontFamily": "  ", "FontSize": 400 }""");
        var settings = AppSettings.Load(SettingsPath);
        Assert.Equal(AppSettings.DefaultFontFamily, settings.FontFamily);
        Assert.Equal(AppSettings.MaxFontSize, settings.FontSize);
    }

    [Fact]
    public void Default_font_is_smaller_than_fluent_default()
    {
        var settings = new AppSettings();
        Assert.True(settings.FontSize < 15);
        Assert.True(settings.RowHeight < 32);
    }
}
