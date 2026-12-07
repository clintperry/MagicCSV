using System.Text.Json;
using System.Text.Json.Serialization;

namespace MagicCSV.Core;

/// <summary>
/// User preferences that persist across launches, stored as JSON in the user's app-data folder.
/// </summary>
public sealed record AppSettings
{
    public const string DefaultFontFamily = "Inter";
    public const double DefaultFontSize = 12;
    public const double MinFontSize = 8;
    public const double MaxFontSize = 28;

    public string FontFamily { get; init; } = DefaultFontFamily;
    public double FontSize { get; init; } = DefaultFontSize;

    /// <summary>Save formula cells as formulas (true) or as their results (false, the default, like Excel's CSV export).</summary>
    public bool SaveFormulas { get; init; }

    /// <summary>Row height that comfortably fits one line of text at <see cref="FontSize"/>.</summary>
    [JsonIgnore]
    public double RowHeight => Math.Round(FontSize * 1.5 + 4);

    /// <summary>%APPDATA%/MagicCSV/settings.json (or the platform equivalent).</summary>
    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MagicCSV", "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>Returns a copy with out-of-range or missing values replaced by sensible ones.</summary>
    public AppSettings Normalize() => this with
    {
        FontFamily = string.IsNullOrWhiteSpace(FontFamily) ? DefaultFontFamily : FontFamily.Trim(),
        FontSize = double.IsFinite(FontSize) ? Math.Clamp(FontSize, MinFontSize, MaxFontSize) : DefaultFontSize,
    };

    /// <summary>Loads settings, falling back to defaults if the file is missing or unreadable.</summary>
    public static AppSettings Load(string path)
    {
        try
        {
            if (!File.Exists(path))
                return new AppSettings();
            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), JsonOptions);
            return (settings ?? new AppSettings()).Normalize();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AppSettings();
        }
    }

    public void Save(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(path, JsonSerializer.Serialize(Normalize(), JsonOptions));
    }
}
