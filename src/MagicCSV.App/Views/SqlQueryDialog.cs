using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using MagicCSV.App.ViewModels;
using MagicCSV.Core;

namespace MagicCSV.App.Views;

public sealed class SqlQueryDialog : Window
{
    private readonly IReadOnlyList<MainViewModel> _documents;
    private readonly Func<Task<IReadOnlyList<IStorageFile>>> _pickFiles;
    private readonly Func<string> _createResultPath;
    private readonly Func<string, Task> _openResult;
    private readonly Func<string, Task<string?>> _saveResult;

    private readonly ListBox _tables = new();
    private readonly TextBox _query = new()
    {
        AcceptsReturn = true,
        AcceptsTab = true,
        TextWrapping = TextWrapping.NoWrap,
        FontFamily = new FontFamily("monospace"),
    };
    private readonly TextBlock _status = new() { Text = "Loading open CSV tabs…", TextWrapping = TextWrapping.Wrap };
    private readonly Button _addFilesButton = new() { Content = "Add CSVs…" };
    private readonly Button _runButton = new() { Content = "Run Query" };
    private readonly Button _saveButton = new() { Content = "Save Results As…", IsEnabled = false };
    private readonly Button _cancelButton = new() { Content = "Cancel Operation", IsVisible = false };

    private CsvSqlQuerySession? _session;
    private string? _lastResultPath;
    private CancellationTokenSource? _operationCancellation;
    private bool _isBusy;

    public SqlQueryDialog(
        IReadOnlyList<MainViewModel> documents,
        Func<Task<IReadOnlyList<IStorageFile>>> pickFiles,
        Func<string> createResultPath,
        Func<string, Task> openResult,
        Func<string, Task<string?>> saveResult)
    {
        _documents = documents;
        _pickFiles = pickFiles;
        _createResultPath = createResultPath;
        _openResult = openResult;
        _saveResult = saveResult;

        Title = "SQL Query Console";
        Width = 900;
        Height = 680;
        MinWidth = 680;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var sourceHeader = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Children =
            {
                new TextBlock
                {
                    Text = "Tables from open CSV tabs. Add more CSV files for this session.",
                    VerticalAlignment = VerticalAlignment.Center,
                },
                _addFilesButton,
            },
        };
        Grid.SetColumn(_addFilesButton, 1);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { _cancelButton, _saveButton, _runButton, new Button { Content = "Close" } },
        };
        var closeButton = (Button)buttons.Children[^1]!;

        var layout = new Grid
        {
            Margin = new Thickness(14),
            RowDefinitions = new RowDefinitions("Auto,110,Auto,*,Auto,Auto"),
            RowSpacing = 8,
            Children =
            {
                sourceHeader,
                _tables,
                new TextBlock
                {
                    Text = "SQL (SELECT or WITH statements only)",
                    VerticalAlignment = VerticalAlignment.Center,
                },
                _query,
                _status,
                buttons,
            },
        };
        Grid.SetRow(_tables, 1);
        Grid.SetRow(layout.Children[2], 2);
        Grid.SetRow(_query, 3);
        Grid.SetRow(_status, 4);
        Grid.SetRow(buttons, 5);

        Content = layout;

        _addFilesButton.Click += async (_, _) => await AddFilesAsync();
        _runButton.Click += async (_, _) => await RunQueryAsync();
        _saveButton.Click += async (_, _) => await SaveResultsAsync();
        _cancelButton.Click += (_, _) => CancelCurrentOperation();
        closeButton.Click += (_, _) => Close();
        _query.KeyDown += OnQueryKeyDown;
        Closing += OnWindowClosing;
        Closed += (_, _) =>
        {
            _operationCancellation?.Cancel();
            _session?.Dispose();
        };

        Opened += async (_, _) => await InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        if (_isBusy) return;
        BeginOperation();
        try
        {
            var token = _operationCancellation!.Token;
            var session = await Task.Run(() => new CsvSqlQuerySession(), token);
            _session = session;
            var failures = new List<string>();
            foreach (var document in _documents)
            {
                token.ThrowIfCancellationRequested();
                _status.Text = $"Loading {document.FileName} into SQLite…";
                try
                {
                    await document.AddToSqlSessionAsync(session, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    failures.Add($"{document.FileName}: {ex.Message}");
                }
                RefreshTables();
            }

            if (_session.Tables.Count > 0 && string.IsNullOrWhiteSpace(_query.Text))
            {
                string firstTable = _session.Tables[0].Name;
                _query.Text = $"SELECT *\nFROM {QuoteIdentifier(firstTable)}\nLIMIT 100;";
            }
            _status.Text = failures.Count == 0
                ? _session.Tables.Count == 0 ? "No CSV tables loaded. Add CSV files or run SELECT 1;"
                    : $"Loaded {_session.Tables.Count:N0} CSV table(s). Query results open in a new tab."
                : $"Some tabs could not be loaded:\n{string.Join("\n", failures)}";
        }
        catch (OperationCanceledException)
        {
            _status.Text = "Loading cancelled.";
        }
        catch (Exception ex)
        {
            _status.Text = $"Could not initialize the SQL console: {ex.Message}";
        }
        finally
        {
            EndOperation();
        }
    }

    private async Task AddFilesAsync()
    {
        var session = _session;
        if (session is null || _isBusy) return;
        IReadOnlyList<IStorageFile> files;
        try
        {
            files = await _pickFiles();
        }
        catch (Exception ex)
        {
            _status.Text = $"Could not select CSV files: {ex.Message}";
            return;
        }
        if (files.Count == 0) return;

        BeginOperation();
        try
        {
            var token = _operationCancellation!.Token;
            var failures = new List<string>();
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                _status.Text = $"Loading {file.Name} into SQLite…";
                try
                {
                    await using var input = await file.OpenReadAsync();
                    await Task.Run(() => session.AddCsv(file.Name, input, token), token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    failures.Add($"{file.Name}: {ex.Message}");
                }
                RefreshTables();
            }

            _status.Text = failures.Count == 0
                ? $"Loaded {session.Tables.Count:N0} CSV table(s)."
                : $"Some files could not be loaded:\n{string.Join("\n", failures)}";
            UpdateRunButton();
        }
        catch (OperationCanceledException)
        {
            _status.Text = "Loading cancelled.";
        }
        finally
        {
            EndOperation();
        }
    }

    private async Task RunQueryAsync()
    {
        var session = _session;
        if (session is null || _isBusy) return;
        string query = _query.Text ?? string.Empty;
        BeginOperation();

        string? resultPath = null;
        CsvSqlQueryResult result;
        try
        {
            resultPath = _createResultPath();
            var token = _operationCancellation!.Token;
            _status.Text = "Running query…";
            result = await Task.Run(() =>
            {
                using var output = new FileStream(resultPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                return session.ExecuteToCsv(query, output, token);
            }, token);
        }
        catch (OperationCanceledException)
        {
            _status.Text = "Query cancelled.";
            if (resultPath is not null) _status.Text += DeletePartialResult(resultPath);
            return;
        }
        catch (Exception ex)
        {
            _status.Text = $"Query failed: {ex.Message}";
            if (resultPath is not null) _status.Text += DeletePartialResult(resultPath);
            return;
        }
        finally
        {
            EndOperation();
        }

        string completedPath = resultPath!;
        _lastResultPath = completedPath;
        _saveButton.IsEnabled = true;
        try
        {
            await _openResult(completedPath);
            _status.Text = $"Returned {result.RowCount:N0} row(s), {result.ColumnCount:N0} column(s). Opened in a new tab.";
        }
        catch (Exception ex)
        {
            _status.Text = $"Query returned {result.RowCount:N0} row(s), but the new tab could not be opened: {ex.Message}";
        }
    }

    private async Task SaveResultsAsync()
    {
        string? resultPath = _lastResultPath;
        if (resultPath is null || _isBusy) return;
        BeginOperation();
        try
        {
            _status.Text = await _saveResult(resultPath) ?? "Save cancelled.";
        }
        catch (Exception ex)
        {
            _status.Text = $"Could not save SQL results: {ex.Message}";
        }
        finally
        {
            EndOperation();
        }
    }

    private async void OnQueryKeyDown(object? sender, KeyEventArgs e)
    {
        var commandModifier = Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;
        if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(commandModifier))
        {
            e.Handled = true;
            await RunQueryAsync();
        }
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (!_isBusy) return;
        e.Cancel = true;
        CancelCurrentOperation();
    }

    private void CancelCurrentOperation()
    {
        _operationCancellation?.Cancel();
        _status.Text = "Cancelling…";
    }

    private void BeginOperation()
    {
        _operationCancellation?.Dispose();
        _operationCancellation = new CancellationTokenSource();
        _isBusy = true;
        _addFilesButton.IsEnabled = false;
        _runButton.IsEnabled = false;
        _saveButton.IsEnabled = false;
        _cancelButton.IsVisible = true;
    }

    private void EndOperation()
    {
        _operationCancellation?.Dispose();
        _operationCancellation = null;
        _isBusy = false;
        _addFilesButton.IsEnabled = true;
        _runButton.IsEnabled = _session is not null;
        _saveButton.IsEnabled = _lastResultPath is not null;
        _cancelButton.IsVisible = false;
    }

    private void UpdateRunButton() => _runButton.IsEnabled = _session is not null && !_isBusy;

    private void RefreshTables()
    {
        _tables.Items.Clear();
        if (_session is null) return;
        foreach (var table in _session.Tables)
            _tables.Items.Add($"{table.Name}  —  {table.RowCount:N0} rows × {table.ColumnCount:N0} columns");
    }

    private static string QuoteIdentifier(string value) => $"\"{value.Replace("\"", "\"\"")}\"";

    private static string DeletePartialResult(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
            return string.Empty;
        }
        catch (IOException ex)
        {
            return $" The partial result file could not be deleted: {ex.Message}";
        }
        catch (UnauthorizedAccessException ex)
        {
            return $" The partial result file could not be deleted: {ex.Message}";
        }
    }
}
