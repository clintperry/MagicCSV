using Avalonia.Platform.Storage;

namespace MagicCSV.App.Services;

/// <summary>
/// Abstraction over the platform file pickers so view models stay UI-agnostic and testable.
/// </summary>
public interface IFileDialogService
{
    Task<IStorageFile?> OpenCsvAsync();
    Task<IReadOnlyList<IStorageFile>> OpenCsvFilesAsync(string title);
    Task<IStorageFile?> GetFileFromPathAsync(string path);
    Task<IStorageFolder?> PickOutputFolderAsync();
    Task<IStorageFile?> SaveCsvAsync(string suggestedName);
}
