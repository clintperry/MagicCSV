using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using MagicCSV.App.Services;
using MagicCSV.App.ViewModels;
using MagicCSV.App.Views;

namespace MagicCSV.App;

public partial class App : Application
{
    private MainWindow? _mainWindow;
    private MainWindowViewModel? _workspace;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        DisplaySettings.Load();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            var files = new FileDialogService(window);
            _workspace = new MainWindowViewModel(files);
            window.DataContext = _workspace;
            desktop.MainWindow = _mainWindow = window;

            // Windows and Linux "Open with" pass the file paths as command-line arguments.
            string[] paths = desktop.Args?.Where(arg => !arg.StartsWith('-') && File.Exists(arg)).ToArray() ?? [];
            if (paths.Length > 0)
                window.Opened += async (_, _) => await OpenPathsAsync(files, paths);
        }

        // macOS Finder (double-click, Open With, drag onto the Dock icon) sends files through an
        // "open documents" event instead of command-line arguments.
        if (this.TryGetFeature<IActivatableLifetime>() is { } activatable)
            activatable.Activated += OnActivated;

        base.OnFrameworkInitializationCompleted();
    }

    private async void OnActivated(object? sender, ActivatedEventArgs e)
    {
        if (e is not FileActivatedEventArgs { Files: { } items } || _workspace is null) return;
        var files = items.OfType<IStorageFile>().ToList();
        if (files.Count == 0) return;
        _mainWindow?.Activate();
        await _workspace.OpenFilesAsync(files);
    }

    private async Task OpenPathsAsync(FileDialogService files, IEnumerable<string> paths)
    {
        if (_workspace is null) return;
        var opened = new List<IStorageFile>();
        foreach (string path in paths)
        {
            if (await files.GetFileFromPathAsync(Path.GetFullPath(path)) is { } file)
                opened.Add(file);
        }
        await _workspace.OpenFilesAsync(opened);
    }

    private async void OnAboutMenuClick(object? sender, EventArgs e)
    {
        if (_mainWindow is { } owner) await new AboutWindow().ShowDialog(owner);
        else new AboutWindow().Show();
    }

    private void OnFontMenuClick(object? sender, EventArgs e) => _mainWindow?.ShowFontDialog();
}
