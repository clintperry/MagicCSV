using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace MagicCSV.App.Views;

public sealed record ColumnSelectionRequest(IReadOnlyList<int> Columns, string Separator);

/// <summary>Lets users choose any set of columns for a table transformation.</summary>
public sealed class ColumnSelectionDialog : Window
{
    private readonly string[] _items;
    private readonly ListBox _columns;
    private readonly TextBox _separator = new() { Text = " ", Width = 180 };
    private readonly TextBlock _error = new()
    {
        IsVisible = false,
        Foreground = Avalonia.Media.Brushes.IndianRed,
        TextWrapping = Avalonia.Media.TextWrapping.Wrap,
    };
    private readonly bool _showSeparator;

    public ColumnSelectionDialog(
        string title,
        string description,
        IReadOnlyList<string> headers,
        IEnumerable<int> initiallySelected,
        bool showSeparator)
    {
        _showSeparator = showSeparator;
        _items = headers.Select((header, index) => $"{MagicCSV.Core.CsvDocument.ColumnName(index)} — {header}").ToArray();
        _columns = new ListBox
        {
            ItemsSource = _items,
            SelectionMode = SelectionMode.Multiple,
            MinHeight = 180,
            MaxHeight = 360,
        };
        var selectedItems = _columns.SelectedItems;
        foreach (int index in initiallySelected.Distinct())
            if (index >= 0 && index < _items.Length)
                selectedItems?.Add(_items[index]);

        Title = title;
        Width = 540;
        MinWidth = 440;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var accept = new Button
        {
            Content = showSeparator ? "Merge Columns" : "Remove Duplicates",
            MinWidth = 120,
            IsDefault = true,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        accept.Classes.Add("accent");
        var cancel = new Button { Content = "Cancel", MinWidth = 80, IsCancel = true };
        accept.Click += (_, _) => Accept();
        cancel.Click += (_, _) => Close(null);

        var content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = description, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                _columns,
                _error,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    IsVisible = showSeparator,
                    Children =
                    {
                        new TextBlock { Text = "Separator", VerticalAlignment = VerticalAlignment.Center },
                        _separator,
                    },
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { accept, cancel },
                },
            },
        };
        Content = content;
    }

    private void Accept()
    {
        var selectedItems = _columns.SelectedItems;
        IEnumerable<string> selectedLabels = selectedItems is null ? Array.Empty<string>() : selectedItems.Cast<string>();
        int[] selected = selectedLabels
            .Select(item => Array.IndexOf(_items, item))
            .Where(index => index >= 0)
            .Order()
            .ToArray();
        int minimum = _showSeparator ? 2 : 1;
        if (selected.Length < minimum)
        {
            _error.Text = _showSeparator
                ? "Select at least two columns to merge."
                : "Select at least one column for duplicate detection.";
            _error.IsVisible = true;
            return;
        }

        Close(new ColumnSelectionRequest(selected, _separator.Text ?? string.Empty));
    }
}
