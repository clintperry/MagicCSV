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
using System.Windows.Input;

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
    private int _multilineTargetRow;
    private int _multilineTargetColumn;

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
        Sheet.FillRequested += (source, targetRow, targetColumn, mode) =>
            _vm?.FillBlock(source.Top, source.Left, source.Bottom, source.Right, targetRow, targetColumn, mode);
        Sheet.FillDownRequested += (source, mode) => _vm?.FillDownBlock(source.Top, source.Left, source.Bottom, source.Right, mode);

        // Tunnel so clipboard keys are seen before the sheet's own handling.
        Sheet.AddHandler(KeyDownEvent, OnSheetKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnGlobalKeyDown, RoutingStrategies.Tunnel);
        // A shortcut or menu used while a cell is being edited acts on the edited value.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (Sheet.IsEditing && e.KeyModifiers.HasFlag(CommandModifier) && e.Key is Key.S or Key.N or Key.O)
                Sheet.CommitEdit(refocus: false);
        }, RoutingStrategies.Tunnel);
        MainMenu.Opened += (_, _) =>
        {
            Sheet.CommitEdit(refocus: false);
            CommitFormulaBar(refocusSheet: false);
            if (MultilineCellPanel.IsVisible)
                ApplyMultilineCellEdit(refocusSheet: false);
        };

        FormulaBar.GotFocus += (_, _) => _formulaAssist.Attach(FormulaBar);
        FormulaBar.KeyDown += OnFormulaBarKeyDown;
        FormulaBar.LostFocus += (_, _) => CommitFormulaBar(refocusSheet: false);
        MultilineCellEditor.KeyDown += OnMultilineCellEditorKeyDown;
        FindTextBox.KeyDown += OnFindTextBoxKeyDown;
        FindTextBox.TextChanged += (_, _) => FindStatusText.Text = string.Empty;

        DisplaySettings.Changed += (_, _) => Sheet.ApplyDisplaySettings();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        RegisterShortcuts();
        Sheet.Focus();
    }

    private bool _closeConfirmed;

    /// <summary>
    /// Asks before closing (File > Exit, the window's close button, or Cmd+Q on macOS) when a tab has
    /// unsaved changes, so they aren't silently lost.
    /// </summary>
    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _closeConfirmed || _workspace is null) return;

        Sheet.CommitEdit(refocus: false);
        CommitFormulaBar(refocusSheet: false);
        var dirty = _workspace.Documents.Where(tab => tab.Document.IsDirty).Select(tab => tab.Document.FileName).ToList();
        if (dirty.Count == 0) return;

        e.Cancel = true;
        string names = dirty.Count == 1 ? dirty[0] : $"{dirty.Count} tabs ({string.Join(", ", dirty.Take(3))}{(dirty.Count > 3 ? ", …" : "")})";
        bool quit = await new ConfirmDialog("Unsaved Changes",
            $"{names} {(dirty.Count == 1 ? "has" : "have")} unsaved changes. Close MagicCSV and discard them?",
            "Discard and Close").ShowDialog<bool>(this);
        if (!quit) return;

        _closeConfirmed = true;
        Close();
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
        if (_vm is not null && MultilineCellPanel.IsVisible)
            ApplyMultilineCellEdit(refocusSheet: false);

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
        UpdateMultilineCellButton();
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
        var redoGesture = new KeyGesture(Key.Z, cmd | KeyModifiers.Shift);
        var redoBinding = new KeyBinding { Gesture = redoGesture, Command = _vm.RedoCommand };
        KeyBindings.Add(redoBinding);
        _documentKeyBindings.Add(redoBinding);
        // macOS menus show Cmd+Shift+Z for Redo.
        if (cmd.HasFlag(KeyModifiers.Meta))
            RedoMenuItem.InputGesture = redoGesture;
        // Ctrl/Cmd+Shift+L opens the active column's filter, like Excel. Handled in OnGlobalKeyDown.
        FilterColumnMenuItem.InputGesture = new KeyGesture(Key.L, cmd | KeyModifiers.Shift);

        // Shown in the menus; the keys themselves are handled in OnGlobalKeyDown and by the sheet,
        // so that in a text box Cut/Copy/Paste/Select All still act on the text.
        bool mac = IsMac;
        CloseTabMenuItem.InputGesture = new KeyGesture(Key.W, cmd);
        CutMenuItem.InputGesture = new KeyGesture(Key.X, cmd);
        CopyMenuItem.InputGesture = new KeyGesture(Key.C, cmd);
        PasteMenuItem.InputGesture = new KeyGesture(Key.V, cmd);
        SelectAllMenuItem.InputGesture = new KeyGesture(Key.A, cmd);
        FindMenuItem.InputGesture = new KeyGesture(Key.F, cmd);
        FindNextMenuItem.InputGesture = mac ? new KeyGesture(Key.G, cmd) : new KeyGesture(Key.F3);
        FindPreviousMenuItem.InputGesture = mac ? new KeyGesture(Key.G, cmd | KeyModifiers.Shift) : new KeyGesture(Key.F3, KeyModifiers.Shift);
        FindReplaceMenuItem.InputGesture = ReplaceGesture;
        CommandPaletteMenuItem.InputGesture = new KeyGesture(Key.P, cmd | KeyModifiers.Shift);
    }

    /// <summary>True on macOS, where the command key is Cmd and Cmd+H hides the app.</summary>
    private bool IsMac => CommandModifier.HasFlag(KeyModifiers.Meta);

    /// <summary>Find and Replace: Ctrl+H like Excel, or Cmd+Option+F on macOS (Cmd+H hides the app there).</summary>
    private KeyGesture ReplaceGesture =>
        IsMac ? new KeyGesture(Key.F, CommandModifier | KeyModifiers.Alt) : new KeyGesture(Key.H, CommandModifier);

    private async void OnGlobalKeyDown(object? sender, KeyEventArgs e)
    {
        bool command = e.KeyModifiers.HasFlag(CommandModifier);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (MultilineCellPanel.IsVisible && command &&
            (e.Key is Key.S or Key.N or Key.O or Key.H or Key.PageUp or Key.PageDown || shift && e.Key == Key.P))
            ApplyMultilineCellEdit(refocusSheet: false);

        if (command && shift && e.Key == Key.P)
        {
            e.Handled = true;
            await ShowCommandPaletteAsync(_vm);
            return;
        }

        if (command && shift && e.Key == Key.L)
        {
            e.Handled = true;
            FilterActiveColumn();
            return;
        }

        // Ctrl/Cmd+W closes the active tab (the macOS convention). Tabs with unsaved changes stay open.
        if (command && !shift && e.Key == Key.W && _workspace is { } tabs)
        {
            e.Handled = true;
            var active = tabs.Documents.FirstOrDefault(tab => ReferenceEquals(tab.Document, tabs.ActiveDocument));
            if (active?.CloseCommand.CanExecute(null) == true)
                active.CloseCommand.Execute(null);
            else if (_vm is not null)
                _vm.StatusText = _vm.IsDirty ? "Save this tab before closing it." : "The last tab stays open.";
            return;
        }

        bool alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        if (command && !shift && (e.Key == Key.H || alt && e.Key == Key.F))
        {
            e.Handled = true;
            await ShowFindReplaceAsync(_vm);
            return;
        }

        if (command && !shift && !alt && e.Key == Key.F)
        {
            e.Handled = true;
            ShowFindBar();
            return;
        }

        // Find next / previous: F3 and Shift+F3 (Windows), Cmd/Ctrl+G and Cmd/Ctrl+Shift+G (macOS and browsers).
        if (e.Key == Key.F3 && (e.KeyModifiers & ~KeyModifiers.Shift) == KeyModifiers.None || command && !alt && e.Key == Key.G)
        {
            e.Handled = true;
            FindInSheet(forward: !shift);
            return;
        }

        // Ctrl+Tab / Ctrl+Shift+Tab switch tabs, like browsers (Ctrl on every platform).
        if (e.Key == Key.Tab && e.KeyModifiers.HasFlag(KeyModifiers.Control) && _workspace is { Documents.Count: > 1 })
        {
            e.Handled = true;
            SwitchDocument(shift ? -1 : 1);
            return;
        }

        if (command && !shift && e.Key is Key.PageUp or Key.PageDown && _workspace is { Documents.Count: > 1 } workspace)
        {
            e.Handled = true;
            int current = workspace.Documents.ToList().FindIndex(tab => ReferenceEquals(tab.Document, workspace.ActiveDocument));
            int direction = e.Key == Key.PageDown ? 1 : -1;
            workspace.ActivateDocument((current + direction + workspace.Documents.Count) % workspace.Documents.Count);
        }
    }

    private async Task ShowCommandPaletteAsync(MainViewModel? document)
    {
        if (document is null) return;
        if (Sheet.IsEditing) Sheet.CommitEdit(refocus: false);
        CommitFormulaBar(refocusSheet: false);

        string commandKey = CommandModifier.HasFlag(KeyModifiers.Meta) ? "Cmd" : "Ctrl";
        string Shortcut(string keys) => $"{commandKey}+{keys}";
        var actions = new List<CommandPaletteAction>();

        void Add(string title, string shortcut, ICommand command, string searchTerms = "", bool allowed = true)
        {
            bool enabled = allowed && command.CanExecute(null);
            actions.Add(new CommandPaletteAction(title, shortcut, searchTerms, enabled, () =>
            {
                if (enabled && command.CanExecute(null))
                    command.Execute(null);
                return Task.CompletedTask;
            }));
        }

        void AddAction(string title, string shortcut, string searchTerms, bool enabled, Func<Task> execute) =>
            actions.Add(new CommandPaletteAction(title, shortcut, searchTerms, enabled, execute));

        Add("New document", Shortcut("N"), document.NewCommand, "csv tab file");
        Add("Open CSV", Shortcut("O"), document.OpenCommand, "file import");
        Add("Save", Shortcut("S"), document.SaveCommand, "write export", document.IsEditable);
        Add("Save As", Shortcut("Shift+S"), document.SaveAsCommand, "export", document.IsEditable);
        Add("Undo", Shortcut("Z"), document.UndoCommand, "edit");
        Add("Redo", Shortcut("Y"), document.RedoCommand, "edit", true);
        AddAction("Find", Shortcut("F"), "search look for", true, () => { ShowFindBar(); return Task.CompletedTask; });
        AddAction("Find next", IsMac ? Shortcut("G") : "F3", "search again", true, () => { FindInSheet(forward: true); return Task.CompletedTask; });
        AddAction("Find previous", IsMac ? Shortcut("Shift+G") : "Shift+F3", "search back", true, () => { FindInSheet(forward: false); return Task.CompletedTask; });
        AddAction("Find and Replace", IsMac ? "Cmd+Option+F" : Shortcut("H"), "regex search replace", document.IsEditable, () => ShowFindReplaceAsync(document));
        AddAction("Sort by multiple columns", "—", "multi-level sort data", document.IsEditable && document.Columns.Count > 0, () => ShowSortDialogAsync(document));
        Add("Sort A to Z", "—", document.SortAscendingCommand, "ascending", document.IsEditable && document.CurrentColumnIndex < document.Columns.Count);
        Add("Sort Z to A", "—", document.SortDescendingCommand, "descending", document.IsEditable && document.CurrentColumnIndex < document.Columns.Count);
        Add("Clear sort", "—", document.ClearSortCommand, "remove sorting", document.IsEditable && document.HasSort);
        Add("Apply sort to file", "—", document.ApplySortToFileCommand, "permanent reorder", document.IsEditable && document.HasSort);
        AddAction("Filter active column", Shortcut("Shift+L"), "filter dropdown values text number", document.IsEditable && document.CurrentColumnIndex < document.Columns.Count,
            () => { FilterActiveColumn(); return Task.CompletedTask; });
        Add("Clear all filters", "—", document.ClearAllFiltersCommand, "remove filters", document.IsEditable && document.HasFilters);
        Add("Load entire file for editing", "—", document.LoadForEditingCommand, "large read-only edit", document.IsLargeFile && !document.IsBusy);
        AddAction("Text to Columns", "—", "split delimiter", document.IsEditable && document.Columns.Count > 0, () => ShowTextToColumnsAsync(document));
        AddAction("Merge Columns", "—", "combine join concatenate", document.IsEditable && document.Columns.Count > 1, () => ShowMergeColumnsAsync(document));
        AddAction("Trim Whitespace in Active Column", "—", "clean spaces", document.IsEditable && document.Columns.Count > 0,
            () => TransformActiveColumnAsync(document, null));
        AddAction("UPPERCASE Active Column", "—", "change case capital", document.IsEditable && document.Columns.Count > 0,
            () => TransformActiveColumnAsync(document, CsvTextCase.Upper));
        AddAction("lowercase Active Column", "—", "change case small", document.IsEditable && document.Columns.Count > 0,
            () => TransformActiveColumnAsync(document, CsvTextCase.Lower));
        AddAction("Title Case Active Column", "—", "change case proper", document.IsEditable && document.Columns.Count > 0,
            () => TransformActiveColumnAsync(document, CsvTextCase.Title));
        AddAction("Transpose Table", "—", "swap rows columns pivot", document.IsEditable, () => TransposeTable(document));
        AddAction("Remove Duplicate Rows", "—", "deduplicate unique", document.IsEditable && document.Columns.Count > 0,
            () => ShowRemoveDuplicateRowsAsync(document));
        Add("Convert formulas to values", "—", document.ConvertFormulasToValuesCommand, "formula results", document.IsEditable);
        Add("Insert row above", "—", document.InsertRowAboveCommand, "add", document.IsEditable);
        Add("Insert row below", Shortcut("Shift+Enter"), document.InsertRowBelowCommand, "add", document.IsEditable);
        Add("Delete row", "—", document.DeleteRowCommand, "remove", document.IsEditable);
        Add("Insert column left", "—", document.InsertColumnLeftCommand, "add", document.IsEditable);
        Add("Insert column right", "—", document.InsertColumnRightCommand, "add", document.IsEditable);
        Add("Delete column", "—", document.DeleteColumnCommand, "remove", document.IsEditable);
        AddAction("Split CSV into chunks", "—", "parts rows file", document.CanRunFileOperation, () => ShowSplitCsvDialogAsync(document));
        AddAction("Merge CSV files", "—", "combine concatenate", document.CanRunFileOperation, () => document.MergeCsvFilesAsync());
        AddAction("Export filtered view", "—", "visible rows current sort", document.CanRunFileOperation, () => document.ExportFilteredViewAsync());
        AddAction("SQL query console", "—", "sqlite select join group by csv tables",
            _workspace is not null && _workspace.Documents.All(tab => !tab.Document.IsBusy),
            ShowSqlQueryConsoleAsync);
        AddAction("Compare Open CSV Tabs", "—", "diff compare changed cells", _workspace is { Documents.Count: > 1 } &&
            _workspace.Documents.All(tab => !tab.Document.IsBusy), ShowCsvDiffViewerAsync);
        AddAction("Freeze panes", "—", "lock pin columns header", true,
            () => { Sheet.FreezePanes(); return Task.CompletedTask; });
        AddAction("Freeze first column", "—", "lock pin ID key column", true,
            () => { Sheet.FreezeFirstColumn(); return Task.CompletedTask; });
        AddAction("Unfreeze panes", "—", "unlock columns", document.HasFrozenColumns,
            () => { Sheet.UnfreezePanes(); return Task.CompletedTask; });
        AddAction("Edit cell in side panel", "—", "multiline line breaks", document.IsEditable && document.HasCurrentCell,
            () => { OpenMultilineCellEditor(); return Task.CompletedTask; });
        AddAction("Auto-fit selected columns", "—", "resize width", document.IsEditable && document.Columns.Count > 0,
            () => { Sheet.AutoFitSelectedColumns(); return Task.CompletedTask; });
        AddAction("Auto-fit all columns", "—", "resize width", document.IsEditable && document.Columns.Count > 0,
            () => { Sheet.AutoFitAllColumns(); return Task.CompletedTask; });
        AddAction("Select all cells", Shortcut("A"), "whole sheet", true,
            () => { Sheet.SelectAll(); return Task.CompletedTask; });
        AddAction("Select current row", "Shift+Space", "row selection", true,
            () => { Sheet.SelectRows(Sheet.ActiveRow, Sheet.ActiveRow); return Task.CompletedTask; });
        AddAction("Select current column", "Ctrl+Space", "column selection", true,
            () => { Sheet.SelectColumns(Sheet.ActiveColumn, Sheet.ActiveColumn); return Task.CompletedTask; });
        AddAction("Next tab", Shortcut("PageDown"), "document", _workspace?.Documents.Count > 1,
            () => { SwitchDocument(1); return Task.CompletedTask; });
        AddAction("Previous tab", Shortcut("PageUp"), "document", _workspace?.Documents.Count > 1,
            () => { SwitchDocument(-1); return Task.CompletedTask; });
        AddAction("Font", "—", "display appearance", true, () => ShowFontDialogAsync(document));

        var result = await new CommandPaletteDialog(actions).ShowDialog<CommandPaletteAction?>(this);
        if (result is { IsEnabled: true })
            await result.Execute();
    }

    private void OnCommandPaletteClick(object? sender, RoutedEventArgs e) => _ = ShowCommandPaletteAsync(_vm);

    private void OnCloseTabClick(object? sender, RoutedEventArgs e)
    {
        if (_workspace is not { } tabs) return;
        var active = tabs.Documents.FirstOrDefault(tab => ReferenceEquals(tab.Document, tabs.ActiveDocument));
        if (active?.CloseCommand.CanExecute(null) == true)
            active.CloseCommand.Execute(null);
        else if (_vm is not null)
            _vm.StatusText = _vm.IsDirty ? "Save this tab before closing it." : "The last tab stays open.";
    }

    private async void OnCutClick(object? sender, RoutedEventArgs e) { CommitBeforeCommand(); await CopySelectionAsync(cut: true); }
    private async void OnCopyClick(object? sender, RoutedEventArgs e) { CommitBeforeCommand(); await CopySelectionAsync(cut: false); }
    private async void OnPasteClick(object? sender, RoutedEventArgs e) { CommitBeforeCommand(); await PasteSelectionAsync(); }
    private void OnSelectAllClick(object? sender, RoutedEventArgs e) => Sheet.SelectAll();

    private void CommitBeforeCommand()
    {
        if (Sheet.IsEditing) Sheet.CommitEdit(refocus: false);
        CommitFormulaBar(refocusSheet: false);
    }

    private async void OnKeyboardShortcutsClick(object? sender, RoutedEventArgs e) =>
        await new KeyboardShortcutsWindow(IsMac).ShowDialog(this);

    private void SwitchDocument(int direction)
    {
        if (_workspace is not { Documents.Count: > 1 } workspace) return;
        int current = workspace.Documents.ToList().FindIndex(tab => ReferenceEquals(tab.Document, workspace.ActiveDocument));
        workspace.ActivateDocument((current + direction + workspace.Documents.Count) % workspace.Documents.Count);
    }

    // ----- Display font -----

    private async void OnFontClick(object? sender, RoutedEventArgs e)
        => await ShowFontDialogAsync(_vm);

    /// <summary>Opens View > Font… (also used by the macOS application menu).</summary>
    public async void ShowFontDialog() => await ShowFontDialogAsync(_vm);

    private async Task ShowFontDialogAsync(MainViewModel? document)
    {
        var result = await new FontDialog(DisplaySettings.Current).ShowDialog<AppSettings?>(this);
        if (result is not null)
        {
            DisplaySettings.Apply(result);
            if (document is not null) document.StatusText = $"Font set to {result.FontFamily} {result.FontSize:0.#}";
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

    private void OnFilterColumnClick(object? sender, RoutedEventArgs e) => FilterActiveColumn();

    /// <summary>Data > Filter Active Column: the header dropdown for the active column, reachable without a mouse.</summary>
    private void FilterActiveColumn()
    {
        if (_vm is null) return;
        if (Sheet.IsEditing) Sheet.CommitEdit(refocus: false);
        if (!_vm.IsEditable)
        {
            _vm.StatusText = _vm.IsLargeFile
                ? "Large files open read-only. Choose File > Load Entire File for Editing to filter them."
                : "Wait for the current operation to finish.";
            return;
        }
        if (Sheet.ActiveColumn >= _vm.Columns.Count)
        {
            _vm.StatusText = "Select a cell in a column with data to filter it.";
            return;
        }
        ShowColumnMenu(Sheet.ActiveColumn);
    }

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

    /// <summary>"Cmd+X" on macOS, "Ctrl+X" elsewhere, for menu gesture text.</summary>
    private string CommandGesture(string key) => $"{(CommandModifier.HasFlag(KeyModifiers.Meta) ? "Cmd" : "Ctrl")}+{key}";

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
                Item("Cu_t", async () => await CopySelectionAsync(cut: true), enabled: singleCell || hasData, gesture: CommandGesture("X")),
                Item("_Copy", async () => await CopySelectionAsync(cut: false), gesture: CommandGesture("C")),
                Item("_Paste", async () => await PasteSelectionAsync(), gesture: CommandGesture("V")),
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
                }, enabled: columns.Count > 0, gesture: CommandGesture("X")),
                Item("_Copy", async () =>
                {
                    if (Clipboard is { } clip) await clip.SetTextAsync(vm.CopyText(rows, columns));
                    vm.StatusText = columns.Count == 1 ? $"Copied column {name}" : $"Copied {columns.Count} columns";
                }, enabled: columns.Count > 0, gesture: CommandGesture("C")),
                Item("_Paste", async () =>
                {
                    if (Clipboard is { } clip && await clip.TryGetTextAsync() is { } text)
                        vm.PasteBlock(0, left, text);
                }, gesture: CommandGesture("V")),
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
                }, enabled: hasData, gesture: CommandGesture("X")),
                Item("_Copy", async () =>
                {
                    if (Clipboard is { } clip) await clip.SetTextAsync(vm.CopyText(rows, vm.AllColumns));
                    vm.StatusText = rows.Count == 1 ? "Copied row" : $"Copied {rows.Count} rows";
                }, enabled: hasData, gesture: CommandGesture("C")),
                Item("_Paste", async () =>
                {
                    if (Clipboard is { } clip && await clip.TryGetTextAsync() is { } text)
                        vm.PasteBlock(top, 0, text);
                }, gesture: CommandGesture("V")),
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

    private void OnFreezePanesClick(object? sender, RoutedEventArgs e) => Sheet.FreezePanes();

    private void OnFreezeFirstColumnClick(object? sender, RoutedEventArgs e) => Sheet.FreezeFirstColumn();

    private void OnUnfreezePanesClick(object? sender, RoutedEventArgs e) => Sheet.UnfreezePanes();

    private async void OnSplitCsvClick(object? sender, RoutedEventArgs e) => await ShowSplitCsvDialogAsync(_vm);

    private async Task ShowSplitCsvDialogAsync(MainViewModel? document)
    {
        if (document is null || !document.CanRunFileOperation) return;
        var request = await new SplitCsvDialog().ShowDialog<SplitCsvRequest?>(this);
        if (request is not null)
            await document.SplitCurrentFileAsync(request.RowsPerChunk, request.RepeatHeader);
    }

    private async void OnMergeCsvClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null)
            await _vm.MergeCsvFilesAsync();
    }

    private async void OnSqlConsoleClick(object? sender, RoutedEventArgs e) => await ShowSqlQueryConsoleAsync();

    private async void OnCompareTabsClick(object? sender, RoutedEventArgs e) => await ShowCsvDiffViewerAsync();

    private async Task ShowCsvDiffViewerAsync()
    {
        if (_workspace is null || _vm is null) return;
        var documents = _workspace.Documents.Select(tab => tab.Document).ToArray();
        if (documents.Length < 2)
        {
            _vm.StatusText = "Open at least two CSV tabs to compare them.";
            return;
        }
        if (documents.Any(document => document.IsBusy))
        {
            _vm.StatusText = "Wait for active file operations to finish before comparing tabs.";
            return;
        }

        int activeIndex = Array.IndexOf(documents, _workspace.ActiveDocument);
        var selection = await new CsvDiffPickerDialog(documents, activeIndex).ShowDialog<CsvDiffSelection?>(this);
        if (selection is null) return;
        var viewer = new CsvDiffViewerWindow(documents[selection.LeftIndex], documents[selection.RightIndex]);
        await viewer.ShowDialog(this);
    }

    private async Task ShowSqlQueryConsoleAsync()
    {
        if (_workspace is null || _vm is null) return;
        var documents = _workspace.Documents.Select(tab => tab.Document).ToArray();
        if (documents.Any(document => document.IsBusy))
        {
            _vm.StatusText = "Wait for active file operations to finish before opening the SQL console.";
            return;
        }

        var dialog = new SqlQueryDialog(
            documents,
            _vm.PickCsvFilesForSqlAsync,
            _workspace.CreateSqlResultPath,
            _workspace.OpenSqlResultInNewTabAsync,
            _vm.SaveSqlResultAsAsync);
        await dialog.ShowDialog(this);
    }

    private async void OnExportViewClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null)
            await _vm.ExportFilteredViewAsync();
    }

    private async void OnSortClick(object? sender, RoutedEventArgs e)
        => await ShowSortDialogAsync(_vm);

    private async Task ShowSortDialogAsync(MainViewModel? document)
    {
        if (document is not { IsEditable: true } vm || vm.Columns.Count == 0) return;
        var sorts = await new SortDialog(vm.Columns.ToList(), vm.ViewState.Sorts).ShowDialog<List<SortSpec>?>(this);
        if (sorts is not null)
            vm.SortBy(sorts);
    }

    private async void OnFindReplaceClick(object? sender, RoutedEventArgs e)
        => await ShowFindReplaceAsync(_vm);

    private async void OnFindBarReplaceClick(object? sender, RoutedEventArgs e)
        => await ShowFindReplaceAsync(_vm);

    private async Task ShowFindReplaceAsync(MainViewModel? document)
    {
        if (document is not { IsEditable: true } vm) return;
        if (Sheet.IsEditing) Sheet.CommitEdit(refocus: false);
        CommitFormulaBar(refocusSheet: false);
        // Start from what the find bar was looking for; as a regex, plain text is escaped.
        string? initial = FindBar.IsVisible && !string.IsNullOrEmpty(FindTextBox.Text)
            ? (FindRegexBox.IsChecked == true ? FindTextBox.Text : Regex.Escape(FindTextBox.Text))
            : null;
        var request = await new FindReplaceDialog(initial, ignoreCase: FindMatchCaseBox.IsChecked != true).ShowDialog<FindReplaceRequest?>(this);
        if (request is not null)
            await vm.ReplaceRegexAsync(request.Pattern, request.Replacement, request.IgnoreCase);
    }

    // ----- Find bar -----

    private void OnFindClick(object? sender, RoutedEventArgs e) => ShowFindBar();
    private void OnFindNextClick(object? sender, RoutedEventArgs e) => FindInSheet(forward: true);
    private void OnFindPreviousClick(object? sender, RoutedEventArgs e) => FindInSheet(forward: false);
    private void OnCloseFindBarClick(object? sender, RoutedEventArgs e) => CloseFindBar();

    /// <summary>Ctrl/Cmd+F: shows the find bar with its text selected, ready to type.</summary>
    private void ShowFindBar()
    {
        CommitBeforeCommand();
        FindBar.IsVisible = true;
        Dispatcher.UIThread.Post(() =>
        {
            FindTextBox.Focus();
            FindTextBox.SelectAll();
        });
    }

    private void CloseFindBar()
    {
        FindBar.IsVisible = false;
        FindStatusText.Text = string.Empty;
        Sheet.Focus();
    }

    private void OnFindTextBoxKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                FindInSheet(forward: !e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                break;
            case Key.Escape:
                e.Handled = true;
                CloseFindBar();
                break;
        }
    }

    /// <summary>
    /// Selects the next (or previous) cell whose shown value matches the find bar, searching row by row
    /// from the active cell and wrapping around, and reports "3 of 12 matches".
    /// </summary>
    private void FindInSheet(bool forward)
    {
        if (string.IsNullOrEmpty(FindTextBox.Text))
        {
            ShowFindBar();
            return;
        }
        if (_vm is not { } vm) return;
        CommitBeforeCommand();
        if (vm.IsLargeFile)
        {
            FindStatusText.Text = "Load the entire file (File menu) to search it.";
            return;
        }

        CellSearch search;
        try
        {
            search = new CellSearch(FindTextBox.Text, new CellSearchOptions(
                MatchCase: FindMatchCaseBox.IsChecked == true,
                EntireCell: FindEntireCellBox.IsChecked == true,
                UseRegex: FindRegexBox.IsChecked == true));
        }
        catch (ArgumentException ex)
        {
            FindStatusText.Text = $"Invalid regular expression: {ex.Message}";
            return;
        }

        int rows = vm.Rows.Count, columns = vm.Columns.Count;
        try
        {
            var found = search.FindNext(vm.DisplayAt, rows, columns, Sheet.ActiveRow, Sheet.ActiveColumn, forward);
            if (found is not { } cell)
            {
                FindStatusText.Text = "No matches";
                vm.StatusText = $"Cannot find \"{FindTextBox.Text}\"";
                return;
            }
            Sheet.SelectCell(cell.Row, cell.Column);
            var (count, position) = search.Count(vm.DisplayAt, rows, columns, cell.Row, cell.Column);
            FindStatusText.Text = count == 1 ? "1 match" : $"{position:N0} of {count:N0} matches";
        }
        catch (RegexMatchTimeoutException)
        {
            FindStatusText.Text = "The regular expression took too long.";
        }
    }

    // ----- Text to columns -----

    private async void OnTextToColumnsClick(object? sender, RoutedEventArgs e)
        => await ShowTextToColumnsAsync(_vm);

    private async Task ShowTextToColumnsAsync(MainViewModel? document)
    {
        if (document is not { IsEditable: true } vm || vm.Columns.Count == 0) return;
        int column = Sheet.ActiveColumn;
        if (column >= vm.Columns.Count)
        {
            vm.StatusText = "Select a column with data to split it into columns.";
            return;
        }

        var dialog = new TextToColumnsDialog(vm.Columns[column], vm.SampleColumn(column, 25));
        var request = await dialog.ShowDialog<TextToColumnsRequest?>(this);
        if (request is not null)
            vm.ApplyTextToColumns(column, request.Options, request.SplitHeader);
    }

    private async void OnMergeColumnsClick(object? sender, RoutedEventArgs e) =>
        await ShowMergeColumnsAsync(_vm);

    private Task ShowMergeColumnsAsync(MainViewModel? document)
    {
        var vm = PrepareForTableAction(document);
        if (vm is null || vm.Columns.Count < 2) return Task.CompletedTask;

        int activeColumn = Sheet.ActiveColumn;
        int[] selected = activeColumn >= 0 && activeColumn < vm.Columns.Count
            ? activeColumn + 1 < vm.Columns.Count
                ? [activeColumn, activeColumn + 1]
                : [activeColumn - 1, activeColumn]
            : [0, 1];
        var dialog = new ColumnSelectionDialog(
            "Merge Columns",
            "Choose two or more columns. Their values are joined in table order into the leftmost selected column, and the other selected columns are removed.",
            vm.Columns.ToArray(),
            selected,
            showSeparator: true);
        return ShowMergeDialogAsync(dialog, vm);
    }

    private async Task ShowMergeDialogAsync(ColumnSelectionDialog dialog, MainViewModel document)
    {
        var request = await dialog.ShowDialog<ColumnSelectionRequest?>(this);
        if (request is not null)
            document.MergeColumns(request.Columns, request.Separator);
    }

    private async void OnTrimColumnClick(object? sender, RoutedEventArgs e) =>
        await TransformActiveColumnAsync(_vm, null);

    private async void OnUppercaseColumnClick(object? sender, RoutedEventArgs e) =>
        await TransformActiveColumnAsync(_vm, CsvTextCase.Upper);

    private async void OnLowercaseColumnClick(object? sender, RoutedEventArgs e) =>
        await TransformActiveColumnAsync(_vm, CsvTextCase.Lower);

    private async void OnTitleCaseColumnClick(object? sender, RoutedEventArgs e) =>
        await TransformActiveColumnAsync(_vm, CsvTextCase.Title);

    private Task TransformActiveColumnAsync(MainViewModel? document, CsvTextCase? textCase)
    {
        var vm = PrepareForTableAction(document);
        if (vm is null) return Task.CompletedTask;
        int column = Sheet.ActiveColumn;
        if (column < 0 || column >= vm.Columns.Count)
        {
            vm.StatusText = "Select a column to transform.";
            return Task.CompletedTask;
        }

        if (textCase is { } selectedCase)
            vm.ChangeActiveColumnCase(column, selectedCase);
        else
            vm.TrimActiveColumn(column);
        return Task.CompletedTask;
    }

    private async void OnTransposeTableClick(object? sender, RoutedEventArgs e) =>
        await TransposeTable(_vm);

    private Task TransposeTable(MainViewModel? document)
    {
        PrepareForTableAction(document)?.TransposeTable();
        return Task.CompletedTask;
    }

    private async void OnRemoveDuplicateRowsClick(object? sender, RoutedEventArgs e) =>
        await ShowRemoveDuplicateRowsAsync(_vm);

    private Task ShowRemoveDuplicateRowsAsync(MainViewModel? document)
    {
        var vm = PrepareForTableAction(document);
        if (vm is null || vm.Columns.Count == 0) return Task.CompletedTask;

        var dialog = new ColumnSelectionDialog(
            "Remove Duplicate Rows",
            "Rows matching in every selected column are duplicates. The first occurrence is kept. This applies to all rows, including filtered-out rows.",
            vm.Columns.ToArray(),
            Enumerable.Range(0, vm.Columns.Count),
            showSeparator: false);
        return ShowDuplicateRowsDialogAsync(dialog, vm);
    }

    private async Task ShowDuplicateRowsDialogAsync(ColumnSelectionDialog dialog, MainViewModel document)
    {
        var request = await dialog.ShowDialog<ColumnSelectionRequest?>(this);
        if (request is not null)
            document.RemoveDuplicateRows(request.Columns);
    }

    private MainViewModel? PrepareForTableAction(MainViewModel? document)
    {
        if (document is not { IsEditable: true } active || !ReferenceEquals(active, _vm))
            return null;

        if (Sheet.IsEditing) Sheet.CommitEdit(refocus: false);
        CommitFormulaBar(refocusSheet: false);
        return active;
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
        if (e.PropertyName is nameof(MainViewModel.IsEditable) or nameof(MainViewModel.HasCurrentCell))
            UpdateMultilineCellButton();
    }

    private void OnMultilineCellEditorClick(object? sender, RoutedEventArgs e)
        => OpenMultilineCellEditor();

    private void OpenMultilineCellEditor()
    {
        if (MultilineCellPanel.IsVisible)
        {
            MultilineCellEditor.Focus();
            return;
        }

        if (_vm is null || !_vm.IsEditable || !_vm.HasCurrentCell)
            return;

        if (Sheet.IsEditing) Sheet.CommitEdit(refocus: false);
        CommitFormulaBar(refocusSheet: false);
        _multilineTargetRow = _vm.SelectedRowIndex;
        _multilineTargetColumn = _vm.CurrentColumnIndex;
        MultilineCellAddress.Text = $"Editing {_vm.CurrentCellName}";
        MultilineCellEditor.Text = _vm.GetCell(_multilineTargetRow, _multilineTargetColumn);
        MultilineCellPanel.IsVisible = true;
        MultilineCellEditor.Focus();
        MultilineCellEditor.CaretIndex = MultilineCellEditor.Text?.Length ?? 0;
    }

    private void OnMultilineCellEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseMultilineCellEditor(refocusSheet: true);
        }
        else if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(CommandModifier))
        {
            e.Handled = true;
            ApplyMultilineCellEdit(refocusSheet: true);
        }
    }

    private void OnApplyMultilineCellEditClick(object? sender, RoutedEventArgs e) =>
        ApplyMultilineCellEdit(refocusSheet: true);

    private void OnCancelMultilineCellEditClick(object? sender, RoutedEventArgs e) =>
        CloseMultilineCellEditor(refocusSheet: true);

    private void ApplyMultilineCellEdit(bool refocusSheet)
    {
        if (!MultilineCellPanel.IsVisible) return;
        string text = MultilineCellEditor.Text ?? string.Empty;
        int row = _multilineTargetRow, column = _multilineTargetColumn;
        MultilineCellPanel.IsVisible = false;
        if (_vm is { IsEditable: true } && text != _vm.GetCell(row, column))
            _vm.SetCell(row, column, text);
        if (refocusSheet) Sheet.Focus();
    }

    private void CloseMultilineCellEditor(bool refocusSheet)
    {
        MultilineCellPanel.IsVisible = false;
        if (refocusSheet) Sheet.Focus();
    }

    private void UpdateMultilineCellButton() =>
        MultilineCellButton.IsEnabled = _vm is { IsEditable: true, HasCurrentCell: true };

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
