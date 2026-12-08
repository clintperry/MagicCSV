using System.Text.RegularExpressions;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MagicCSV.App.Services;
using MagicCSV.App.ViewModels;
using MagicCSV.Core;

namespace MagicCSV.App.Views;

/// <summary>
/// Hosts the sheet, menus and formula bar. The sheet (<see cref="SheetView"/>) draws and edits cells;
/// this window wires it to the document logic in <see cref="MainViewModel"/>: clipboard, header menus,
/// sort/filter dropdowns, fill requests and the formula bar.
/// </summary>
public partial class MainWindow : Window
{
    private MainWindowViewModel? _workspace;
    private MainViewModel? _vm;
    private readonly FormulaAssist _formulaAssist;
    private readonly List<KeyBinding> _documentKeyBindings = [];

    public MainWindow()
    {
        InitializeComponent();
        _formulaAssist = new FormulaAssist(FormulaPopup);

        Sheet.EditStarted += editor => _formulaAssist.Attach(editor);
        Sheet.EditEnded += () => _formulaAssist.Detach();
        Sheet.FilterButtonClicked += column => ShowColumnMenu(column);
        Sheet.ColumnHeaderMenuRequested += ShowColumnHeaderMenu;
        Sheet.RowHeaderMenuRequested += ShowRowHeaderMenu;
        Sheet.CellMenuRequested += ShowCellMenu;
        Sheet.FillRequested += (row, column, targetRow, targetColumn, mode) => _vm?.FillRange(row, column, targetRow, targetColumn, mode);
        Sheet.FillDownRequested += (row, column, mode) => _vm?.FillDown(row, column, mode);

        // Tunnel so clipboard keys are seen before the sheet's own handling.
        Sheet.AddHandler(KeyDownEvent, OnSheetKeyDown, RoutingStrategies.Tunnel);
        // A shortcut or menu used while a cell is being edited acts on the edited value.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (Sheet.IsEditing && e.KeyModifiers.HasFlag(CommandModifier) && e.Key is Key.S or Key.N or Key.O)
                Sheet.CommitEdit(refocus: false);
        }, RoutingStrategies.Tunnel);
        MainMenu.Opened += (_, _) => Sheet.CommitEdit(refocus: false);

        FormulaBar.GotFocus += (_, _) => _formulaAssist.Attach(FormulaBar);
        FormulaBar.KeyDown += OnFormulaBarKeyDown;
        FormulaBar.LostFocus += (_, _) => CommitFormulaBar(refocusSheet: false);

        DisplaySettings.Changed += (_, _) => Sheet.ApplyDisplaySettings();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        RegisterShortcuts();
        Sheet.Focus();
    }

    protected override void OnClosed(EventArgs e)
    {
        _workspace?.Dispose();
        base.OnClosed(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_workspace is not null)
            _workspace.PropertyChanged -= OnWorkspacePropertyChanged;
        if (_vm is not null)
            _vm.PropertyChanged -= OnViewModelPropertyChanged;

        _workspace = DataContext as MainWindowViewModel;
        if (_workspace is not null)
            _workspace.PropertyChanged += OnWorkspacePropertyChanged;

        SetActiveDocument(_workspace?.ActiveDocument);
    }

    private void OnWorkspacePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.ActiveDocument))
            SetActiveDocument(_workspace?.ActiveDocument);
    }

    private void SetActiveDocument(MainViewModel? document)
    {
        if (_vm is not null)
        {
            Sheet.CommitEdit(refocus: false);
            CommitFormulaBar(refocusSheet: false);
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _vm = document;
        Sheet.ViewModel = _vm;
        if (_vm is not null)
        {
            _vm.PropertyChanged += OnViewModelPropertyChanged;
            FormulaBar.Text = _vm.CurrentCellText;
        }
        RegisterShortcuts();
    }

    private KeyModifiers CommandModifier =>
        Avalonia.Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;

    private void RegisterShortcuts()
    {
        foreach (var binding in _documentKeyBindings)
            KeyBindings.Remove(binding);
        _documentKeyBindings.Clear();
        if (_vm is null) return;
        var cmd = CommandModifier;

        void Bind(MenuItem item, System.Windows.Input.ICommand command, Key key, KeyModifiers extra = KeyModifiers.None)
        {
            var gesture = new KeyGesture(key, cmd | extra);
            item.InputGesture = gesture;
            var binding = new KeyBinding { Gesture = gesture, Command = command };
            KeyBindings.Add(binding);
            _documentKeyBindings.Add(binding);
        }

        Bind(NewMenuItem, _vm.NewCommand, Key.N);
        Bind(OpenMenuItem, _vm.OpenCommand, Key.O);
        Bind(SaveMenuItem, _vm.SaveCommand, Key.S);
        Bind(SaveAsMenuItem, _vm.SaveAsCommand, Key.S, KeyModifiers.Shift);
        Bind(InsertRowBelowMenuItem, _vm.InsertRowBelowCommand, Key.Enter, KeyModifiers.Shift);
        Bind(UndoMenuItem, _vm.UndoCommand, Key.Z);
        Bind(RedoMenuItem, _vm.RedoCommand, Key.Y);
        // Ctrl+Shift+Z also redoes (the macOS / many-apps convention).
        var redoBinding = new KeyBinding { Gesture = new KeyGesture(Key.Z, cmd | KeyModifiers.Shift), Command = _vm.RedoCommand };
        KeyBindings.Add(redoBinding);
        _documentKeyBindings.Add(redoBinding);
    }

    // ----- Display font -----

    private async void OnFontClick(object? sender, RoutedEventArgs e)
    {
        var result = await new FontDialog(DisplaySettings.Current).ShowDialog<AppSettings?>(this);
        if (result is not null)
        {
            DisplaySettings.Apply(result);
            if (_vm is not null) _vm.StatusText = $"Font set to {result.FontFamily} {result.FontSize:0.#}";
        }
    }

    // ----- Selection helpers -----

    /// <summary>Selected grid rows that hold data (the selection can run far past the data).</summary>
    private List<int> SelectedDataRows()
    {
        if (_vm is null) return [];
        var (top, _, bottom, _) = Sheet.Selection;
        bottom = Math.Min(bottom, _vm.Rows.Count - 1);
        return bottom < top ? [] : [.. Enumerable.Range(top, bottom - top + 1)];
    }

    /// <summary>Selected columns that hold data.</summary>
    private List<int> SelectedDataColumns()
    {
        if (_vm is null) return [];
        var (_, left, _, right) = Sheet.Selection;
        right = Math.Min(right, _vm.Columns.Count - 1);
        return right < left ? [] : [.. Enumerable.Range(left, right - left + 1)];
    }

    // ----- Sort / filter dropdown -----

    /// <summary>Opens the Excel style sort/filter dropdown for a column.</summary>
    private void ShowColumnMenu(int column)
    {
        if (_vm is not { IsEditable: true } vm || column >= vm.Columns.Count) return;

        MainViewModel.ColumnFilterInfo info;
        try
        {
            info = vm.GetFilterValues(column);
        }
        catch (RegexMatchTimeoutException)
        {
            vm.StatusText = "Regular-expression filter timed out while preparing the filter menu.";
            return;
        }

        var panel = new ColumnFilterPanel(vm.Columns[column], info.Values, info.Allowed, vm.ViewState.SortDirectionOf(column),
            info.Filter, info.IsNumeric);
        var flyout = new Flyout { Content = panel, Placement = PlacementMode.BottomEdgeAlignedLeft };

        panel.Closed += (_, _) => flyout.Hide();
        panel.SortRequested += direction => vm.SortBy(column, direction);
        panel.ConditionFilterRequested += choice => Dispatcher.UIThread.Post(() => ShowConditionFilter(column, choice, info));
        panel.FilterRequested += selected => vm.SetFilter(column, selected);
        flyout.Opened += (_, _) => panel.FocusSearch();
        flyout.Closed += (_, _) => Sheet.Focus();
        flyout.ShowAt(Sheet.HeaderAnchor(column));
    }

    /// <summary>Handles a pick from the Text Filters / Number Filters submenu, opening the matching dialog.</summary>
    private async void ShowConditionFilter(int column, FilterMenuChoice choice, MainViewModel.ColumnFilterInfo info)
    {
        if (_vm is null || !_vm.IsEditable || column >= _vm.Columns.Count) return;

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

    // ----- Header context menus -----

    private static MenuItem Item(string header, Action action, bool enabled = true, string? gesture = null)
    {
        var item = new MenuItem { Header = header, IsEnabled = enabled };
        if (gesture is not null) item.InputGesture = KeyGesture.Parse(gesture);
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>Right-click on a cell for common spreadsheet editing actions.</summary>
    private void ShowCellMenu(int row, int column)
    {
        if (_vm is not { IsEditable: true } vm) return;

        bool singleCell = Sheet.IsSingleCell;
        bool hasData = SelectedDataRows().Count > 0 && SelectedDataColumns().Count > 0;
        var menu = new ContextMenu
        {
            Items =
            {
                Item("Cu_t", async () => await CopySelectionAsync(cut: true), enabled: singleCell || hasData, gesture: "Ctrl+X"),
                Item("_Copy", async () => await CopySelectionAsync(cut: false), gesture: "Ctrl+C"),
                Item("_Paste", async () => await PasteSelectionAsync(), gesture: "Ctrl+V"),
                new MenuItem
                {
                    Header = "Paste _Special",
                    Items =
                    {
                        Item("_Values", async () => await PasteSelectionAsync(restoreCopiedFormulas: false)),
                        Item("_Formulas", async () => await PasteSelectionAsync(), enabled: vm.HasCopiedFormulas),
                    },
                },
                new Separator(),
                Item("Clear Co_ntents", () =>
                {
                    if (singleCell) vm.SetCell(row, column, string.Empty);
                    else vm.ClearCells(SelectedDataRows(), SelectedDataColumns());
                }, enabled: singleCell || hasData),
            },
        };
        menu.Open(Sheet);
    }

    private async Task CopySelectionAsync(bool cut)
    {
        if (_vm is not { } vm || Clipboard is not { } clipboard) return;

        if (Sheet.IsSingleCell)
        {
            int row = Sheet.ActiveRow, column = Sheet.ActiveColumn;
            await clipboard.SetTextAsync(vm.CopyCell(row, column));
            if (cut) vm.SetCell(row, column, string.Empty);
            else vm.StatusText = $"Copied {vm.CurrentCellName}";
            return;
        }

        var rows = SelectedDataRows();
        var columns = SelectedDataColumns();
        await clipboard.SetTextAsync(vm.CopyText(rows, columns));
        if (cut) vm.ClearCells(rows, columns);
        else vm.StatusText = $"Copied {rows.Count} × {columns.Count} cells";
    }

    private async Task PasteSelectionAsync(bool restoreCopiedFormulas = true)
    {
        if (_vm is not { } vm || Clipboard is not { } clipboard) return;
        var text = await clipboard.TryGetTextAsync();
        if (text is null) return;

        var (top, left, _, _) = Sheet.Selection;
        vm.PasteBlock(top, left, text, restoreCopiedFormulas);
    }

    /// <summary>Right-click on a column header: the column options Excel offers that make sense for CSV.</summary>
    private void ShowColumnHeaderMenu(int column)
    {
        if (_vm is not { IsEditable: true } vm) return;
        string name = vm.HeaderAt(column);
        bool hasColumn = column < vm.Columns.Count;
        var rows = Enumerable.Range(0, vm.Rows.Count).ToList();
        var columns = SelectedDataColumns();
        if (!columns.Contains(column) && hasColumn) columns = [column];
        var (_, left, _, right) = Sheet.Selection;

        var menu = new ContextMenu
        {
            Items =
            {
                Item("Cu_t", async () =>
                {
                    if (Clipboard is not { } clip) return;
                    await clip.SetTextAsync(vm.CopyText(rows, columns));
                    vm.ClearCells(rows, columns);
                }, enabled: columns.Count > 0, gesture: "Ctrl+X"),
                Item("_Copy", async () =>
                {
                    if (Clipboard is { } clip) await clip.SetTextAsync(vm.CopyText(rows, columns));
                    vm.StatusText = columns.Count == 1 ? $"Copied column {name}" : $"Copied {columns.Count} columns";
                }, enabled: columns.Count > 0, gesture: "Ctrl+C"),
                Item("_Paste", async () =>
                {
                    if (Clipboard is { } clip && await clip.TryGetTextAsync() is { } text)
                        vm.PasteBlock(0, left, text);
                }, gesture: "Ctrl+V"),
                new Separator(),
                Item("Insert Column _Left", () => vm.InsertColumnAt(column), enabled: column <= vm.Columns.Count),
                Item("Insert Column _Right", () => vm.InsertColumnAt(column + 1), enabled: column < vm.Columns.Count),
                Item("_Delete Column", () => vm.DeleteColumnAt(column), enabled: hasColumn && vm.Columns.Count > 1),
                Item("Clear Co_ntents", () => vm.ClearCells(rows, columns), enabled: columns.Count > 0),
                new Separator(),
                Item("_Sort A to Z", () => vm.SortBy(column, SortDirection.Ascending), enabled: hasColumn),
                Item("S_ort Z to A", () => vm.SortBy(column, SortDirection.Descending), enabled: hasColumn),
                Item("_Filter…", () => ShowColumnMenu(column), enabled: hasColumn),
                new Separator(),
                Item("Re_name Header…", async () =>
                {
                    var result = await new InputDialog("Rename Header", $"New name for column \"{name}\":", name).ShowDialog<string?>(this);
                    if (result is not null) vm.RenameColumn(column, result);
                }),
                Item("Column _Width…", async () =>
                {
                    var current = Math.Round(Sheet.ColumnWidth(column)).ToString(CultureInfo.CurrentCulture);
                    var result = await new InputDialog("Column Width", "Column width in pixels (20 to 1000):", current,
                        t => double.TryParse(t, NumberStyles.Float, CultureInfo.CurrentCulture, out var w) && w is >= 20 and <= 1000 ? null : "Enter a number from 20 to 1000.")
                        .ShowDialog<string?>(this);
                    if (result is null) return;
                    double width = double.Parse(result, NumberStyles.Float, CultureInfo.CurrentCulture);
                    for (int c = left; c <= right && c - left < 1000; c++) Sheet.SetColumnWidth(c, width);
                }),
                Item("_AutoFit Column Width", () =>
                {
                    if (left != right) Sheet.AutoFitSelectedColumns();
                    else Sheet.AutoFitColumn(column);
                }, enabled: hasColumn),
                new Separator(),
                Item("_Hide", () =>
                {
                    Sheet.HideColumns(left, right);
                    vm.StatusText = left == right
                        ? $"Hid column {name}. Right-click a header and choose Unhide to show it again."
                        : "Hid columns. Right-click a header and choose Unhide to show them again.";
                }, enabled: !Sheet.IsAllSelected),
                Item("_Unhide Columns", Sheet.UnhideAllColumns, enabled: Sheet.HasHiddenColumns),
            },
        };
        menu.Open(Sheet);
    }

    /// <summary>Right-click on a row header: Excel's row options. Acts on all selected rows when the clicked row is one of them.</summary>
    private void ShowRowHeaderMenu(int row)
    {
        if (_vm is not { IsEditable: true } vm) return;

        var rows = SelectedDataRows();
        var (top, _, bottom, _) = Sheet.Selection;
        bool hasData = rows.Count > 0;
        int count = Math.Max(1, Math.Min(bottom - top + 1, Math.Max(rows.Count, 1)));
        string plural = count == 1 ? "Row" : $"{count} Rows";
        bool canInsert = top <= vm.Rows.Count;

        var menu = new ContextMenu
        {
            Items =
            {
                Item("Cu_t", async () =>
                {
                    if (Clipboard is not { } clip) return;
                    await clip.SetTextAsync(vm.CopyText(rows, vm.AllColumns));
                    vm.ClearCells(rows, vm.AllColumns);
                }, enabled: hasData, gesture: "Ctrl+X"),
                Item("_Copy", async () =>
                {
                    if (Clipboard is { } clip) await clip.SetTextAsync(vm.CopyText(rows, vm.AllColumns));
                    vm.StatusText = rows.Count == 1 ? "Copied row" : $"Copied {rows.Count} rows";
                }, enabled: hasData, gesture: "Ctrl+C"),
                Item("_Paste", async () =>
                {
                    if (Clipboard is { } clip && await clip.TryGetTextAsync() is { } text)
                        vm.PasteBlock(top, 0, text);
                }, gesture: "Ctrl+V"),
                new Separator(),
                Item($"Insert {plural} _Above", () => vm.InsertRows(top, count, below: false), enabled: canInsert),
                Item($"Insert {plural} _Below", () => vm.InsertRows(top + count, count, below: true), enabled: hasData),
                Item($"_Delete {plural}", () => vm.DeleteRows(rows), enabled: hasData),
                Item("Clear Co_ntents", () => vm.ClearCells(rows, vm.AllColumns), enabled: hasData),
            },
        };
        menu.Open(Sheet);
    }

    private void OnAutoFitColumnClick(object? sender, RoutedEventArgs e) => Sheet.AutoFitSelectedColumns();

    private void OnAutoFitAllClick(object? sender, RoutedEventArgs e) => Sheet.AutoFitAllColumns();

    private async void OnSortClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is not { IsEditable: true } vm || vm.Columns.Count == 0) return;
        var sorts = await new SortDialog(vm.Columns.ToList(), vm.ViewState.Sorts).ShowDialog<List<SortSpec>?>(this);
        if (sorts is not null)
            vm.SortBy(sorts);
    }

    private async void OnFindReplaceClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is not { IsEditable: true } vm) return;
        var request = await new FindReplaceDialog().ShowDialog<FindReplaceRequest?>(this);
        if (request is not null)
            await vm.ReplaceRegexAsync(request.Pattern, request.Replacement, request.IgnoreCase);
    }

    // ----- Text to columns -----

    private async void OnTextToColumnsClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || !_vm.IsEditable || _vm.Columns.Count == 0) return;
        int column = Sheet.ActiveColumn;
        if (column >= _vm.Columns.Count)
        {
            _vm.StatusText = "Select a column with data to split it into columns.";
            return;
        }

        var dialog = new TextToColumnsDialog(_vm.Columns[column], _vm.SampleColumn(column, 25));
        var request = await dialog.ShowDialog<TextToColumnsRequest?>(this);
        if (request is not null)
            _vm.ApplyTextToColumns(column, request.Options, request.SplitHeader);
    }

    // ----- Keyboard: clipboard and clearing -----

    private async void OnSheetKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null || !_vm.IsEditable || Sheet.IsEditing) return;

        bool command = e.KeyModifiers.HasFlag(CommandModifier);
        int row = Sheet.ActiveRow, column = Sheet.ActiveColumn;

        if (e.Key is Key.Delete or Key.Back && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            if (Sheet.IsSingleCell) _vm.SetCell(row, column, string.Empty);
            else _vm.ClearCells(SelectedDataRows(), SelectedDataColumns());
        }
        else if (command && e.Key is Key.C or Key.X && Clipboard is not null)
        {
            e.Handled = true;
            await CopySelectionAsync(cut: e.Key == Key.X);
        }
        else if (command && e.Key == Key.V && Clipboard is not null)
        {
            e.Handled = true;
            await PasteSelectionAsync();
        }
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
            CommitFormulaBar(refocusSheet: true);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            FormulaBar.Text = _vm?.CurrentCellText;
            Sheet.Focus();
        }
    }

    private void CommitFormulaBar(bool refocusSheet)
    {
        if (_vm is null) return;
        if (FormulaBar.Text != _vm.CurrentCellText)
            _vm.CommitFormulaBar(FormulaBar.Text);
        FormulaBar.Text = _vm.CurrentCellText;
        if (refocusSheet) Sheet.Focus();
    }

    private async void OnAboutClick(object? sender, RoutedEventArgs e) => await new AboutWindow().ShowDialog(this);

    private void OnExitClick(object? sender, RoutedEventArgs e) => Close();
}
