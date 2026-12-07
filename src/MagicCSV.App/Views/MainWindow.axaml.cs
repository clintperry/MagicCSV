using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MagicCSV.App.Services;
using MagicCSV.App.ViewModels;
using MagicCSV.Core;

namespace MagicCSV.App.Views;

/// <summary>
/// Hosts the spreadsheet grid. Everything that depends on DataGrid internals
/// (dynamic columns, type-to-edit, clipboard, fill handle, column auto-fit, header
/// filter dropdowns) lives here; document logic lives in <see cref="MainViewModel"/>.
/// </summary>
public partial class MainWindow : Window
{
    /// <summary>Distance from a header's edge, in pixels, that counts as the column divider (matches DataGrid's resize zone).</summary>
    private const double DividerHitWidth = 5;
    private const double DefaultColumnWidth = 120;

    private MainViewModel? _vm;
    private readonly FormulaAssist _formulaAssist;
    private bool _isEditing;
    private string? _pendingText;

    private FillDrag? _fillDrag;
    private readonly DispatcherTimer _autoScrollTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };

    /// <summary>State of an in-progress fill-handle drag (grid row/column coordinates).</summary>
    private sealed class FillDrag(int row, int column)
    {
        public int Row { get; } = row;
        public int Column { get; } = column;
        public int TargetRow { get; set; } = row;
        public int TargetColumn { get; set; } = column;
        public Point LastPoint { get; set; }
    }

    public MainWindow()
    {
        InitializeComponent();
        _formulaAssist = new FormulaAssist(FormulaPopup);

        Grid.LoadingRow += (_, e) =>
            e.Row.Bind(DataGridRow.HeaderProperty, new Binding(nameof(RowViewModel.RowNumber)));
        Grid.CurrentCellChanged += (_, _) =>
        {
            if (_vm is not null)
                _vm.CurrentColumnIndex = Grid.CurrentColumn?.DisplayIndex ?? -1;
            UpdateFillHandle();
        };
        Grid.BeginningEdit += (_, e) => { if (!e.Cancel) { _isEditing = true; _vm?.BeginCellEdit(); } UpdateFillHandle(); };
        Grid.CellEditEnded += (_, _) => { _isEditing = false; _formulaAssist.Detach(); _vm?.EndCellEdit(); UpdateFillHandle(); };
        Grid.PreparingCellForEdit += OnPreparingCellForEdit;
        Grid.LayoutUpdated += (_, _) => UpdateFillHandle();
        Grid.SelectionChanged += (_, _) => UpdateFillHandle();

        // Tunnel so we see keys and clicks before the grid's own handlers.
        Grid.AddHandler(KeyDownEvent, OnGridKeyDown, RoutingStrategies.Tunnel);
        Grid.AddHandler(TextInputEvent, OnGridTextInput, RoutingStrategies.Tunnel);
        // On the window rather than the grid: the grid's top-left corner isn't hit-testable,
        // so clicks there never reach the grid itself.
        AddHandler(PointerPressedEvent, OnGridPointerPressed, RoutingStrategies.Tunnel);

        FormulaBar.GotFocus += (_, _) => _formulaAssist.Attach(FormulaBar);
        FormulaBar.KeyDown += OnFormulaBarKeyDown;
        FormulaBar.LostFocus += (_, _) => CommitFormulaBar(refocusGrid: false);

        FillHandle.PointerPressed += OnFillHandlePressed;
        FillHandle.PointerMoved += OnFillHandleMoved;
        FillHandle.PointerReleased += OnFillHandleReleased;
        FillHandle.PointerCaptureLost += (_, _) => EndFillDrag();
        _autoScrollTimer.Tick += (_, _) => AutoScrollFill();

        ApplyDisplaySettings();
        DisplaySettings.Changed += (_, _) => ApplyDisplaySettings();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        RegisterShortcuts();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_vm is not null)
        {
            _vm.ColumnsReset -= OnColumnsReset;
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
            _vm.ViewChanged -= OnViewChanged;
        }

        _vm = DataContext as MainViewModel;

        if (_vm is not null)
        {
            _vm.ColumnsReset += OnColumnsReset;
            _vm.PropertyChanged += OnViewModelPropertyChanged;
            FormulaBar.Text = _vm.CurrentCellText;
            _vm.ViewChanged += OnViewChanged;
            RebuildColumns();
        }
    }

    private KeyModifiers CommandModifier =>
        Avalonia.Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;

    private void RegisterShortcuts()
    {
        if (_vm is null) return;
        var cmd = CommandModifier;

        void Bind(MenuItem item, System.Windows.Input.ICommand command, Key key, KeyModifiers extra = KeyModifiers.None)
        {
            var gesture = new KeyGesture(key, cmd | extra);
            item.InputGesture = gesture;
            KeyBindings.Add(new KeyBinding { Gesture = gesture, Command = command });
        }

        Bind(NewMenuItem, _vm.NewCommand, Key.N);
        Bind(OpenMenuItem, _vm.OpenCommand, Key.O);
        Bind(SaveMenuItem, _vm.SaveCommand, Key.S);
        Bind(SaveAsMenuItem, _vm.SaveAsCommand, Key.S, KeyModifiers.Shift);
        Bind(InsertRowBelowMenuItem, _vm.InsertRowBelowCommand, Key.Enter, KeyModifiers.Shift);
        Bind(UndoMenuItem, _vm.UndoCommand, Key.Z);
        Bind(RedoMenuItem, _vm.RedoCommand, Key.Y);
        // Ctrl+Shift+Z also redoes (the macOS / many-apps convention).
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.Z, cmd | KeyModifiers.Shift), Command = _vm.RedoCommand });
    }

    // ----- Display font -----

    private void ApplyDisplaySettings()
    {
        var settings = DisplaySettings.Current;
        Grid.RowHeight = settings.RowHeight;
        Grid.ColumnHeaderHeight = settings.RowHeight + 4;
        Grid.RowHeaderWidth = Math.Max(40, Math.Ceiling(MeasureText("000000")) + 12);
    }

    private async void OnFontClick(object? sender, RoutedEventArgs e)
    {
        var result = await new FontDialog(DisplaySettings.Current).ShowDialog<AppSettings?>(this);
        if (result is not null)
        {
            DisplaySettings.Apply(result);
            if (_vm is not null) _vm.StatusText = $"Font set to {result.FontFamily} {result.FontSize:0.#}";
        }
    }

    // ----- Columns -----

    private void OnColumnsReset(object? sender, EventArgs e) => RebuildColumns();

    private void RebuildColumns()
    {
        if (_vm is null) return;

        int current = Grid.CurrentColumn?.DisplayIndex ?? 0;
        var oldWidths = Grid.Columns.Select(c => c.Width).ToList();
        var oldVisible = Grid.Columns.Select(c => c.IsVisible).ToList();
        bool sameShape = oldWidths.Count == _vm.Columns.Count;
        Grid.Columns.Clear();

        for (int i = 0; i < _vm.Columns.Count; i++)
        {
            var header = new ColumnHeaderView(i, _vm.Columns[i]);
            int column = i;
            header.DropDownButton.Click += (_, _) => ShowColumnMenu(column, header.DropDownButton);

            Grid.Columns.Add(new FormulaTextColumn
            {
                Header = header,
                // Editing uses the cell as typed (the formula); the cell shows its result.
                Binding = new ReflectionBinding($"[{i}]") { Mode = BindingMode.TwoWay },
                DisplayBinding = new ReflectionBinding($"Display[{i}]") { Mode = BindingMode.OneWay },
                Width = sameShape ? oldWidths[i] : new DataGridLength(DefaultColumnWidth),
                IsVisible = !sameShape || oldVisible[i],
            });
        }
        UpdateHeaderStates();

        // Keep the cursor in roughly the same column (only possible when a row is current).
        if (Grid.Columns.Count > 0 && Grid.SelectedIndex >= 0)
            Grid.CurrentColumn = Grid.Columns[Math.Clamp(current, 0, Grid.Columns.Count - 1)];
    }

    private void OnViewChanged(object? sender, EventArgs e) => UpdateHeaderStates();

    private void UpdateHeaderStates()
    {
        if (_vm is null) return;
        foreach (var column in Grid.Columns)
            if (column.Header is ColumnHeaderView view)
                view.SetState(_vm.ViewState.IsFiltered(view.ColumnIndex), _vm.ViewState.SortDirectionOf(view.ColumnIndex));
    }

    /// <summary>Opens the Excel style sort/filter dropdown for a column.</summary>
    private void ShowColumnMenu(int column, Control anchor)
    {
        if (_vm is null || column >= _vm.Columns.Count) return;

        var info = _vm.GetFilterValues(column);
        var panel = new ColumnFilterPanel(_vm.Columns[column], info.Values, info.Allowed, _vm.ViewState.SortDirectionOf(column),
            info.Filter, info.IsNumeric);
        var flyout = new Flyout { Content = panel, Placement = PlacementMode.BottomEdgeAlignedLeft };

        panel.Closed += (_, _) => flyout.Hide();
        panel.SortRequested += direction => _vm.SortBy(column, direction);
        panel.ConditionFilterRequested += choice => Dispatcher.UIThread.Post(() => ShowConditionFilter(column, choice, info));
        panel.FilterRequested += selected => _vm.SetFilter(column, selected);
        flyout.Opened += (_, _) => panel.FocusSearch();
        flyout.ShowAt(anchor);
    }

    /// <summary>Handles a pick from the Text Filters / Number Filters submenu, opening the matching dialog.</summary>
    private async void ShowConditionFilter(int column, FilterMenuChoice choice, MainViewModel.ColumnFilterInfo info)
    {
        if (_vm is null || column >= _vm.Columns.Count) return;

        ColumnFilter? filter;
        switch (choice)
        {
            case FilterMenuChoice.AboveAverage:
                filter = new AverageFilter(Above: true);
                break;
            case FilterMenuChoice.BelowAverage:
                filter = new AverageFilter(Above: false);
                break;
            case FilterMenuChoice.Top10:
                filter = await new Top10Dialog().ShowDialog<TopFilter?>(this);
                break;
            default:
                var preset = choice switch
                {
                    FilterMenuChoice.Between => ConditionFilter.Between("", ""),
                    FilterMenuChoice.Custom when info.Filter is ConditionFilter existing => existing,
                    FilterMenuChoice.Custom => new ConditionFilter(new FilterCondition(FilterOperator.Equals, "")),
                    _ => new ConditionFilter(new FilterCondition(choice switch
                    {
                        FilterMenuChoice.DoesNotEqual => FilterOperator.DoesNotEqual,
                        FilterMenuChoice.BeginsWith => FilterOperator.BeginsWith,
                        FilterMenuChoice.EndsWith => FilterOperator.EndsWith,
                        FilterMenuChoice.Contains => FilterOperator.Contains,
                        FilterMenuChoice.DoesNotContain => FilterOperator.DoesNotContain,
                        FilterMenuChoice.GreaterThan => FilterOperator.GreaterThan,
                        FilterMenuChoice.GreaterThanOrEqual => FilterOperator.GreaterThanOrEqual,
                        FilterMenuChoice.LessThan => FilterOperator.LessThan,
                        FilterMenuChoice.LessThanOrEqual => FilterOperator.LessThanOrEqual,
                        _ => FilterOperator.Equals,
                    }, "")),
                };
                filter = await new CustomFilterDialog(_vm.Columns[column], info.Values, preset).ShowDialog<ConditionFilter?>(this);
                break;
        }

        if (filter is not null)
            _vm.SetFilter(column, filter);
    }

    // ----- Auto-fit -----

    /// <summary>True when every row (and so every cell) is selected, e.g. after clicking the corner or Ctrl+A.</summary>
    private bool AllSelected => _vm is { Rows.Count: > 0 } && Grid.SelectedItems.Count == _vm.Rows.Count;

    /// <summary>
    /// Handles clicks on the grid's chrome before the grid does:
    /// clicking the top-left corner selects all cells; double-clicking a column header divider
    /// auto-fits that column (or every column when all cells are selected), like Excel;
    /// right-clicking a column or row header opens its context menu.
    /// </summary>
    private void OnGridPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null) return;
        var point = e.GetCurrentPoint(Grid);
        var inGrid = point.Position;
        var source = e.Source as Visual;

        if (point.Properties.IsRightButtonPressed)
        {
            if (source?.FindAncestorOfType<DataGridColumnHeader>(includeSelf: true) is { Content: ColumnHeaderView view } columnHeader)
            {
                ShowColumnHeaderMenu(view.ColumnIndex, columnHeader);
                e.Handled = true;
            }
            else if (source?.FindAncestorOfType<DataGridRowHeader>(includeSelf: true) is { } rowHeader &&
                     rowHeader.FindAncestorOfType<DataGridRow>() is { } row)
            {
                ShowRowHeaderMenu(row.Index, rowHeader);
                e.Handled = true;
            }
            return;
        }

        if (!point.Properties.IsLeftButtonPressed)
            return;

        if (inGrid.X >= 0 && inGrid.Y >= 0 && inGrid.X < Grid.RowHeaderWidth && inGrid.Y < Grid.ColumnHeaderHeight)
        {
            SelectAllCells();
            e.Handled = true;
            return;
        }

        if (e.ClickCount != 2)
            return;

        var header = source?.FindAncestorOfType<DataGridColumnHeader>(includeSelf: true);
        if (header is null)
            return;

        var pos = e.GetPosition(header);
        int? column = null;
        if (header.Content is ColumnHeaderView headerView)
        {
            if (pos.X >= header.Bounds.Width - DividerHitWidth) column = headerView.ColumnIndex;
            else if (pos.X <= DividerHitWidth && headerView.ColumnIndex > 0) column = headerView.ColumnIndex - 1;
        }
        else if (pos.X <= DividerHitWidth && Grid.Columns.Count > 0)
        {
            column = Grid.Columns.Count - 1; // left edge of the filler header = right edge of the last column
        }

        if (column is int c)
        {
            if (AllSelected) AutoFitAllColumns();
            else AutoFitColumn(c);
            e.Handled = true;
        }
    }

    private void SelectAllCells()
    {
        if (_vm is null || _vm.Rows.Count == 0) return;
        if (Grid.CurrentColumn is null && Grid.Columns.Count > 0)
        {
            Grid.SelectedIndex = 0;
            Grid.CurrentColumn = Grid.Columns[0];
        }
        Grid.SelectAll();
        Grid.Focus();
        _vm.StatusText = $"Selected all {_vm.Rows.Count} × {_vm.Columns.Count} cells";
    }

    /// <summary>Grid rows that are selected, in display order.</summary>
    private List<int> SelectedViewRows()
    {
        if (_vm is null) return [];
        if (AllSelected) return [.. _vm.AllViewRows];
        var positions = new Dictionary<RowViewModel, int>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < _vm.Rows.Count; i++) positions[_vm.Rows[i]] = i;
        return Grid.SelectedItems.OfType<RowViewModel>()
            .Select(r => positions.TryGetValue(r, out var i) ? i : -1)
            .Where(i => i >= 0).Order().ToList();
    }

    // ----- Header context menus -----

    private static MenuItem Item(string header, Action action, bool enabled = true, string? gesture = null)
    {
        var item = new MenuItem { Header = header, IsEnabled = enabled };
        if (gesture is not null) item.InputGesture = KeyGesture.Parse(gesture);
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>Right-click on a column header: the column options Excel offers that make sense for CSV.</summary>
    private void ShowColumnHeaderMenu(int column, Control anchor)
    {
        if (_vm is not { } vm || column >= vm.Columns.Count) return;
        string name = vm.Columns[column];
        var all = vm.AllViewRows;
        bool anyHidden = Grid.Columns.Any(c => !c.IsVisible);

        var menu = new ContextMenu
        {
            Items =
            {
                Item("Cu_t", async () =>
                {
                    if (Clipboard is not { } clip) return;
                    await clip.SetTextAsync(vm.CopyText(all, [column]));
                    vm.ClearCells(all, [column]);
                }, gesture: "Ctrl+X"),
                Item("_Copy", async () =>
                {
                    if (Clipboard is { } clip) await clip.SetTextAsync(vm.CopyText(all, [column]));
                    vm.StatusText = $"Copied column {name}";
                }, gesture: "Ctrl+C"),
                Item("_Paste", async () =>
                {
                    if (Clipboard is { } clip && await clip.TryGetTextAsync() is { } text)
                        vm.PasteBlock(0, column, text);
                }, gesture: "Ctrl+V"),
                new Separator(),
                Item("Insert Column _Left", () => vm.InsertColumnAt(column)),
                Item("Insert Column _Right", () => vm.InsertColumnAt(column + 1)),
                Item("_Delete Column", () => vm.DeleteColumnAt(column), enabled: vm.Columns.Count > 1),
                Item("Clear Co_ntents", () => vm.ClearCells(all, [column])),
                new Separator(),
                Item("_Sort A to Z", () => vm.SortBy(column, SortDirection.Ascending)),
                Item("S_ort Z to A", () => vm.SortBy(column, SortDirection.Descending)),
                Item("_Filter…", () =>
                {
                    if (Grid.Columns[column].Header is ColumnHeaderView view) ShowColumnMenu(column, view.DropDownButton);
                }),
                new Separator(),
                Item("Re_name Header…", async () =>
                {
                    var result = await new InputDialog("Rename Header", $"New name for column \"{name}\":", name).ShowDialog<string?>(this);
                    if (result is not null) vm.RenameColumn(column, result);
                }),
                Item("Column _Width…", async () =>
                {
                    var current = Math.Round(Grid.Columns[column].ActualWidth).ToString(CultureInfo.CurrentCulture);
                    var result = await new InputDialog("Column Width", "Column width in pixels (20 to 1000):", current,
                        t => double.TryParse(t, NumberStyles.Float, CultureInfo.CurrentCulture, out var w) && w is >= 20 and <= 1000 ? null : "Enter a number from 20 to 1000.")
                        .ShowDialog<string?>(this);
                    if (result is not null)
                        Grid.Columns[column].Width = new DataGridLength(double.Parse(result, NumberStyles.Float, CultureInfo.CurrentCulture));
                }),
                Item("_AutoFit Column Width", () => AutoFitColumn(column)),
                new Separator(),
                Item("_Hide", () =>
                {
                    if (Grid.Columns.Count(c => c.IsVisible) <= 1) return;
                    Grid.Columns[column].IsVisible = false;
                    vm.StatusText = $"Hid column {name}. Right-click a header and choose Unhide to show it again.";
                }, enabled: Grid.Columns.Count(c => c.IsVisible) > 1),
                Item("_Unhide Columns", () =>
                {
                    foreach (var c in Grid.Columns) c.IsVisible = true;
                }, enabled: anyHidden),
            },
        };
        menu.Open(anchor);
    }

    /// <summary>Right-click on a row header: Excel's row options. Acts on all selected rows when the clicked row is one of them.</summary>
    private void ShowRowHeaderMenu(int row, Control anchor)
    {
        if (_vm is not { } vm || row < 0 || row >= vm.Rows.Count) return;

        var rows = SelectedViewRows();
        if (!rows.Contains(row))
        {
            Grid.SelectedIndex = row;
            if (Grid.CurrentColumn is null && Grid.Columns.Count > 0) Grid.CurrentColumn = Grid.Columns[0];
            rows = [row];
        }
        int count = rows.Count;
        string plural = count == 1 ? "Row" : $"{count} Rows";

        var menu = new ContextMenu
        {
            Items =
            {
                Item("Cu_t", async () =>
                {
                    if (Clipboard is not { } clip) return;
                    await clip.SetTextAsync(vm.CopyText(rows, vm.AllColumns));
                    vm.ClearCells(rows, vm.AllColumns);
                }, gesture: "Ctrl+X"),
                Item("_Copy", async () =>
                {
                    if (Clipboard is { } clip) await clip.SetTextAsync(vm.CopyText(rows, vm.AllColumns));
                    vm.StatusText = count == 1 ? "Copied row" : $"Copied {count} rows";
                }, gesture: "Ctrl+C"),
                Item("_Paste", async () =>
                {
                    if (Clipboard is { } clip && await clip.TryGetTextAsync() is { } text)
                        vm.PasteBlock(rows[0], 0, text);
                }, gesture: "Ctrl+V"),
                new Separator(),
                Item($"Insert {plural} _Above", () => vm.InsertRows(rows[0], count, below: false)),
                Item($"Insert {plural} _Below", () => vm.InsertRows(rows[^1] + 1, count, below: true)),
                Item($"_Delete {plural}", () => vm.DeleteRows(rows)),
                Item("Clear Co_ntents", () => vm.ClearCells(rows, vm.AllColumns)),
            },
        };
        menu.Open(anchor);
    }

    private void OnAutoFitColumnClick(object? sender, RoutedEventArgs e) =>
        AutoFitColumn(Math.Max(Grid.CurrentColumn?.DisplayIndex ?? 0, 0));

    private void OnAutoFitAllClick(object? sender, RoutedEventArgs e) => AutoFitAllColumns();

    private void AutoFitAllColumns()
    {
        for (int i = 0; i < Grid.Columns.Count; i++)
            AutoFitColumn(i, report: false);
        if (_vm is not null) _vm.StatusText = "Auto-fit all columns";
    }

    /// <summary>Sizes a column to its widest value (header included) in the rows currently shown.</summary>
    private void AutoFitColumn(int index, bool report = true)
    {
        if (_vm is null || index < 0 || index >= Grid.Columns.Count) return;
        var column = Grid.Columns[index];

        double width = 0;
        if (column.Header is ColumnHeaderView header)
            width = MeasureText(header.Text) + header.ChromeWidth + 12;

        // Cell text has 6px margins on each side (App.axaml) plus a gridline.
        const double cellChrome = 6 + 6 + 3;
        foreach (var value in AutoFitCandidates(index))
            width = Math.Max(width, MeasureText(value) + cellChrome);

        column.Width = new DataGridLength(Math.Clamp(Math.Ceiling(width), 30, 1000));
        if (report) _vm.StatusText = $"Auto-fit {_vm.Columns[index]}";
    }

    /// <summary>Every value for normal sized tables; for big ones, the longest few hundred (by characters).</summary>
    private IEnumerable<string> AutoFitCandidates(int column)
    {
        var values = _vm!.Rows.Select(r => r.Display[column]);
        return _vm.Rows.Count <= 5000
            ? values
            : values.OrderByDescending(v => v.Length).Take(300);
    }

    private static double MeasureText(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            DisplaySettings.Typeface, DisplaySettings.Current.FontSize, null);
        return formatted.WidthIncludingTrailingWhitespace;
    }

    // ----- Fill handle -----

    private (int Row, int Column) CurrentCell =>
        (Grid.SelectedIndex, Grid.CurrentColumn?.DisplayIndex ?? -1);

    /// <summary>Bounds of a realized cell in overlay coordinates.</summary>
    private Rect? CellRect(int row, int column)
    {
        if (_vm is null || row < 0 || row >= _vm.Rows.Count || column < 0 || column >= Grid.Columns.Count)
            return null;
        var content = Grid.Columns[column].GetCellContent(_vm.Rows[row]);
        var cell = content?.FindAncestorOfType<DataGridCell>(includeSelf: true);
        if (cell is null || !cell.IsEffectivelyVisible)
            return null;
        var topLeft = cell.TranslatePoint(default, Overlay);
        return topLeft is { } p ? new Rect(p, cell.Bounds.Size) : null;
    }

    /// <summary>The area that shows cells (below the headers, left of the scrollbar) in overlay coordinates.</summary>
    private Rect? RowsArea()
    {
        var presenter = Grid.GetVisualDescendants().OfType<DataGridRowsPresenter>().FirstOrDefault();
        if (presenter is null) return null;
        var topLeft = presenter.TranslatePoint(default, Overlay);
        if (topLeft is not { } p) return null;
        // Exclude the row headers so the handle never floats over them.
        double left = p.X + Grid.RowHeaderWidth;
        return new Rect(left, p.Y, Math.Max(0, presenter.Bounds.Width - Grid.RowHeaderWidth), presenter.Bounds.Height);
    }

    private void UpdateFillHandle()
    {
        var (row, column) = CurrentCell;
        Rect? rect = _isEditing || Grid.SelectedItems.Count > 1 ? null : CellRect(row, column);
        var area = RowsArea();
        var corner = rect?.BottomRight;

        bool show = corner is { } c && area is { } a &&
                    c.X > a.Left + 2 && c.X <= a.Right + 1 && c.Y > a.Top + 2 && c.Y <= a.Bottom + 1;

        if (show)
        {
            double left = corner!.Value.X - FillHandle.Width / 2 - 1, top = corner.Value.Y - FillHandle.Height / 2 - 1;
            if (Canvas.GetLeft(FillHandle) != left) Canvas.SetLeft(FillHandle, left);
            if (Canvas.GetTop(FillHandle) != top) Canvas.SetTop(FillHandle, top);
        }
        // Keep the handle while dragging even if its cell scrolls away, so pointer capture survives.
        if (FillHandle.IsVisible != (show || _fillDrag is not null))
            FillHandle.IsVisible = show || _fillDrag is not null;
    }

    private void OnFillHandlePressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null || !e.GetCurrentPoint(FillHandle).Properties.IsLeftButtonPressed) return;
        e.Handled = true;

        var (row, column) = CurrentCell;
        if (row < 0 || column < 0) return;

        if (e.ClickCount >= 2)
        {
            EndFillDrag();
            var mode = e.KeyModifiers.HasFlag(CommandModifier) ? FillMode.Copy : FillMode.Series;
            _vm.FillDown(row, column, mode);
            return;
        }

        _fillDrag = new FillDrag(row, column) { LastPoint = e.GetPosition(Grid) };
        e.Pointer.Capture(FillHandle);
        _autoScrollTimer.Start();
    }

    private void OnFillHandleMoved(object? sender, PointerEventArgs e)
    {
        if (_fillDrag is null) return;
        _fillDrag.LastPoint = e.GetPosition(Grid);
        UpdateFillTarget();
    }

    private void OnFillHandleReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_fillDrag is not { } drag) return;
        e.Handled = true;
        var mode = e.KeyModifiers.HasFlag(CommandModifier) ? FillMode.Copy : FillMode.Series;
        EndFillDrag();
        e.Pointer.Capture(null);

        if (_vm is not null && (drag.TargetRow != drag.Row || drag.TargetColumn != drag.Column))
            _vm.FillRange(drag.Row, drag.Column, drag.TargetRow, drag.TargetColumn, mode);
    }

    private void EndFillDrag()
    {
        _fillDrag = null;
        _autoScrollTimer.Stop();
        FillPreview.IsVisible = false;
        UpdateFillHandle();
    }

    /// <summary>Works out which cell the pointer is over (locked to the source row or column) and draws the preview.</summary>
    private void UpdateFillTarget()
    {
        if (_fillDrag is not { } drag || _vm is null) return;
        if (RowsArea() is not { } area) return;

        // Clamp into the cell area so dragging past an edge targets the last visible cell.
        var gridToOverlay = Grid.TranslatePoint(default, Overlay) ?? default;
        var p = drag.LastPoint + gridToOverlay;
        p = new Point(Math.Clamp(p.X, area.Left + 1, area.Right - 2), Math.Clamp(p.Y, area.Top + 1, area.Bottom - 2));

        if (Grid.InputHitTest(p - gridToOverlay) is Control hit)
        {
            var rowControl = hit.FindAncestorOfType<DataGridRow>(includeSelf: true);
            var column = DataGridColumn.GetColumnContainingElement(hit);
            int targetRow = rowControl?.Index ?? drag.TargetRow;
            int targetColumn = column is null ? drag.TargetColumn : Grid.Columns.IndexOf(column);
            if (targetColumn < 0) targetColumn = Grid.Columns.Count - 1; // filler column

            // Excel fills in one direction only: whichever the pointer has moved further in.
            if (Math.Abs(targetRow - drag.Row) >= Math.Abs(targetColumn - drag.Column))
                targetColumn = drag.Column;
            else
                targetRow = drag.Row;

            drag.TargetRow = Math.Clamp(targetRow, 0, _vm.Rows.Count - 1);
            drag.TargetColumn = Math.Clamp(targetColumn, 0, Grid.Columns.Count - 1);
        }

        DrawFillPreview(drag, area);
    }

    private void DrawFillPreview(FillDrag drag, Rect area)
    {
        if (drag.TargetRow == drag.Row && drag.TargetColumn == drag.Column)
        {
            FillPreview.IsVisible = false;
            return;
        }

        var source = CellRect(drag.Row, drag.Column);
        var target = CellRect(drag.TargetRow, drag.TargetColumn);
        if (target is null)
        {
            FillPreview.IsVisible = false;
            return;
        }

        // The source cell may have scrolled out of view; extend the preview to the edge it went past.
        var t = target.Value;
        Rect s = source ?? (drag.TargetRow > drag.Row ? new Rect(t.X, area.Top, t.Width, 0)
                         : drag.TargetRow < drag.Row ? new Rect(t.X, area.Bottom, t.Width, 0)
                         : drag.TargetColumn > drag.Column ? new Rect(area.Left, t.Y, 0, t.Height)
                         : new Rect(area.Right, t.Y, 0, t.Height));
        var union = s.Union(t).Intersect(area);

        Canvas.SetLeft(FillPreview, union.X);
        Canvas.SetTop(FillPreview, union.Y);
        FillPreview.Width = Math.Max(0, union.Width - 1);
        FillPreview.Height = Math.Max(0, union.Height - 1);
        FillPreview.IsVisible = true;
    }

    /// <summary>While dragging past the edge of the grid, scroll one cell at a time in that direction.</summary>
    private void AutoScrollFill()
    {
        if (_fillDrag is not { } drag || _vm is null || RowsArea() is not { } area) return;

        var gridToOverlay = Grid.TranslatePoint(default, Overlay) ?? default;
        var p = drag.LastPoint + gridToOverlay;
        int row = drag.TargetRow, column = drag.TargetColumn;

        if (p.Y > area.Bottom) row = Math.Min(row + 1, _vm.Rows.Count - 1);
        else if (p.Y < area.Top) row = Math.Max(row - 1, 0);
        else if (p.X > area.Right) column = Math.Min(column + 1, Grid.Columns.Count - 1);
        else if (p.X < area.Left) column = Math.Max(column - 1, 0);
        else return;

        if (row != drag.TargetRow || column != drag.TargetColumn)
        {
            Grid.ScrollIntoView(_vm.Rows[row], Grid.Columns[column]);
            Dispatcher.UIThread.Post(UpdateFillTarget, DispatcherPriority.Background);
        }
    }

    // ----- Text to columns -----

    private async void OnTextToColumnsClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || _vm.Columns.Count == 0) return;
        int column = Math.Max(Grid.CurrentColumn?.DisplayIndex ?? 0, 0);

        var dialog = new TextToColumnsDialog(_vm.Columns[column], _vm.SampleColumn(column, 25));
        var request = await dialog.ShowDialog<TextToColumnsRequest?>(this);
        if (request is not null)
            _vm.ApplyTextToColumns(column, request.Options, request.SplitHeader);
    }

    // ----- Keyboard -----

    private async void OnGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null || _isEditing) return;

        if (e.Key == Key.Escape && _fillDrag is not null)
        {
            EndFillDrag();
            e.Handled = true;
            return;
        }

        var (row, col) = CurrentCell;
        if (row < 0 || col < 0) return;

        bool command = e.KeyModifiers.HasFlag(CommandModifier);

        // With several rows selected (e.g. Select All), copy/cut/delete act on all their cells.
        if (Grid.SelectedItems.Count > 1)
        {
            if (e.Key is Key.Delete or Key.Back && e.KeyModifiers == KeyModifiers.None)
            {
                e.Handled = true;
                _vm.ClearCells(SelectedViewRows(), _vm.AllColumns);
                return;
            }
            if (command && e.Key is Key.C or Key.X && Clipboard is { } multiClip)
            {
                e.Handled = true;
                var rows = SelectedViewRows();
                await multiClip.SetTextAsync(_vm.CopyText(rows, _vm.AllColumns));
                if (e.Key == Key.X) _vm.ClearCells(rows, _vm.AllColumns);
                else _vm.StatusText = $"Copied {rows.Count} rows";
                return;
            }
        }

        // Delete / Backspace clear the cell, like a spreadsheet.
        if (e.Key is Key.Delete or Key.Back && e.KeyModifiers == KeyModifiers.None)
        {
            _vm.SetCell(row, col, string.Empty);
            e.Handled = true;
        }
        else if (command && e.Key == Key.C && Clipboard is { } copyTo)
        {
            e.Handled = true;
            await copyTo.SetTextAsync(_vm.CopyCell(row, col));
        }
        else if (command && e.Key == Key.X && Clipboard is { } cutTo)
        {
            e.Handled = true;
            await cutTo.SetTextAsync(_vm.CopyCell(row, col));
            _vm.SetCell(row, col, string.Empty);
        }
        else if (command && e.Key == Key.V && Clipboard is { } pasteFrom)
        {
            e.Handled = true;
            var text = await pasteFrom.TryGetTextAsync();
            if (text is not null)
                _vm.PasteBlock(row, col, text);
        }
    }

    /// <summary>Typing on a selected cell starts editing and replaces its content.</summary>
    private void OnGridTextInput(object? sender, TextInputEventArgs e)
    {
        if (_isEditing || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
        if (Grid.SelectedIndex < 0 || Grid.CurrentColumn is null) return;

        _pendingText = e.Text;
        if (Grid.BeginEdit())
            e.Handled = true;
        else
            _pendingText = null;
    }

    private void OnPreparingCellForEdit(object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        if (e.EditingElement is TextBox editor)
            _formulaAssist.Attach(editor);
        if (_pendingText is null || e.EditingElement is not TextBox box) return;

        var text = _pendingText;
        _pendingText = null;
        Dispatcher.UIThread.Post(() =>
        {
            box.Text = text;
            box.CaretIndex = text.Length;
        });
    }

    // ----- Formula bar -----

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // Show the current cell's contents unless the user is typing in the bar.
        if (e.PropertyName == nameof(MainViewModel.CurrentCellText) && !FormulaBar.IsKeyboardFocusWithin)
            FormulaBar.Text = _vm?.CurrentCellText;
    }

    private void OnFormulaBarKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            CommitFormulaBar(refocusGrid: true);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            FormulaBar.Text = _vm?.CurrentCellText;
            Grid.Focus();
        }
    }

    private void CommitFormulaBar(bool refocusGrid)
    {
        if (_vm is null) return;
        if (FormulaBar.Text != _vm.CurrentCellText)
            _vm.CommitFormulaBar(FormulaBar.Text);
        FormulaBar.Text = _vm.CurrentCellText;
        if (refocusGrid) Grid.Focus();
    }

    private async void OnAboutClick(object? sender, RoutedEventArgs e) => await new AboutWindow().ShowDialog(this);

    private void OnExitClick(object? sender, RoutedEventArgs e) => Close();
}
