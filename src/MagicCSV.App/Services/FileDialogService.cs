using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace MagicCSV.App.Services;

public sealed class FileDialogService(TopLevel topLevel) : IFileDialogService
{
    private static readonly FilePickerFileType[] CsvTypes =
    [
        new("CSV files") { Patterns = ["*.csv"], MimeTypes = ["text/csv"], AppleUniformTypeIdentifiers = ["public.comma-separated-values-text"] },
        new("Tab separated") { Patterns = ["*.tsv", "*.tab"], MimeTypes = ["text/tab-separated-values"] },
        new("Text files") { Patterns = ["*.txt"], MimeTypes = ["text/plain"] },
        FilePickerFileTypes.All,
    ];

    public async Task<IStorageFile?> OpenCsvAsync()
    {
        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open CSV",
            AllowMultiple = false,
            FileTypeFilter = CsvTypes,
        });
        return files.Count > 0 ? files[0] : null;
    }

    public async Task<IReadOnlyList<IStorageFile>> OpenCsvFilesAsync(string title)
    {
        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = true,
            FileTypeFilter = CsvTypes,
        });
        return files;
    }

    public Task<IStorageFile?> GetFileFromPathAsync(string path) =>
        topLevel.StorageProvider.TryGetFileFromPathAsync(path);

    public async Task<IStorageFolder?> PickOutputFolderAsync()
    {
        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose a folder for the split CSV files",
            AllowMultiple = false,
        });
        return folders.Count > 0 ? folders[0] : null;
    }

    public Task<IStorageFile?> SaveCsvAsync(string suggestedName) =>
        topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save CSV",
            SuggestedFileName = suggestedName,
            DefaultExtension = "csv",
            FileTypeChoices = CsvTypes,
            ShowOverwritePrompt = true,
        });
}
