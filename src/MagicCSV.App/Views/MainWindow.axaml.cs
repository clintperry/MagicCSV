using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MagicCSV.App.ViewModels;

namespace MagicCSV.App.Views;

/// <summary>
/// Hosts the spreadsheet grid. Everything that depends on DataGrid internals
/// (dynamic columns, type-to-edit, clipboard) lives here; document logic lives in
/// <see cref="MainViewModel"/>.
/// </summary>
public partial class MainWindow : Window
{
    private MainViewModel? _vm;
    private bool _isEditing;
    private string? _pendingText;

    public MainWindow()
    {
        InitializeComponent();

        Grid.LoadingRow += (_, e) => e.Row.Header = (e.Row.Index + 1).ToString();
        Grid.CurrentCellChanged += (_, _) =>
        {
            if (_vm is not null)
                _vm.CurrentColumnIndex = Grid.CurrentColumn?.DisplayIndex ?? -1;
        };
        Grid.BeginningEdit += (_, _) => _isEditing = true;
        Grid.CellEditEnded += (_, _) => _isEditing = false;
        Grid.PreparingCellForEdit += OnPreparingCellForEdit;

        // Tunnel so we see keys before the grid's own handlers.
        Grid.AddHandler(KeyDownEvent, OnGridKeyDown, RoutingStrategies.Tunnel);
        Grid.AddHandler(TextInputEvent, OnGridTextInput, RoutingStrategies.Tunnel);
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
            _vm.ColumnsReset -= OnColumnsReset;

        _vm = DataContext as MainViewModel;

        if (_vm is not null)
        {
            _vm.ColumnsReset += OnColumnsReset;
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
    }

    private void OnColumnsReset(object? sender, EventArgs e) => RebuildColumns();

    private void RebuildColumns()
    {
        if (_vm is null) return;

        int current = Grid.CurrentColumn?.DisplayIndex ?? 0;
        Grid.Columns.Clear();

        for (int i = 0; i < _vm.Columns.Count; i++)
        {
            Grid.Columns.Add(new DataGridTextColumn
            {
                Header = _vm.Columns[i],
                Binding = new ReflectionBinding($"[{i}]") { Mode = BindingMode.TwoWay },
                Width = new DataGridLength(140),
            });
        }

        // Keep the cursor in roughly the same column (only possible when a row is current).
        if (Grid.Columns.Count > 0 && Grid.SelectedIndex >= 0)
            Grid.CurrentColumn = Grid.Columns[Math.Clamp(current, 0, Grid.Columns.Count - 1)];
    }

    private (int Row, int Column) CurrentCell =>
        (Grid.SelectedIndex, Grid.CurrentColumn?.DisplayIndex ?? -1);

    private async void OnGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null || _isEditing) return;

        var (row, col) = CurrentCell;
        if (row < 0 || col < 0) return;

        bool command = e.KeyModifiers.HasFlag(CommandModifier);

        // Delete / Backspace clear the cell, like a spreadsheet.
        if (e.Key is Key.Delete or Key.Back && e.KeyModifiers == KeyModifiers.None)
        {
            _vm.SetCell(row, col, string.Empty);
            e.Handled = true;
        }
        else if (command && e.Key == Key.C && Clipboard is { } copyTo)
        {
            e.Handled = true;
            await copyTo.SetTextAsync(_vm.GetCell(row, col));
        }
        else if (command && e.Key == Key.X && Clipboard is { } cutTo)
        {
            e.Handled = true;
            await cutTo.SetTextAsync(_vm.GetCell(row, col));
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
        if (_pendingText is null || e.EditingElement is not TextBox box) return;

        var text = _pendingText;
        _pendingText = null;
        Dispatcher.UIThread.Post(() =>
        {
            box.Text = text;
            box.CaretIndex = text.Length;
        });
    }

    private void OnExitClick(object? sender, RoutedEventArgs e) => Close();
}
