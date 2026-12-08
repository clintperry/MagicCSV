using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using MagicCSV.App.ViewModels;

namespace MagicCSV.App.Views;

public sealed record CsvDiffSelection(int LeftIndex, int RightIndex);

public sealed class CsvDiffPickerDialog : Window
{
    private readonly ComboBox _left;
    private readonly ComboBox _right;
    private readonly TextBlock _error = new()
    {
        IsVisible = false,
        Foreground = Avalonia.Media.Brushes.IndianRed,
        TextWrapping = Avalonia.Media.TextWrapping.Wrap,
    };

    public CsvDiffPickerDialog(IReadOnlyList<MainViewModel> documents, int activeIndex)
    {
        string[] labels = documents.Select((document, index) => $"{index + 1}. {document.FileName}").ToArray();
        _left = new ComboBox { ItemsSource = labels, SelectedIndex = activeIndex, MinWidth = 340 };
        int rightIndex = documents.Count > 1 ? (activeIndex + 1) % documents.Count : -1;
        _right = new ComboBox { ItemsSource = labels, SelectedIndex = rightIndex, MinWidth = 340 };

        Title = "Compare Open CSV Tabs";
        Width = 440;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var compare = new Button
        {
            Content = "Compare",
            MinWidth = 90,
            IsDefault = true,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        compare.Classes.Add("accent");
        var cancel = new Button { Content = "Cancel", MinWidth = 80, IsCancel = true };
        compare.Click += (_, _) => Accept();
        cancel.Click += (_, _) => Close(null);

        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = "Compare CSV contents by row and column position. Unsaved edits are included; filters and sorting are ignored." },
                new TextBlock { Text = "Left side" },
                _left,
                new TextBlock { Text = "Right side" },
                _right,
                _error,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { compare, cancel },
                },
            },
        };
    }

    private void Accept()
    {
        if (_left.SelectedIndex < 0 || _right.SelectedIndex < 0)
        {
            _error.Text = "Choose two open CSV tabs.";
            _error.IsVisible = true;
            return;
        }
        if (_left.SelectedIndex == _right.SelectedIndex)
        {
            _error.Text = "Choose two different tabs to compare.";
            _error.IsVisible = true;
            return;
        }
        Close(new CsvDiffSelection(_left.SelectedIndex, _right.SelectedIndex));
    }
}
