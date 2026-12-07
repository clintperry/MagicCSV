using Avalonia.Platform.Storage;

namespace MagicCSV.App.Services;

/// <summary>
/// Abstraction over the platform file pickers so view models stay UI-agnostic and testable.
/// </summary>
public interface IFileDialogService
{
    Task<IStorageFile?> OpenCsvAsync();
    Task<IStorageFile?> SaveCsvAsync(string suggestedName);
}
