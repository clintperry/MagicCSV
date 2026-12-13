using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MagicCSV.App.Services;
using MagicCSV.App.ViewModels;
using MagicCSV.Core;

namespace MagicCSV.App.Views;

/// <summary>
/// The spreadsheet: every column from A to XFD and every row to 1,048,576, like Excel. Nothing is
/// created per row or column; each frame draws only the cells in view, so the sheet costs the same
/// whether the file has ten rows or a million. Cells past the data are empty space until edited.
/// </summary>
/// <remarks>
/// Selection follows Excel: the active cell (the view model's current row and column, shown in the
/// formula bar) plus an extent cell; the selection is the rectangle between them. Clicking a column
/// or row header selects the whole column or row, and the corner selects everything.
/// </remarks>
public sealed class SheetView : Control
{
    public const double DefaultColumnWidth = 100;
    public const double MinColumnWidth = 20;
    public const double MaxColumnWidth = 1000;

    private const double DividerHitWidth = 4;
    private const double FillHandleSize = 5;
    private const double FilterButtonSize = 15;
    private const double CellPadding = 6;
    private const double CellDragThreshold = 4;
    private const int WheelRows = 3;

    private static readonly Geometry Chevron = Geometry.Parse("M0,0 L8,0 L4,4.5 Z");
    private static readonly Geometry Funnel = Geometry.Parse("M0,0 L10,0 L6,5 L6,10 L4,8.5 L4,5 Z");
    private static readonly Geometry ArrowUp = Geometry.Parse("M3,0 L6,4 L4,4 L4,10 L2,10 L2,4 L0,4 Z");
    private static readonly Geometry ArrowDown = Geometry.Parse("M2,0 L4,0 L4,6 L6,6 L3,10 L0,6 L2,6 Z");

    private readonly ScrollBar _vScroll = new() { Orientation = Orientation.Vertical, AllowAutoHide = false, SmallChange = 1 };
    private readonly ScrollBar _hScroll = new() { Orientation = Orientation.Horizontal, AllowAutoHide = false, SmallChange = 1 };
    private readonly TextBox _editor = new() { IsVisible = false, AcceptsReturn = false, AcceptsTab = false };

    /// <summary>An invisible control placed over a column header, for flyouts to anchor to.</summary>
    private readonly Border _anchor = new() { IsHitTestVisible = false, Background = Brushes.Transparent };
    private Rect _anchorRect;

    private readonly Dictionary<int, double> _widths = [];
    private readonly HashSet<int> _hidden = [];
    private readonly DispatcherTimer _scrollTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };

    private MainViewModel? _vm;
    private int _topRow, _leftColumn;
    private int _extentRow, _extentColumn;
    private int _comparisonActiveRow, _comparisonActiveColumn;
    private int _comparisonRowCount;
    private int _visibleRows = 1, _visibleColumns = 1, _maxLeftColumn;
    private bool _syncingScrollBars, _settingActive;

    private double _rowHeight = 22, _headerHeight = 26, _rowHeaderWidth = 56;
    private Typeface _typeface;
    private double _fontSize = 12;

    private bool _editing, _typedEdit;
    private int _editRow, _editColumn;

    private Drag? _drag;

    private enum DragKind { Cells, Columns, Rows, Resize, Fill }

    public bool ComparisonMode { get; set; }
    public int ComparisonRowCount
    {
        get => _comparisonRowCount;
        set
        {
            _comparisonRowCount = Math.Max(0, value);
            UpdateScrollBars();
            InvalidateVisual();
        }
    }

    public Func<int, int, bool>? DifferentCell { get; set; }
    public Func<int, bool>? DifferentHeader { get; set; }
    public Func<int, bool>? DifferentRow { get; set; }
    public event Action<int, int>? ViewportChanged;

    private sealed class Drag(DragKind kind, int row, int column)
    {
        public DragKind Kind { get; } = kind;
        public int Row { get; } = row;
        public int Column { get; } = column;
        public int TargetRow { get; set; } = row;
        public int TargetColumn { get; set; } = column;
        /// <summary>For a fill drag: the far corner of the source block (Row, Column is its top left).</summary>
        public int Bottom { get; init; } = row;
        public int Right { get; init; } = column;
        public Point StartPoint { get; init; }
        public double StartX { get; init; }
        public double StartWidth { get; init; }
        public Point LastPoint { get; set; }
        public bool HasMoved { get; set; }
    }

    public SheetView()
    {
        Focusable = true;
        ClipToBounds = true;
        _editor.Classes.Add("cellEditor");

        foreach (Control child in new Control[] { _anchor, _editor, _vScroll, _hScroll })
        {
            LogicalChildren.Add(child);
            VisualChildren.Add(child);
        }

        _vScroll.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty && !_syncingScrollBars) ScrollTo((int)Math.Round(_vScroll.Value), _leftColumn);
        };
        _hScroll.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty && !_syncingScrollBars) ScrollTo(_topRow, (int)Math.Round(_hScroll.Value));
        };

        _editor.KeyDown += OnEditorKeyDown;
        _editor.LostFocus += (_, _) => CommitEdit(refocus: false);
        _scrollTimer.Tick += (_, _) => AutoScroll();

        ApplyDisplaySettings();
    }

    // ----- Events for the window -----

    /// <summary>The sort/filter button in a column header was clicked.</summary>
    public event Action<int>? FilterButtonClicked;

    /// <summary>A column header was right-clicked (the column is selected).</summary>
    public event Action<int>? ColumnHeaderMenuRequested;

    /// <summary>A row header was right-clicked (the row is selected, or it was already).</summary>
    public event Action<int>? RowHeaderMenuRequested;

    /// <summary>A cell was right-clicked (the cell is selected, or it was already).</summary>
    public event Action<int, int>? CellMenuRequested;

    /// <summary>The fill handle of a block of cells (top, left, bottom, right) was dragged to a target cell (row, column).</summary>
    public event Action<(int Top, int Left, int Bottom, int Right), int, int, FillMode>? FillRequested;

    /// <summary>The fill handle of a block of cells (top, left, bottom, right) was double-clicked.</summary>
    public event Action<(int Top, int Left, int Bottom, int Right), FillMode>? FillDownRequested;

    /// <summary>In-cell editing started; the text box is the editor (for formula help).</summary>
    public event Action<TextBox>? EditStarted;
    public event Action? EditEnded;

    // ----- View model -----

    public MainViewModel? ViewModel
    {
        get => _vm;
        set
        {
            if (_vm is not null)
            {
                _vm.SheetChanged -= OnSheetChanged;
                _vm.ColumnsReset -= OnSheetChanged;
                _vm.ViewChanged -= OnSheetChanged;
                _vm.DocumentLoaded -= OnDocumentLoaded;
                _vm.PropertyChanged -= OnViewModelPropertyChanged;
            }
            _vm = value;
            if (_vm is not null)
            {
                _vm.SheetChanged += OnSheetChanged;
                _vm.ColumnsReset += OnSheetChanged;
                _vm.ViewChanged += OnSheetChanged;
                _vm.DocumentLoaded += OnDocumentLoaded;
                _vm.PropertyChanged += OnViewModelPropertyChanged;
                if (_vm.CurrentColumnIndex < 0) SetActive(Math.Max(_vm.SelectedRowIndex, 0), 0);
                _extentRow = ActiveRow;
                _extentColumn = ActiveColumn;
            }
            OnDocumentLoaded(null, EventArgs.Empty);
        }
    }

    private int RowCount => ComparisonMode ? Math.Max(1, ComparisonRowCount) : _vm?.ViewRowCount ?? CsvDocument.MaxRows;
    private static int ColumnCount => CsvDocument.MaxColumns;
    private int FrozenColumnCount => ComparisonMode ? 0 : Math.Clamp(_vm?.FrozenColumnCount ?? 0, 0, ColumnCount - 1);
    private double FrozenColumnsWidth
    {
        get
        {
            double width = 0;
            for (int c = 0; c < FrozenColumnCount; c++) width += ColumnWidth(c);
            return width;
        }
    }

    private double ScrollableAreaLeft => Math.Min(CellArea.Right, CellArea.Left + FrozenColumnsWidth);

    private void OnSheetChanged(object? sender, EventArgs e)
    {
        UpdateScrollBars();
        InvalidateVisual();
    }

    private void OnDocumentLoaded(object? sender, EventArgs e)
    {
        CancelEdit(refocus: false);
        _widths.Clear();
        _hidden.Clear();
        _topRow = 0;
        _leftColumn = FrozenColumnCount;
        if (_vm is not null) SetActive(0, 0);
        _extentRow = _extentColumn = 0;
        UpdateScrollBars();
        InvalidateArrange();
        InvalidateVisual();
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_settingActive) return;
        if (e.PropertyName is nameof(MainViewModel.SelectedRowIndex) or nameof(MainViewModel.CurrentColumnIndex))
        {
            if (ComparisonMode) return;
            // Moved by the view model (insert, delete, filter): collapse the selection onto it.
            if (_editing) CancelEdit(refocus: false);
            _extentRow = ActiveRow;
            _extentColumn = ActiveColumn;
            ScrollIntoView(ActiveRow, ActiveColumn);
            InvalidateVisual();
        }
        else if (e.PropertyName == nameof(MainViewModel.FrozenColumnCount))
        {
            _leftColumn = Math.Max(_leftColumn, FrozenColumnCount);
            UpdateScrollBars();
            InvalidateArrange();
            InvalidateVisual();
        }
    }

    // ----- Active cell and selection -----

    public int ActiveRow => Math.Clamp(ComparisonMode ? _comparisonActiveRow : _vm?.SelectedRowIndex ?? 0, 0, RowCount - 1);
    public int ActiveColumn => Math.Clamp(ComparisonMode ? _comparisonActiveColumn : _vm?.CurrentColumnIndex ?? 0, 0, ColumnCount - 1);

    private void SetActive(int row, int column)
    {
        if (_vm is null) return;
        if (ComparisonMode)
        {
            _comparisonActiveRow = Math.Clamp(row, 0, RowCount - 1);
            _comparisonActiveColumn = Math.Clamp(column, 0, ColumnCount - 1);
            return;
        }
        _settingActive = true;
        try
        {
            _vm.SelectedRowIndex = Math.Clamp(row, 0, RowCount - 1);
            _vm.CurrentColumnIndex = Math.Clamp(column, 0, ColumnCount - 1);
        }
        finally { _settingActive = false; }
    }

    /// <summary>The selected rectangle, in grid rows and columns (inclusive).</summary>
    public (int Top, int Left, int Bottom, int Right) Selection =>
        (Math.Min(ActiveRow, _extentRow), Math.Min(ActiveColumn, _extentColumn),
         Math.Max(ActiveRow, _extentRow), Math.Max(ActiveColumn, _extentColumn));

    public bool IsSingleCell => ActiveRow == _extentRow && ActiveColumn == _extentColumn;

    /// <summary>True when whole columns are selected (every row).</summary>
    public bool IsWholeColumns => Selection is { Top: 0 } s && s.Bottom == RowCount - 1;

    /// <summary>True when whole rows are selected (every column).</summary>
    public bool IsWholeRows => Selection is { Left: 0 } s && s.Right == ColumnCount - 1;

    public bool IsAllSelected => IsWholeColumns && IsWholeRows;

    private void Select(int activeRow, int activeColumn, int extentRow, int extentColumn)
    {
        SetActive(activeRow, activeColumn);
        _extentRow = Math.Clamp(extentRow, 0, RowCount - 1);
        _extentColumn = Math.Clamp(extentColumn, 0, ColumnCount - 1);
        InvalidateVisual();
    }

    public void SelectAll()
    {
        CommitEdit(refocus: true);
        Select(0, 0, RowCount - 1, ColumnCount - 1);
        if (!ComparisonMode && _vm is not null) _vm.StatusText = "Selected all cells";
    }

    public void SelectColumns(int from, int to) => Select(0, from, RowCount - 1, to);
    public void SelectRows(int from, int to) => Select(from, 0, to, ColumnCount - 1);

    /// <summary>Selects a single cell and scrolls it into view.</summary>
    public void SelectCell(int row, int column)
    {
        Select(row, column, row, column);
        ScrollIntoView(row, column);
    }

    // ----- Columns: widths and hiding -----

    public double ColumnWidth(int column) =>
        _hidden.Contains(column) ? 0 : _widths.GetValueOrDefault(column, DefaultColumnWidth);

    public void SetColumnWidth(int column, double width)
    {
        _widths[column] = Math.Clamp(Math.Round(width), MinColumnWidth, MaxColumnWidth);
        _hidden.Remove(column);
        UpdateScrollBars();
        InvalidateArrange();
        InvalidateVisual();
    }

    public bool HasHiddenColumns => _hidden.Count > 0;

    public void FreezePanes()
    {
        if (_vm is null) return;
        if (ActiveColumn == 0)
        {
            _vm.StatusText = "Select a cell to the right of the columns to freeze, then choose Freeze Panes.";
            return;
        }

        SetFrozenColumnCount(ActiveColumn);
    }

    public void FreezeFirstColumn() => SetFrozenColumnCount(1);

    public void UnfreezePanes() => SetFrozenColumnCount(0);

    private void SetFrozenColumnCount(int count)
    {
        if (_vm is null) return;
        count = Math.Clamp(count, 0, ColumnCount - 1);
        _vm.FrozenColumnCount = count;
        _vm.StatusText = count == 0
            ? "Unfroze columns."
            : $"Froze columns A through {CsvDocument.ColumnName(count - 1)}. Column headers stay visible.";
    }

    public void HideColumns(int from, int to)
    {
        for (int c = from; c <= to; c++) _hidden.Add(c);
        UpdateScrollBars();
        InvalidateArrange();
        InvalidateVisual();
    }

    public void UnhideAllColumns()
    {
        _hidden.Clear();
        UpdateScrollBars();
        InvalidateArrange();
        InvalidateVisual();
    }

    /// <summary>Sizes a column to its widest value (header included) in the rows shown. Columns past the data keep their width.</summary>
    public void AutoFitColumn(int column, bool report = true)
    {
        if (_vm is null || !_vm.IsEditable || column < 0 || column >= _vm.Columns.Count) return;

        double width = MeasureText(_vm.HeaderAt(column)) + CellPadding * 2 + (_vm.ShowsFilterButton(column) ? FilterButtonSize + 10 : 0);
        IEnumerable<string> values = Enumerable.Range(0, _vm.Rows.Count).Select(r => _vm.DisplayAt(r, column));
        // Every value for normal sized tables; for big ones, the longest few hundred (by characters).
        if (_vm.Rows.Count > 5000) values = values.OrderByDescending(v => v.Length).Take(300);
        foreach (var value in values)
            width = Math.Max(width, MeasureText(CellText(value)) + CellPadding * 2 + 3);

        SetColumnWidth(column, Math.Clamp(Math.Ceiling(width), 30, MaxColumnWidth));
        if (report) _vm.StatusText = $"Auto-fit {_vm.HeaderAt(column)}";
    }

    /// <summary>Auto-fits the selected columns, or every column with data when whole rows or everything is selected.</summary>
    public void AutoFitSelectedColumns()
    {
        if (_vm is null || !_vm.IsEditable) return;
        var (_, left, _, right) = Selection;
        right = Math.Min(right, _vm.Columns.Count - 1);
        for (int c = left; c <= right; c++) AutoFitColumn(c, report: false);
        _vm.StatusText = left == right ? $"Auto-fit {_vm.HeaderAt(left)}" : "Auto-fit columns";
    }

    public void AutoFitAllColumns()
    {
        if (_vm is null || !_vm.IsEditable) return;
        for (int c = 0; c < _vm.Columns.Count; c++) AutoFitColumn(c, report: false);
        _vm.StatusText = "Auto-fit all columns";
    }

    // ----- Display font -----

    public void ApplyDisplaySettings()
    {
        var settings = DisplaySettings.Current;
        _typeface = DisplaySettings.Typeface;
        _fontSize = settings.FontSize;
        _rowHeight = settings.RowHeight;
        _headerHeight = _rowHeight + 4;
        _rowHeaderWidth = Math.Max(40, Math.Ceiling(MeasureText("0000000")) + 14);
        UpdateScrollBars();
        InvalidateArrange();
        InvalidateVisual();
    }

    private double MeasureText(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        return Format(text, null).WidthIncludingTrailingWhitespace;
    }

    private FormattedText Format(string text, IBrush? brush, FontWeight weight = FontWeight.Normal) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            weight == FontWeight.Normal ? _typeface : new Typeface(_typeface.FontFamily, _typeface.Style, weight),
            _fontSize, brush);

    /// <summary>A cell's text on one line (line breaks shown as spaces), capped so huge cells stay cheap to draw.</summary>
    private static string CellText(string value)
    {
        if (value.Length > 400) value = value[..400];
        return value.IndexOfAny(['\r', '\n']) < 0 ? value : value.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
    }

    // ----- Geometry -----

    private double ScrollBarWidth => _vScroll.DesiredSize.Width > 0 ? _vScroll.DesiredSize.Width : 12;
    private double ScrollBarHeight => _hScroll.DesiredSize.Height > 0 ? _hScroll.DesiredSize.Height : 12;

    /// <summary>Where cells are drawn: below the column headers, right of the row headers, inside the scroll bars.</summary>
    private Rect CellArea => new(_rowHeaderWidth, _headerHeight,
        Math.Max(0, Bounds.Width - _rowHeaderWidth - ScrollBarWidth),
        Math.Max(0, Bounds.Height - _headerHeight - ScrollBarHeight));

    private double RowTop(int row) => _headerHeight + (row - _topRow) * _rowHeight;

    private double ColumnLeft(int column)
    {
        double x;
        if (column < FrozenColumnCount)
        {
            x = CellArea.Left;
            for (int c = 0; c < column; c++) x += ColumnWidth(c);
            return x;
        }

        int firstScrollableColumn = Math.Max(_leftColumn, FrozenColumnCount);
        x = CellArea.Left + FrozenColumnsWidth;
        if (column >= firstScrollableColumn)
            for (int c = firstScrollableColumn; c < column; c++) x += ColumnWidth(c);
        else
            for (int c = column; c < firstScrollableColumn; c++) x -= ColumnWidth(c);
        return x;
    }

    private Rect CellRect(int row, int column) =>
        new(ColumnLeft(column), RowTop(row), ColumnWidth(column), _rowHeight);

    /// <summary>The grid row at a y position in the cell area (clamped to the sheet).</summary>
    private int RowAt(double y) =>
        Math.Clamp(_topRow + (int)Math.Floor((y - _headerHeight) / _rowHeight), 0, RowCount - 1);

    /// <summary>The column at an x position right of the row headers (clamped to the sheet).</summary>
    private int ColumnAt(double x)
    {
        double frozenRight = CellArea.Left + FrozenColumnsWidth;
        if (FrozenColumnCount > 0 && x < frozenRight)
        {
            double frozenLeft = CellArea.Left;
            for (int frozenColumn = 0; frozenColumn < FrozenColumnCount; frozenColumn++)
            {
                double width = ColumnWidth(frozenColumn);
                if (x < frozenLeft + width) return frozenColumn;
                frozenLeft += width;
            }
            return FrozenColumnCount - 1;
        }

        double scrollLeft = ScrollableAreaLeft;
        int c = Math.Max(_leftColumn, FrozenColumnCount);
        if (x < scrollLeft) return c;
        double left = scrollLeft;
        while (c < ColumnCount - 1)
        {
            double w = ColumnWidth(c);
            if (x < left + w) return c;
            left += w;
            c++;
        }
        return ColumnCount - 1;
    }

    private Rect FilterButtonRect(int column)
    {
        double right = ColumnLeft(column) + ColumnWidth(column);
        return new Rect(right - FilterButtonSize - 3, (_headerHeight - FilterButtonSize) / 2, FilterButtonSize, FilterButtonSize);
    }

    /// <summary>
    /// The cells the fill handle fills from: the selection, with a whole-row selection cut at the last
    /// column of data (so selecting a row puts the handle on its last cell). Null for whole columns.
    /// </summary>
    private (int Top, int Left, int Bottom, int Right)? FillSource()
    {
        if (_vm is null) return null;
        var (top, left, bottom, right) = Selection;
        if (IsSingleCell) return (top, left, bottom, right);
        if (IsWholeColumns) return null;
        if (IsWholeRows)
        {
            if (_vm.Columns.Count == 0) return null;
            right = Math.Min(right, _vm.Columns.Count - 1);
        }
        return (top, left, bottom, right);
    }

    private Point? FillHandleCenter()
    {
        if (ComparisonMode || _editing || FillSource() is not { } source) return null;
        var rect = CellRect(source.Bottom, source.Right);
        var area = CellArea;
        var corner = rect.BottomRight;
        if (rect.Width <= 0 || corner.X <= area.Left || corner.X > area.Right + 1 || corner.Y <= area.Top || corner.Y > area.Bottom + 1)
            return null;
        return corner;
    }

    // ----- Scrolling -----

    private void ScrollTo(int topRow, int leftColumn)
    {
        topRow = Math.Clamp(topRow, 0, Math.Max(0, RowCount - 1));
        leftColumn = Math.Clamp(leftColumn, FrozenColumnCount, _maxLeftColumn);
        if (topRow == _topRow && leftColumn == _leftColumn) return;
        _topRow = topRow;
        _leftColumn = leftColumn;
        UpdateScrollBars();
        InvalidateArrange();
        InvalidateVisual();
        if (ComparisonMode) ViewportChanged?.Invoke(topRow, leftColumn);
    }

    public void SetViewport(int topRow, int leftColumn) => ScrollTo(topRow, leftColumn);

    public void RefreshComparison() => InvalidateVisual();

    public void ScrollIntoView(int row, int column)
    {
        int top = _topRow, left = _leftColumn;
        if (row < top) top = row;
        else if (row >= top + _visibleRows) top = row - _visibleRows + 1;

        if (column >= FrozenColumnCount && column < left) left = column;
        else if (column >= FrozenColumnCount)
        {
            double right = CellArea.Right, x = ColumnLeftFrom(left, column) + ColumnWidth(column);
            while (left < column && x > right)
            {
                x -= ColumnWidth(left);
                left++;
            }
        }
        ScrollTo(top, left);
    }

    private double ColumnLeftFrom(int left, int column)
    {
        double x = CellArea.Left + FrozenColumnsWidth;
        for (int c = left; c < column; c++) x += ColumnWidth(c);
        return x;
    }

    private void UpdateScrollBars()
    {
        var area = CellArea;
        _visibleRows = Math.Max(1, (int)Math.Floor(area.Height / _rowHeight));
        double scrollableWidth = Math.Max(0, area.Width - FrozenColumnsWidth);
        int columns = 0;
        double width = 0;
        for (int c = Math.Max(_leftColumn, FrozenColumnCount); c < ColumnCount; c++)
        {
            double columnWidth = ColumnWidth(c);
            if (columnWidth == 0) continue;
            if (width >= scrollableWidth) break;
            width += columnWidth;
            columns++;
        }
        _visibleColumns = Math.Max(1, columns);

        _maxLeftColumn = FrozenColumnCount;
        if (scrollableWidth <= 0)
            _maxLeftColumn = ColumnCount - 1;
        else
        {
            double suffixWidth = 0;
            for (int c = ColumnCount - 1; c >= FrozenColumnCount; c--)
            {
                suffixWidth += ColumnWidth(c);
                if (suffixWidth >= scrollableWidth)
                {
                    _maxLeftColumn = c;
                    break;
                }
            }
        }
        _leftColumn = Math.Clamp(_leftColumn, FrozenColumnCount, _maxLeftColumn);

        _syncingScrollBars = true;
        try
        {
            _vScroll.Maximum = Math.Max(0, RowCount - _visibleRows);
            _vScroll.ViewportSize = _visibleRows;
            _vScroll.LargeChange = _visibleRows;
            _vScroll.Value = Math.Min(_topRow, _vScroll.Maximum);

            _hScroll.Minimum = FrozenColumnCount;
            _hScroll.Maximum = _maxLeftColumn;
            _hScroll.ViewportSize = _visibleColumns;
            _hScroll.LargeChange = _visibleColumns;
            _hScroll.Value = _leftColumn;
        }
        finally { _syncingScrollBars = false; }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        double dy = e.Delta.Y, dx = e.Delta.X;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && dx == 0) (dx, dy) = (dy, 0);
        int rows = -(int)Math.Round(dy * WheelRows), columns = -(int)Math.Round(dx * 2);
        if (rows == 0 && dy != 0) rows = dy > 0 ? -1 : 1;
        if (columns == 0 && dx != 0) columns = dx > 0 ? -1 : 1;
        ScrollTo(_topRow + rows, _leftColumn + columns);
        e.Handled = true;
    }

    // ----- Layout -----

    protected override Size MeasureOverride(Size availableSize)
    {
        _vScroll.Measure(availableSize);
        _hScroll.Measure(availableSize);
        _editor.Measure(availableSize);
        _anchor.Measure(availableSize);
        return new Size(double.IsInfinity(availableSize.Width) ? 800 : availableSize.Width,
                        double.IsInfinity(availableSize.Height) ? 600 : availableSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double sw = ScrollBarWidth, sh = ScrollBarHeight;
        _vScroll.Arrange(new Rect(finalSize.Width - sw, 0, sw, Math.Max(0, finalSize.Height - sh)));
        _hScroll.Arrange(new Rect(0, finalSize.Height - sh, Math.Max(0, finalSize.Width - sw), sh));
        _anchor.Arrange(_anchorRect);
        if (_editing)
        {
            var rect = CellRect(_editRow, _editColumn);
            _editor.Arrange(new Rect(rect.X, rect.Y, Math.Max(rect.Width, 40) + 1, rect.Height + 1));
        }
        else
        {
            _editor.Arrange(default);
        }
        UpdateScrollBars();
        return finalSize;
    }

    /// <summary>An invisible control covering a column header, for a flyout to open under.</summary>
    public Control HeaderAnchor(int column)
    {
        ScrollIntoView(ActiveRow, column);
        _anchorRect = new Rect(ColumnLeft(column), 0, ColumnWidth(column), _headerHeight);
        InvalidateArrange();
        UpdateLayout();
        return _anchor;
    }

    // ----- Drawing -----

    private IBrush Resource(string key, IBrush fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : fallback;

    private Color AccentColor =>
        this.TryFindResource("SystemAccentColor", ActualThemeVariant, out var value) && value is Color color ? color : Color.FromRgb(0, 120, 212);

    public override void Render(DrawingContext context)
    {
        var vm = _vm;
        var bounds = new Rect(Bounds.Size);
        var area = CellArea;
        var background = Resource("SystemControlBackgroundAltHighBrush", Brushes.White);
        var foreground = Resource("SystemControlForegroundBaseHighBrush", Brushes.Black);
        var headerBackground = Resource("SystemControlBackgroundChromeMediumLowBrush", Brushes.WhiteSmoke);
        var baseColor = (foreground as ISolidColorBrush)?.Color ?? Colors.Black;
        var gridPen = new Pen(new SolidColorBrush(baseColor, 0.13), 1);
        var headerPen = new Pen(new SolidColorBrush(baseColor, 0.25), 1);
        var accent = AccentColor;
        var selectionFill = new SolidColorBrush(accent, 0.14);
        var headerSelected = new SolidColorBrush(accent, 0.28);
        var selectionPen = new Pen(new SolidColorBrush(accent), 2);

        context.FillRectangle(background, bounds);
        if (vm is null || area.Width <= 0 || area.Height <= 0) return;

        // Visible rows and columns (the last of each may be partly visible).
        int lastRow = Math.Min(RowCount - 1, _topRow + (int)Math.Ceiling(area.Height / _rowHeight));
        var columns = new List<(int Column, double X, double Width)>();
        double frozenX = area.Left;
        for (int c = 0; c < FrozenColumnCount && frozenX < area.Right; c++)
        {
            double w = ColumnWidth(c);
            if (w > 0) columns.Add((c, frozenX, w));
            frozenX += w;
        }

        double scrollX = CellArea.Left + FrozenColumnsWidth;
        double cx = scrollX;
        for (int c = Math.Max(_leftColumn, FrozenColumnCount); c < ColumnCount && cx < area.Right; c++)
        {
            double w = ColumnWidth(c);
            if (w > 0) columns.Add((c, cx, w));
            cx += w;
        }
        double cellsRight = Math.Min(cx, area.Right);
        double cellsBottom = Math.Min(RowTop(lastRow + 1), area.Bottom);
        var (top, left, bottom, right) = Selection;

        // Cells
        using (context.PushClip(area))
        {
            // Selection highlight (everything but the active cell, like Excel).
            if (!IsSingleCell)
            {
                var sel = SelectionRect(top, left, bottom, right).Intersect(area);
                if (sel.Width > 0 && sel.Height > 0)
                {
                    context.FillRectangle(selectionFill, sel);
                    var active = CellRect(ActiveRow, ActiveColumn).Intersect(area);
                    if (active.Width > 0 && active.Height > 0) context.FillRectangle(background, active);
                }
            }

            for (int r = _topRow; r <= lastRow; r++)
            {
                double y = RowTop(r);
                if (r < vm.TotalRowCount || ComparisonMode)
                {
                    foreach (var (c, x, w) in columns)
                    {
                        if (c >= vm.Columns.Count && !ComparisonMode) break;
                        if (ComparisonMode && DifferentCell?.Invoke(r, c) == true)
                            context.FillRectangle(new SolidColorBrush(Color.FromRgb(255, 214, 143), 0.55), new Rect(x, y, w, _rowHeight));
                        var value = ComparisonMode ? vm.DocumentDisplayAt(r, c) : vm.DisplayAt(r, c);
                        if (value.Length == 0 || (_editing && r == _editRow && c == _editColumn)) continue;
                        var text = Format(CellText(value), foreground);
                        using (context.PushClip(new Rect(x, y, w, _rowHeight)))
                            context.DrawText(text, new Point(x + CellPadding, y + (_rowHeight - text.Height) / 2));
                    }
                }
                double ly = Math.Floor(y + _rowHeight) - 0.5;
                context.DrawLine(gridPen, new Point(area.Left, ly), new Point(cellsRight, ly));
            }
            foreach (var (_, x, w) in columns)
            {
                double lx = Math.Floor(x + w) - 0.5;
                context.DrawLine(gridPen, new Point(lx, area.Top), new Point(lx, cellsBottom));
            }

            // Selection border and fill handle.
            if (!_editing)
            {
                var sel = SelectionRect(top, left, bottom, right);
                context.DrawRectangle(null, selectionPen, sel.Deflate(0.5));
                if (!ComparisonMode && _vm?.IsEditable == true && FillHandleCenter() is { } corner)
                    context.FillRectangle(Brushes.Black, new Rect(corner.X - FillHandleSize / 2 - 0.5, corner.Y - FillHandleSize / 2 - 0.5, FillHandleSize, FillHandleSize));
            }

            if (_drag is { Kind: DragKind.Fill } fill && IsOutsideFillSource(fill))
            {
                var preview = CellRect(fill.Row, fill.Column).Union(CellRect(fill.Bottom, fill.Right))
                    .Union(CellRect(fill.TargetRow, fill.TargetColumn));
                var dashed = new Pen(foreground, 1.5) { DashStyle = new DashStyle([3, 2], 0) };
                context.DrawRectangle(null, dashed, preview.Deflate(1));
            }
        }

        // Column headers
        var headerArea = new Rect(area.Left, 0, area.Width, _headerHeight);
        context.FillRectangle(headerBackground, new Rect(0, 0, bounds.Width, _headerHeight));
        using (context.PushClip(headerArea))
        {
            foreach (var (c, x, w) in columns)
            {
                var rect = new Rect(x, 0, w, _headerHeight);
                if (c >= left && c <= right) context.FillRectangle(headerSelected, rect);
                if (ComparisonMode && DifferentHeader?.Invoke(c) == true)
                    context.FillRectangle(new SolidColorBrush(Color.FromRgb(255, 214, 143), 0.55), rect);
                bool button = !ComparisonMode && vm.ShowsFilterButton(c);
                double textRight = x + w - (button ? FilterButtonSize + 6 : 2);
                bool selectedColumn = IsWholeColumns && c >= left && c <= right;
                var text = Format(vm.HeaderAt(c), foreground, selectedColumn ? FontWeight.SemiBold : FontWeight.Normal);
                using (context.PushClip(new Rect(x, 0, Math.Max(0, textRight - x), _headerHeight)))
                    context.DrawText(text, new Point(x + CellPadding, (_headerHeight - text.Height) / 2));
                if (button) DrawFilterButton(context, c, foreground, accent, headerPen);
                double lx = Math.Floor(x + w) - 0.5;
                context.DrawLine(headerPen, new Point(lx, 0), new Point(lx, _headerHeight));
            }
        }
        context.DrawLine(headerPen, new Point(0, _headerHeight - 0.5), new Point(area.Right, _headerHeight - 0.5));

        // Row headers
        context.FillRectangle(headerBackground, new Rect(0, _headerHeight, _rowHeaderWidth, bounds.Height - _headerHeight));
        using (context.PushClip(new Rect(0, area.Top, _rowHeaderWidth, area.Height)))
        {
            for (int r = _topRow; r <= lastRow; r++)
            {
                double y = RowTop(r);
                var rect = new Rect(0, y, _rowHeaderWidth, _rowHeight);
                if (r >= top && r <= bottom) context.FillRectangle(headerSelected, rect);
                if (ComparisonMode && DifferentRow?.Invoke(r) == true)
                    context.FillRectangle(new SolidColorBrush(Color.FromRgb(255, 214, 143), 0.55), rect);
                bool selectedRow = IsWholeRows && r >= top && r <= bottom;
                int rowNumber = ComparisonMode ? r + 1 : vm.RowNumberAt(r);
                var text = Format(rowNumber.ToString(CultureInfo.CurrentCulture), foreground, selectedRow ? FontWeight.SemiBold : FontWeight.Normal);
                context.DrawText(text, new Point((_rowHeaderWidth - text.Width) / 2, y + (_rowHeight - text.Height) / 2));
                double ly = Math.Floor(y + _rowHeight) - 0.5;
                context.DrawLine(headerPen, new Point(0, ly), new Point(_rowHeaderWidth, ly));
            }
        }
        context.DrawLine(headerPen, new Point(_rowHeaderWidth - 0.5, 0), new Point(_rowHeaderWidth - 0.5, area.Bottom));
        if (FrozenColumnCount > 0)
        {
            double dividerX = CellArea.Left + FrozenColumnsWidth - 0.5;
            if (dividerX > CellArea.Left && dividerX < area.Right)
            {
                var frozenPen = new Pen(new SolidColorBrush(baseColor, 0.55), 2);
                context.DrawLine(frozenPen, new Point(dividerX, 0), new Point(dividerX, area.Bottom));
            }
        }

        // Corner: a small triangle, like Excel's select-all button.
        var tri = new StreamGeometry();
        using (var g = tri.Open())
        {
            double s = Math.Min(_headerHeight, _rowHeaderWidth) * 0.45;
            g.BeginFigure(new Point(_rowHeaderWidth - 4, _headerHeight - 4), true);
            g.LineTo(new Point(_rowHeaderWidth - 4, _headerHeight - 4 - s));
            g.LineTo(new Point(_rowHeaderWidth - 4 - s, _headerHeight - 4));
            g.EndFigure(true);
        }
        context.DrawGeometry(IsAllSelected ? new SolidColorBrush(accent) : new SolidColorBrush(baseColor, 0.3), null, tri);

        // The patch between the two scroll bars.
        context.FillRectangle(headerBackground, new Rect(bounds.Width - ScrollBarWidth, bounds.Height - ScrollBarHeight, ScrollBarWidth, ScrollBarHeight));
    }

    /// <summary>The selection's rectangle, limited to just past the cell area so huge selections stay drawable.</summary>
    private Rect SelectionRect(int top, int left, int bottom, int right)
    {
        var area = CellArea;
        int firstRow = Math.Max(top, _topRow - 1), lastRow = Math.Min(bottom, _topRow + _visibleRows + 2);
        double y1 = top < firstRow ? area.Top - 10 : RowTop(top);
        double y2 = bottom > lastRow ? area.Bottom + 10 : RowTop(bottom + 1);
        double x1 = left >= FrozenColumnCount && left < _leftColumn - 1
            ? ScrollableAreaLeft - 10
            : ColumnLeft(left);
        double x2 = right >= FrozenColumnCount && right > _leftColumn + _visibleColumns + 2
            ? area.Right + 10
            : ColumnLeft(right) + ColumnWidth(right);
        if (y2 < y1) y2 = y1;
        if (x2 < x1) x2 = x1;
        return new Rect(x1, y1, x2 - x1, y2 - y1);
    }

    private void DrawFilterButton(DrawingContext context, int column, IBrush foreground, Color accent, IPen border)
    {
        var rect = FilterButtonRect(column);
        bool filtered = _vm!.ViewState.IsFiltered(column);
        var sort = _vm.ViewState.SortDirectionOf(column);
        bool active = filtered || sort is not null;
        var background = active ? new SolidColorBrush(accent, 0.3) : Resource("SystemControlBackgroundAltHighBrush", Brushes.White);
        context.DrawRectangle(background, border, new RoundedRect(rect.Deflate(0.5), 2));

        var glyph = filtered ? Funnel : Chevron;
        double gw = filtered ? 8 : 7, gh = filtered ? 8 : 4;
        double gx = rect.Center.X - gw / 2 + (sort is null ? 0 : 2), gy = rect.Center.Y - gh / 2;
        DrawGlyph(context, glyph, new Rect(gx, gy, gw, gh), foreground);
        if (sort is not null)
            DrawGlyph(context, sort == SortDirection.Descending ? ArrowDown : ArrowUp, new Rect(rect.X + 2, rect.Center.Y - 4, 4, 8), foreground);
    }

    private static void DrawGlyph(DrawingContext context, Geometry glyph, Rect target, IBrush brush)
    {
        var b = glyph.Bounds;
        var transform = Matrix.CreateTranslation(-b.X, -b.Y) * Matrix.CreateScale(target.Width / b.Width, target.Height / b.Height) * Matrix.CreateTranslation(target.X, target.Y);
        using (context.PushTransform(transform))
            context.DrawGeometry(brush, null, glyph);
    }

    // ----- Mouse -----

    private enum Region { None, Corner, ColumnHeader, RowHeader, Cells }

    private Region RegionAt(Point p)
    {
        var area = CellArea;
        if (p.X < 0 || p.Y < 0 || p.X >= area.Right || p.Y >= area.Bottom) return Region.None;
        if (p.Y < _headerHeight) return p.X < _rowHeaderWidth ? Region.Corner : Region.ColumnHeader;
        return p.X < _rowHeaderWidth ? Region.RowHeader : Region.Cells;
    }

    /// <summary>The column whose right edge is under the pointer in the header (for resizing), or -1.</summary>
    private int DividerAt(Point p)
    {
        int column = ColumnAt(p.X);
        double left = ColumnLeft(column), right = left + ColumnWidth(column);
        if (right - p.X <= DividerHitWidth) return column;
        if (p.X - left <= DividerHitWidth && column > 0)
        {
            // The previous visible column's right edge.
            int c = column - 1;
            while (c > 0 && ColumnWidth(c) == 0) c--;
            return c;
        }
        return -1;
    }

    private static bool IsOutsideFillSource(Drag fill) =>
        fill.TargetRow < fill.Row || fill.TargetRow > fill.Bottom || fill.TargetColumn < fill.Column || fill.TargetColumn > fill.Right;

    private bool IsOverFillHandle(Point p) =>
        FillHandleCenter() is { } c && Math.Abs(p.X - c.X) <= FillHandleSize && Math.Abs(p.Y - c.Y) <= FillHandleSize;

    private KeyModifiers CommandModifier =>
        Avalonia.Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_vm is null || e.Source is Visual source && (source == _editor || _editor.IsVisualAncestorOf(source) ||
                                                        _vScroll.IsVisualAncestorOf(source) || _hScroll.IsVisualAncestorOf(source) ||
                                                        source == _vScroll || source == _hScroll))
            return;

        var point = e.GetCurrentPoint(this);
        var p = point.Position;
        var region = RegionAt(p);
        if (region == Region.None) return;

        CommitEdit(refocus: false);
        Focus();
        e.Handled = true;

        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var (top, left, bottom, right) = Selection;

        // On macOS, Control+click is the standard secondary click (for one-button mice and trackpads
        // without "secondary click" turned on), so it opens the same menus as a right-click.
        bool contextClick = point.Properties.IsRightButtonPressed ||
            OperatingSystem.IsMacOS() && point.Properties.IsLeftButtonPressed && e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (contextClick)
        {
            switch (region)
            {
                case Region.ColumnHeader:
                {
                    int column = ColumnAt(p.X);
                    if (!(IsWholeColumns && column >= left && column <= right)) SelectColumns(column, column);
                    ColumnHeaderMenuRequested?.Invoke(column);
                    break;
                }
                case Region.RowHeader:
                {
                    int row = RowAt(p.Y);
                    if (!(IsWholeRows && row >= top && row <= bottom)) SelectRows(row, row);
                    RowHeaderMenuRequested?.Invoke(row);
                    break;
                }
                case Region.Cells:
                {
                    int row = RowAt(p.Y), column = ColumnAt(p.X);
                    if (row < top || row > bottom || column < left || column > right) SelectCell(row, column);
                    CellMenuRequested?.Invoke(row, column);
                    break;
                }
            }
            return;
        }

        if (!point.Properties.IsLeftButtonPressed) return;

        switch (region)
        {
            case Region.Corner:
                SelectAll();
                break;

            case Region.ColumnHeader:
            {
                int divider = DividerAt(p);
                if (divider >= 0)
                {
                    if (e.ClickCount >= 2)
                    {
                        _drag = null;
                        // Like Excel: with several whole columns (or everything) selected, fit them all.
                        if (IsWholeColumns && divider >= left && divider <= right && left != right) AutoFitSelectedColumns();
                        else if (IsAllSelected) AutoFitAllColumns();
                        else AutoFitColumn(divider);
                    }
                    else
                    {
                        _drag = new Drag(DragKind.Resize, 0, divider) { StartX = p.X, StartWidth = ColumnWidth(divider) };
                        e.Pointer.Capture(this);
                    }
                    break;
                }
                int column = ColumnAt(p.X);
                if (_vm.ShowsFilterButton(column) && FilterButtonRect(column).Inflate(1).Contains(p))
                {
                    FilterButtonClicked?.Invoke(column);
                    break;
                }
                if (shift) Select(0, ActiveColumn, RowCount - 1, column);
                else SelectColumns(column, column);
                StartDrag(DragKind.Columns, 0, column, p, e);
                break;
            }

            case Region.RowHeader:
            {
                int row = RowAt(p.Y);
                if (shift) Select(ActiveRow, 0, row, ColumnCount - 1);
                else SelectRows(row, row);
                StartDrag(DragKind.Rows, row, 0, p, e);
                break;
            }

            case Region.Cells:
            {
                if (IsOverFillHandle(p))
                {
                    var mode = e.KeyModifiers.HasFlag(CommandModifier) ? FillMode.Series : FillMode.Copy;
                    var fillSource = FillSource()!.Value;
                    if (e.ClickCount >= 2)
                    {
                        _drag = null;
                        FillDownRequested?.Invoke(fillSource, mode);
                    }
                    else
                    {
                        _drag = new Drag(DragKind.Fill, fillSource.Top, fillSource.Left)
                        {
                            Bottom = fillSource.Bottom, Right = fillSource.Right, StartPoint = p, LastPoint = p,
                        };
                        e.Pointer.Capture(this);
                        _scrollTimer.Start();
                        InvalidateVisual();
                    }
                    break;
                }

                int row = RowAt(p.Y), column = ColumnAt(p.X);
                if (shift)
                {
                    Select(ActiveRow, ActiveColumn, row, column);
                }
                else
                {
                    Select(row, column, row, column);
                    if (e.ClickCount >= 2)
                    {
                        BeginEdit(null);
                        break;
                    }
                }
                StartDrag(DragKind.Cells, row, column, p, e);
                break;
            }
        }
    }

    private void StartDrag(DragKind kind, int row, int column, Point p, PointerPressedEventArgs e)
    {
        _drag = new Drag(kind, row, column) { StartPoint = p, LastPoint = p };
        e.Pointer.Capture(this);
        _scrollTimer.Start();
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);

        if (_drag is null)
        {
            var region = RegionAt(p);
            Cursor = region == Region.ColumnHeader && DividerAt(p) >= 0 ? new Cursor(StandardCursorType.SizeWestEast)
                : region == Region.Cells && IsOverFillHandle(p) ? new Cursor(StandardCursorType.Cross)
                : Cursor.Default;
            return;
        }

        _drag.LastPoint = p;
        UpdateDrag();
    }

    private void UpdateDrag()
    {
        if (_drag is not { } drag) return;
        var area = CellArea;
        var p = drag.LastPoint;
        if (drag.Kind == DragKind.Cells && !drag.HasMoved)
        {
            double dx = p.X - drag.StartPoint.X, dy = p.Y - drag.StartPoint.Y;
            if (dx * dx + dy * dy < CellDragThreshold * CellDragThreshold) return;
            drag.HasMoved = true;
        }
        // Past an edge, use the last cell in view (auto-scroll moves further).
        var clamped = new Point(Math.Clamp(p.X, area.Left + 1, Math.Max(area.Left + 1, area.Right - 1)),
                                Math.Clamp(p.Y, area.Top + 1, Math.Max(area.Top + 1, area.Bottom - 1)));
        int row = RowAt(clamped.Y), column = ColumnAt(clamped.X);

        switch (drag.Kind)
        {
            case DragKind.Resize:
                SetColumnWidth(drag.Column, drag.StartWidth + p.X - drag.StartX);
                break;
            case DragKind.Cells:
                _extentRow = row;
                _extentColumn = column;
                InvalidateVisual();
                break;
            case DragKind.Columns:
                _extentColumn = column;
                InvalidateVisual();
                break;
            case DragKind.Rows:
                _extentRow = row;
                InvalidateVisual();
                break;
            case DragKind.Fill:
                // Excel fills in one direction only: whichever the pointer has moved further out of the source block.
                int outRows = row > drag.Bottom ? row - drag.Bottom : row < drag.Row ? drag.Row - row : 0;
                int outColumns = column > drag.Right ? column - drag.Right : column < drag.Column ? drag.Column - column : 0;
                if (outRows >= outColumns) column = drag.Column;
                else row = drag.Row;
                drag.TargetRow = row;
                drag.TargetColumn = column;
                InvalidateVisual();
                break;
        }
    }

    /// <summary>While dragging past an edge of the cells, scroll one row or column at a time that way.</summary>
    private void AutoScroll()
    {
        if (_drag is not { } drag || drag.Kind == DragKind.Resize) { _scrollTimer.Stop(); return; }
        var area = CellArea;
        var p = drag.LastPoint;
        int dr = p.Y > area.Bottom ? 1 : p.Y < area.Top && drag.Kind != DragKind.Columns ? -1 : 0;
        int dc = p.X > area.Right ? 1 : p.X < area.Left && drag.Kind != DragKind.Rows ? -1 : 0;
        if (drag.Kind == DragKind.Columns) dr = 0;
        if (drag.Kind == DragKind.Rows) dc = 0;
        if (dr == 0 && dc == 0) return;
        ScrollTo(_topRow + dr, _leftColumn + dc);
        UpdateDrag();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_drag is not { } drag) return;
        e.Handled = true;
        var mode = e.KeyModifiers.HasFlag(CommandModifier) ? FillMode.Series : FillMode.Copy;
        EndDrag();
        e.Pointer.Capture(null);

        if (drag.Kind == DragKind.Fill && IsOutsideFillSource(drag))
            FillRequested?.Invoke((drag.Row, drag.Column, drag.Bottom, drag.Right), drag.TargetRow, drag.TargetColumn, mode);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        EndDrag();
    }

    private void EndDrag()
    {
        _drag = null;
        _scrollTimer.Stop();
        InvalidateVisual();
    }

    // ----- Keyboard -----

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || _vm is null || _editing) return;

        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool command = e.KeyModifiers.HasFlag(CommandModifier);
        bool jump = command || e.KeyModifiers.HasFlag(KeyModifiers.Control);

        switch (e.Key)
        {
            case Key.Escape when _drag is not null:
                EndDrag();
                break;
            // Cmd/Ctrl+Arrow jumps to the edge of the data; with Shift it extends the selection there (Excel's
            // Ctrl+Shift+Down). On macOS both Cmd and Ctrl work, as in Excel for Mac.
            case Key.Up: Move(-1, 0, shift, jump); break;
            case Key.Down: Move(1, 0, shift, jump); break;
            case Key.Left: Move(0, -1, shift, jump); break;
            case Key.Right: Move(0, 1, shift, jump); break;
            case Key.PageUp: Move(-_visibleRows, 0, shift, false); break;
            case Key.PageDown: Move(_visibleRows, 0, shift, false); break;
            case Key.Tab: Move(0, shift ? -1 : 1, false, false); break;
            case Key.Enter when !command: Move(shift ? -1 : 1, 0, false, false); break;
            case Key.Home when command: MoveTo(0, 0, shift); break;
            case Key.Home: MoveTo(shift ? _extentRow : ActiveRow, 0, shift); break;
            case Key.End when command: MoveTo(Math.Max(0, _vm.TotalRowCount - 1), Math.Max(0, _vm.Columns.Count - 1), shift); break;
            case Key.Space when shift && command: SelectAll(); break;
            case Key.Space when shift: SelectRows(ActiveRow, ActiveRow); break;
            case Key.Space when e.KeyModifiers.HasFlag(KeyModifiers.Control): SelectColumns(ActiveColumn, ActiveColumn); break;
            case Key.F2: BeginEdit(null); break;
            case Key.A when command: SelectAll(); break;
            default: return;
        }
        e.Handled = true;
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (_editing || e.Handled || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
        BeginEdit(e.Text);
        e.Handled = true;
    }

    /// <summary>Moves the active cell (or, with <paramref name="extend"/>, the selection's far corner).</summary>
    private void Move(int dRow, int dColumn, bool extend, bool jump)
    {
        int row = extend ? _extentRow : ActiveRow, column = extend ? _extentColumn : ActiveColumn;
        if (jump)
        {
            if (dRow != 0) row = JumpRow(row, column, Math.Sign(dRow));
            if (dColumn != 0) column = JumpColumn(row, column, Math.Sign(dColumn));
        }
        else
        {
            row += dRow;
            if (dColumn != 0)
            {
                int c = column + dColumn;
                while (c > 0 && c < ColumnCount - 1 && ColumnWidth(c) == 0) c += dColumn;
                column = c;
            }
        }
        MoveTo(row, column, extend);
    }

    private void MoveTo(int row, int column, bool extend)
    {
        row = Math.Clamp(row, 0, RowCount - 1);
        column = Math.Clamp(column, 0, ColumnCount - 1);
        if (extend) Select(ActiveRow, ActiveColumn, row, column);
        else Select(row, column, row, column);
        ScrollIntoView(row, column);
    }

    private bool HasValue(int row, int column) => _vm!.GetCell(row, column).Length > 0;

    /// <summary>Ctrl+Up/Down: to the edge of the block of data, or the next data, or the end of the sheet (like Excel).</summary>
    private int JumpRow(int row, int column, int dir)
    {
        int last = RowCount - 1, dataEnd = _vm!.TotalRowCount;
        if (dir > 0 && row >= dataEnd - 1) return last;
        if (_vm.IsLargeFile) return dir > 0 ? Math.Max(0, dataEnd - 1) : 0;
        if (dir < 0 && row > dataEnd) row = dataEnd; // nothing but empty rows above, down to the data
        bool here = HasValue(row, column), next = row + dir >= 0 && row + dir <= last && HasValue(row + dir, column);
        if (here && next)
        {
            while (row + dir >= 0 && row + dir <= last && HasValue(row + dir, column)) row += dir;
            return row;
        }
        row += dir;
        while (row >= 0 && row < dataEnd && !HasValue(row, column)) row += dir;
        return row < 0 ? 0 : row >= dataEnd ? (dir > 0 ? last : Math.Max(0, row)) : row;
    }

    private int JumpColumn(int row, int column, int dir)
    {
        int last = ColumnCount - 1, dataEnd = _vm!.Columns.Count;
        if (row >= _vm.TotalRowCount) return dir > 0 ? last : 0;
        if (dir > 0 && column >= dataEnd - 1) return last;
        if (_vm.IsLargeFile) return dir > 0 ? Math.Max(0, dataEnd - 1) : 0;
        if (dir < 0 && column > dataEnd) column = dataEnd;
        bool here = HasValue(row, column), next = column + dir >= 0 && column + dir <= last && HasValue(row, column + dir);
        if (here && next)
        {
            while (column + dir >= 0 && column + dir <= last && HasValue(row, column + dir)) column += dir;
            return column;
        }
        column += dir;
        while (column >= 0 && column < dataEnd && !HasValue(row, column)) column += dir;
        return column < 0 ? 0 : column >= dataEnd ? (dir > 0 ? last : Math.Max(0, column)) : column;
    }

    // ----- In-cell editing -----

    public bool IsEditing => _editing;

    /// <summary>
    /// Starts editing the active cell. With <paramref name="typed"/> text (typing on a cell) the cell's
    /// content is replaced, as in Excel; otherwise (F2, double-click) it is edited as it is.
    /// </summary>
    public void BeginEdit(string? typed)
    {
        if (ComparisonMode || _vm is null || !_vm.IsEditable || _editing) return;
        _editRow = ActiveRow;
        _editColumn = ActiveColumn;
        _extentRow = _editRow;
        _extentColumn = _editColumn;
        ScrollIntoView(_editRow, _editColumn);

        _editing = true;
        _typedEdit = typed is not null;
        var text = typed ?? _vm.GetCell(_editRow, _editColumn);
        _editor.Text = text;
        _editor.IsVisible = true;
        InvalidateArrange();
        InvalidateVisual();
        _editor.Focus();
        _editor.CaretIndex = text.Length;
        EditStarted?.Invoke(_editor);
    }

    /// <summary>Stores the editor's text in the cell and closes the editor.</summary>
    public void CommitEdit(bool refocus)
    {
        if (!_editing || _vm is null) return;
        var text = _editor.Text ?? string.Empty;
        int row = _editRow, column = _editColumn;
        EndEdit(refocus);
        if (text != _vm.GetCell(row, column))
            _vm.SetCell(row, column, text);
    }

    public void CancelEdit(bool refocus)
    {
        if (_editing) EndEdit(refocus);
    }

    private void EndEdit(bool refocus)
    {
        _editing = false;
        bool hadFocus = _editor.IsKeyboardFocusWithin;
        _editor.IsVisible = false;
        EditEnded?.Invoke();
        InvalidateArrange();
        InvalidateVisual();
        if (refocus || hadFocus) Focus();
    }

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        switch (e.Key)
        {
            case Key.Enter:
                CommitEdit(refocus: true);
                Move(shift ? -1 : 1, 0, false, false);
                break;
            case Key.Tab:
                CommitEdit(refocus: true);
                Move(0, shift ? -1 : 1, false, false);
                break;
            case Key.Escape:
                CancelEdit(refocus: true);
                break;
            // Typing over a cell (not F2): the arrow keys finish the edit and move, like Excel's Enter mode.
            case Key.Up or Key.Down when _typedEdit:
                CommitEdit(refocus: true);
                Move(e.Key == Key.Up ? -1 : 1, 0, false, false);
                break;
            default:
                return;
        }
        e.Handled = true;
    }
}
