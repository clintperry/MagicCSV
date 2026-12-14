using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using MagicCSV.Core;

namespace MagicCSV.App.Views;

public sealed record FindReplaceRequest(string Pattern, string Replacement, bool IgnoreCase);

public sealed class FindReplaceDialog : Window
{
    private readonly TextBox _pattern = new();
    private readonly TextBox _replacement = new();
    private readonly CheckBox _ignoreCase = new() { Content = "Ignore case" };
    private readonly TextBlock _error = new() { IsVisible = false, Foreground = Avalonia.Media.Brushes.IndianRed, TextWrapping = Avalonia.Media.TextWrapping.Wrap };

    public FindReplaceDialog(string? pattern = null, bool ignoreCase = false)
    {
        _pattern.Text = pattern;
        _ignoreCase.IsChecked = ignoreCase;
        Title = "Find and Replace";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var ok = new Button { Content = "Replace All", MinWidth = 100, IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Classes.Add("accent");
        var cancel = new Button { Content = "Cancel", MinWidth = 80, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Click += (_, _) => Accept();
        cancel.Click += (_, _) => Close(null);

        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = "Regular expression" },
                _pattern,
                new TextBlock { Text = "Replace with ($1, $2, … insert capture groups)" },
                _replacement,
                _ignoreCase,
                _error,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { ok, cancel },
                },
            },
        };

        Opened += (_, _) =>
        {
            _pattern.Focus();
            _pattern.SelectAll();
        };
    }

    private void Accept()
    {
        try
        {
            _ = new RegexTextReplacer(_pattern.Text ?? string.Empty, _replacement.Text ?? string.Empty, _ignoreCase.IsChecked == true);
            Close(new FindReplaceRequest(_pattern.Text ?? string.Empty, _replacement.Text ?? string.Empty, _ignoreCase.IsChecked == true));
        }
        catch (ArgumentException ex)
        {
            _error.Text = $"Invalid regular expression: {ex.Message}";
            _error.IsVisible = true;
        }
    }
}
