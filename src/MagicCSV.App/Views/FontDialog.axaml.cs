using Avalonia.Controls;
using Avalonia.Media;
using MagicCSV.App.Services;
using MagicCSV.Core;

namespace MagicCSV.App.Views;

/// <summary>Lets the user pick the grid's font family and size. Returns the new settings, or null on cancel.</summary>
public partial class FontDialog : Window
{
    public FontDialog() : this(new AppSettings()) { }

    public FontDialog(AppSettings current)
    {
        InitializeComponent();

        var families = FontManager.Current.SystemFonts.Select(f => f.Name)
            .Append(AppSettings.DefaultFontFamily)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        FamilyBox.ItemsSource = families;
        FamilyBox.Text = current.FontFamily;
        SizeBox.Minimum = (decimal)AppSettings.MinFontSize;
        SizeBox.Maximum = (decimal)AppSettings.MaxFontSize;
        SizeBox.Value = (decimal)current.FontSize;

        FamilyBox.TextChanged += (_, _) => UpdatePreview();
        SizeBox.ValueChanged += (_, _) => UpdatePreview();
        ResetButton.Click += (_, _) =>
        {
            FamilyBox.Text = AppSettings.DefaultFontFamily;
            SizeBox.Value = (decimal)AppSettings.DefaultFontSize;
        };
        OkButton.Click += (_, _) => Close(Result);
        CancelButton.Click += (_, _) => Close(null);
        UpdatePreview();
    }

    private AppSettings Result => new AppSettings
    {
        FontFamily = string.IsNullOrWhiteSpace(FamilyBox.Text) ? AppSettings.DefaultFontFamily : FamilyBox.Text.Trim(),
        FontSize = (double)(SizeBox.Value ?? (decimal)AppSettings.DefaultFontSize),
    }.Normalize();

    private void UpdatePreview()
    {
        var result = Result;
        Preview.FontFamily = DisplaySettings.ToFontFamily(result.FontFamily);
        Preview.FontSize = result.FontSize;
    }
}
