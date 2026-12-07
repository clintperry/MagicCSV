using Avalonia;
using Avalonia.Media;
using MagicCSV.Core;

namespace MagicCSV.App.Services;

/// <summary>
/// Loads, applies and saves the grid's display font. The font is pushed into application
/// resources (GridFontFamily / GridFontSize) that the grid styles in App.axaml use.
/// </summary>
public static class DisplaySettings
{
    /// <summary>Uri of the Inter font bundled with the app (Avalonia.Fonts.Inter).</summary>
    public const string BundledInter = "fonts:Inter#Inter";

    public static AppSettings Current { get; private set; } = new();

    public static event EventHandler? Changed;

    public static void Load() => Apply(AppSettings.Load(AppSettings.DefaultPath), save: false);

    public static void Apply(AppSettings settings, bool save = true)
    {
        Current = settings.Normalize();
        if (Application.Current is { } app)
        {
            app.Resources["GridFontSize"] = Current.FontSize;
            app.Resources["GridFontFamily"] = ToFontFamily(Current.FontFamily);
        }

        if (save)
        {
            try { Current.Save(AppSettings.DefaultPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* keep running with in-memory settings */ }
        }
        Changed?.Invoke(null, EventArgs.Empty);
    }

    public static FontFamily ToFontFamily(string name) =>
        name == AppSettings.DefaultFontFamily ? new FontFamily(BundledInter) : new FontFamily(name);

    public static Typeface Typeface => new(ToFontFamily(Current.FontFamily));
}
