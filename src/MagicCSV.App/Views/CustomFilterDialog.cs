using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MagicCSV.Core;

namespace MagicCSV.App.Views;

/// <summary>
/// Excel's "Custom AutoFilter" dialog: "Show rows where &lt;column&gt;" followed by two
/// operator/value rows joined by And or Or. ShowDialog returns a <see cref="ConditionFilter"/> or null.
/// </summary>
public sealed class CustomFilterDialog : Window
{
    private static readonly FilterOperator[] Operators = Enum.GetValues<FilterOperator>();

    private readonly ComboBox _op1 = OperatorBox(includeBlank: false);
    private readonly ComboBox _op2 = OperatorBox(includeBlank: true);
    private readonly AutoCompleteBox _value1;
    private readonly AutoCompleteBox _value2;
    private readonly RadioButton _and = new() { Content = "_And", GroupName = "join", IsChecked = true };
    private readonly RadioButton _or = new() { Content = "_Or", GroupName = "join" };
    private readonly TextBlock _error = new() { IsVisible = false, Foreground = Avalonia.Media.Brushes.IndianRed, TextWrapping = Avalonia.Media.TextWrapping.Wrap };

    public CustomFilterDialog() : this("Column", [], new ConditionFilter(new FilterCondition(FilterOperator.Equals, ""))) { }

    public CustomFilterDialog(string columnName, IReadOnlyList<string> values, ConditionFilter preset)
    {
        Title = "Custom AutoFilter";
        Width = 580;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var suggestions = values.Where(v => v.Length > 0).ToList();
        _value1 = ValueBox(suggestions);
        _value2 = ValueBox(suggestions);

        _op1.SelectedIndex = Array.IndexOf(Operators, preset.First.Operator);
        _value1.Text = preset.First.Value;
        if (preset.Second is { } second)
        {
            _op2.SelectedIndex = Array.IndexOf(Operators, second.Operator) + 1;
            _value2.Text = second.Value;
        }
        else
        {
            _op2.SelectedIndex = 0;
        }
        (preset.MatchAll ? _and : _or).IsChecked = true;

        var ok = new Button { Content = "OK", MinWidth = 80, IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Classes.Add("accent");
        var cancel = new Button { Content = "Cancel", MinWidth = 80, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Click += (_, _) => Accept();
        cancel.Click += (_, _) => Close(null);

        var conditions = new Grid { ColumnDefinitions = new ColumnDefinitions("250,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto"), ColumnSpacing = 8, RowSpacing = 8 };
        Place(conditions, _op1, 0, 0);
        Place(conditions, _value1, 0, 1);
        var join = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Margin = new Thickness(16, 0, 0, 0), Children = { _and, _or } };
        Place(conditions, join, 1, 0);
        Grid.SetColumnSpan(join, 2);
        Place(conditions, _op2, 2, 0);
        Place(conditions, _value2, 2, 1);

        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = "Show rows where:", FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = columnName, Margin = new Thickness(8, 0, 0, 0) },
                conditions,
                new TextBlock { Text = "Use ? and * as wildcards, or choose a regular-expression condition (case-insensitive).", Opacity = 0.75, FontSize = 12 },
                _error,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { ok, cancel } },
            },
        };

        Opened += (_, _) => _value1.Focus();
    }

    private ConditionFilter Result
    {
        get
        {
            var first = new FilterCondition(Operators[Math.Max(0, _op1.SelectedIndex)], _value1.Text ?? string.Empty);
            FilterCondition? second = _op2.SelectedIndex > 0
                ? new FilterCondition(Operators[_op2.SelectedIndex - 1], _value2.Text ?? string.Empty)
                : null;
            return new ConditionFilter(first, second, MatchAll: _and.IsChecked == true);
        }
    }

    private void Accept()
    {
        var result = Result;
        try
        {
            _ = result.Prepare([]);
            Close(result);
        }
        catch (ArgumentException ex)
        {
            _error.Text = $"Invalid regular expression: {ex.Message}";
            _error.IsVisible = true;
        }
    }

    private static ComboBox OperatorBox(bool includeBlank)
    {
        var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        if (includeBlank) box.Items.Add(new ComboBoxItem { Content = " " });
        foreach (var op in Operators)
            box.Items.Add(new ComboBoxItem { Content = FilterCondition.Label(op) });
        return box;
    }

    private static AutoCompleteBox ValueBox(IReadOnlyList<string> suggestions) => new()
    {
        ItemsSource = suggestions,
        FilterMode = AutoCompleteFilterMode.ContainsOrdinal,
        MinimumPrefixLength = 0,
        MaxDropDownHeight = 240,
    };

    private static void Place(Grid grid, Control control, int row, int column)
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        grid.Children.Add(control);
    }
}

/// <summary>Excel's "Top 10 AutoFilter" dialog. ShowDialog returns a <see cref="TopFilter"/> or null.</summary>
public sealed class Top10Dialog : Window
{
    public Top10Dialog()
    {
        Title = "Top 10 AutoFilter";
        Width = 380;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var which = new ComboBox { Items = { new ComboBoxItem { Content = "Top" }, new ComboBoxItem { Content = "Bottom" } }, SelectedIndex = 0, MinWidth = 90 };
        var count = new NumericUpDown { Minimum = 1, Maximum = 500, Value = 10, Increment = 1, FormatString = "0", Width = 120 };
        var unit = new ComboBox { Items = { new ComboBoxItem { Content = "Items" }, new ComboBoxItem { Content = "Percent" } }, SelectedIndex = 0, MinWidth = 100 };

        var ok = new Button { Content = "OK", MinWidth = 80, IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Classes.Add("accent");
        var cancel = new Button { Content = "Cancel", MinWidth = 80, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Click += (_, _) => Close(new TopFilter((int)(count.Value ?? 10), Top: which.SelectedIndex == 0, Percent: unit.SelectedIndex == 1));
        cancel.Click += (_, _) => Close(null);

        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = "Show", FontWeight = FontWeight.SemiBold },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { which, count, unit } },
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { ok, cancel } },
            },
        };
    }
}
