using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MagicCSV.Core;

namespace MagicCSV.App.Views;

/// <summary>
/// Content of a column header: the header text plus an Excel style dropdown button that
/// opens the filter/sort menu. The button shows a funnel when the column is filtered and
/// an arrow when it is sorted.
/// </summary>
public sealed class ColumnHeaderView : Grid
{
    private static readonly Geometry Chevron = Geometry.Parse("M0,0 L8,0 L4,4.5 Z");
    private static readonly Geometry Funnel = Geometry.Parse("M0,0 L10,0 L6,5 L6,10 L4,8.5 L4,5 Z");
    private static readonly Geometry ArrowUp = Geometry.Parse("M3,0 L6,4 L4,4 L4,10 L2,10 L2,4 L0,4 Z");
    private static readonly Geometry ArrowDown = Geometry.Parse("M2,0 L4,0 L4,6 L6,6 L3,10 L0,6 L2,6 Z");

    private readonly TextBlock _text;
    private readonly Avalonia.Controls.Shapes.Path _sortIcon;
    private readonly Avalonia.Controls.Shapes.Path _filterIcon;

    public ColumnHeaderView(int columnIndex, string text)
    {
        ColumnIndex = columnIndex;
        ColumnDefinitions = new ColumnDefinitions("*,Auto");

        _text = new TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Children.Add(_text);

        _sortIcon = new Avalonia.Controls.Shapes.Path { IsVisible = false, Width = 6, Height = 10, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 2, 0) };
        _filterIcon = new Avalonia.Controls.Shapes.Path { Data = Chevron, Width = 8, Height = 8, Stretch = Stretch.Uniform };
        _sortIcon.Bind(Avalonia.Controls.Shapes.Shape.FillProperty, this.GetResourceObservable("SystemControlForegroundBaseHighBrush"));
        _filterIcon.Bind(Avalonia.Controls.Shapes.Shape.FillProperty, this.GetResourceObservable("SystemControlForegroundBaseHighBrush"));

        DropDownButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _sortIcon, _filterIcon },
            },
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Focusable = false,
        };
        DropDownButton.Classes.Add("headerFilter");
        ToolTip.SetTip(DropDownButton, "Sort and filter");
        SetColumn(DropDownButton, 1);
        Children.Add(DropDownButton);
    }

    public int ColumnIndex { get; }
    public string Text => _text.Text ?? string.Empty;
    public Button DropDownButton { get; }

    /// <summary>Width the header needs beyond its text (button, margins), used for auto-fit.</summary>
    public double ChromeWidth => DropDownButton.DesiredSize.Width + DropDownButton.Margin.Left + 6;

    public void SetState(bool filtered, SortDirection? sort)
    {
        _filterIcon.Data = filtered ? Funnel : Chevron;
        _filterIcon.Width = filtered ? 9 : 8;
        _filterIcon.Height = filtered ? 9 : 8;
        _sortIcon.IsVisible = sort is not null;
        _sortIcon.Data = sort == SortDirection.Descending ? ArrowDown : ArrowUp;
        DropDownButton.Classes.Set("active", filtered || sort is not null);

        string tip = "Sort and filter";
        if (filtered) tip += " (filtered)";
        if (sort is not null) tip += sort == SortDirection.Ascending ? " (sorted A → Z)" : " (sorted Z → A)";
        ToolTip.SetTip(DropDownButton, tip);
    }
}
