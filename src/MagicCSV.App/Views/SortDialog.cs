using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using MagicCSV.Core;

namespace MagicCSV.App.Views;

public sealed class SortDialog : Window
{
    private sealed class SortLevel(ComboBox column, ComboBox direction)
    {
        public ComboBox Column { get; } = column;
        public ComboBox Direction { get; } = direction;
    }

    private readonly IReadOnlyList<string> _columns;
    private readonly StackPanel _levels = new() { Spacing = 6 };
    private readonly List<SortLevel> _sorts = [];
    private readonly TextBlock _error = new() { IsVisible = false, Foreground = Avalonia.Media.Brushes.IndianRed };

    public SortDialog() : this(["Column"], []) { }

    public SortDialog(IReadOnlyList<string> columns, IReadOnlyList<SortSpec> sorts)
    {
        _columns = columns;
        Title = "Sort";
        Width = 620;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        foreach (var sort in sorts)
            AddLevel(sort.Column, sort.Direction);

        var add = new Button { Content = "Add Level", HorizontalAlignment = HorizontalAlignment.Left };
        add.Click += (_, _) => AddLevel(NextAvailableColumn(), SortDirection.Ascending);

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
                new TextBlock { Text = "Sort levels run from highest to lowest priority." },
                _levels,
                _error,
                add,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { ok, cancel },
                },
            },
        };
    }

    private int NextAvailableColumn()
    {
        var used = _sorts.Select(level => level.Column.SelectedIndex).ToHashSet();
        return Enumerable.Range(0, _columns.Count).FirstOrDefault(index => !used.Contains(index));
    }

    private void AddLevel(int column, SortDirection direction)
    {
        var columnBox = new ComboBox
        {
            ItemsSource = _columns,
            SelectedIndex = _columns.Count == 0 ? -1 : Math.Clamp(column, 0, _columns.Count - 1),
            MinWidth = 220,
        };
        var directionBox = new ComboBox
        {
            ItemsSource = new[] { "A to Z", "Z to A" },
            SelectedIndex = direction == SortDirection.Ascending ? 0 : 1,
            MinWidth = 120,
        };
        _sorts.Add(new SortLevel(columnBox, directionBox));
        RefreshLevels();
    }

    private void RefreshLevels()
    {
        _levels.Children.Clear();
        for (int i = 0; i < _sorts.Count; i++)
        {
            int index = i;
            var level = _sorts[i];
            var up = new Button { Content = "↑", IsEnabled = i > 0 };
            var down = new Button { Content = "↓", IsEnabled = i < _sorts.Count - 1 };
            var remove = new Button { Content = "Remove" };
            up.Click += (_, _) => Move(index, -1);
            down.Click += (_, _) => Move(index, 1);
            remove.Click += (_, _) => Remove(index);
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = i == 0 ? "Sort by" : "Then by", Width = 64, VerticalAlignment = VerticalAlignment.Center },
                    level.Column,
                    level.Direction,
                    up,
                    down,
                    remove,
                },
            };
            _levels.Children.Add(row);
        }
    }

    private void Move(int index, int delta)
    {
        var level = _sorts[index];
        _sorts.RemoveAt(index);
        _sorts.Insert(index + delta, level);
        RefreshLevels();
    }

    private void Remove(int index)
    {
        _sorts.RemoveAt(index);
        RefreshLevels();
    }

    private void Accept()
    {
        var result = new List<SortSpec>(_sorts.Count);
        var used = new HashSet<int>();
        foreach (var level in _sorts)
        {
            if (level.Column.SelectedIndex < 0 || !used.Add(level.Column.SelectedIndex))
            {
                _error.Text = "Choose a different column for each sort level.";
                _error.IsVisible = true;
                return;
            }

            result.Add(new SortSpec(level.Column.SelectedIndex,
                level.Direction.SelectedIndex == 1 ? SortDirection.Descending : SortDirection.Ascending));
        }

        Close(result);
    }
}
