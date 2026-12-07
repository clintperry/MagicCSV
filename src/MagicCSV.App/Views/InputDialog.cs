using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace MagicCSV.App.Views;

/// <summary>A small "enter a value" dialog. ShowDialog returns the text, or null on cancel.</summary>
public sealed class InputDialog : Window
{
    private readonly TextBox _box;
    private readonly Func<string, string?>? _validate;
    private readonly TextBlock _error;

    public InputDialog() : this("Value", "Enter a value:", string.Empty) { }

    /// <param name="validate">Returns an error message for invalid input, or null when it's fine.</param>
    public InputDialog(string title, string prompt, string initial, Func<string, string?>? validate = null)
    {
        Title = title;
        Width = 360;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _validate = validate;

        _box = new TextBox { Text = initial };
        _error = new TextBlock { IsVisible = false, Foreground = Avalonia.Media.Brushes.IndianRed, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var ok = new Button { Content = "OK", MinWidth = 80, IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Classes.Add("accent");
        var cancel = new Button { Content = "Cancel", MinWidth = 80, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Click += (_, _) => Accept();
        cancel.Click += (_, _) => Close(null);

        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = prompt, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                _box,
                _error,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { ok, cancel } },
            },
        };

        Opened += (_, _) =>
        {
            _box.Focus();
            _box.SelectAll();
        };
    }

    private void Accept()
    {
        var text = _box.Text ?? string.Empty;
        if (_validate?.Invoke(text) is { } error)
        {
            _error.Text = error;
            _error.IsVisible = true;
            return;
        }
        Close(text);
    }
}
