using System.Collections.ObjectModel;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using MagicCSV.App.Services;

namespace MagicCSV.App.ViewModels;

public partial class MainWindowViewModel : ViewModelBase, IDisposable
{
    private readonly IFileDialogService? _files;

    [ObservableProperty]
    public partial MainViewModel ActiveDocument { get; private set; }

    public ObservableCollection<DocumentTabViewModel> Documents { get; } = [];

    public string Title => ActiveDocument.Title;

    public MainWindowViewModel() : this(null) { }

    public MainWindowViewModel(IFileDialogService? files)
    {
        _files = files;
        ActiveDocument = CreateDocument();
        AddDocument(ActiveDocument, activate: true);
    }

    partial void OnActiveDocumentChanged(MainViewModel value)
    {
        OnPropertyChanged(nameof(Title));
    }

    private MainViewModel CreateDocument()
    {
        var document = new MainViewModel(_files)
        {
            NewDocumentRequested = CreateNewTab,
            OpenDocumentRequested = OpenInNewTabAsync,
        };
        document.PropertyChanged += (_, e) =>
        {
            if (ReferenceEquals(document, ActiveDocument) && e.PropertyName is nameof(MainViewModel.Title) or nameof(MainViewModel.FileName) or nameof(MainViewModel.IsDirty))
                OnPropertyChanged(nameof(Title));
        };
        return document;
    }

    private void CreateNewTab()
    {
        var document = CreateDocument();
        AddDocument(document, activate: true);
    }

    private async Task OpenInNewTabAsync(IStorageFile file)
    {
        ActiveDocument.StatusText = $"Opening {file.Name}...";
        var document = CreateDocument();
        if (!await document.OpenFileAsync(file))
        {
            ActiveDocument.StatusText = document.StatusText;
            return;
        }

        AddDocument(document, activate: true);
    }

    private void AddDocument(MainViewModel document, bool activate)
    {
        var tab = new DocumentTabViewModel(document, Activate, Close, () => Documents.Count > 1 && !document.IsDirty);
        Documents.Add(tab);
        foreach (var item in Documents)
            item.NotifyCloseAvailabilityChanged();
        if (activate) Activate(tab);
        else tab.SetActive(false);
    }

    private void Activate(DocumentTabViewModel tab)
    {
        if (!Documents.Contains(tab)) return;
        foreach (var item in Documents)
            item.SetActive(ReferenceEquals(item, tab));
        ActiveDocument = tab.Document;
    }

    private void Close(DocumentTabViewModel tab)
    {
        if (Documents.Count <= 1 || tab.Document.IsDirty || tab.Document.IsBusy) return;
        int index = Documents.IndexOf(tab);
        bool wasActive = ReferenceEquals(tab.Document, ActiveDocument);
        Documents.Remove(tab);
        tab.Document.Dispose();
        foreach (var item in Documents)
            item.NotifyCloseAvailabilityChanged();
        if (wasActive)
            Activate(Documents[Math.Min(index, Documents.Count - 1)]);
    }

    public void Dispose()
    {
        foreach (var tab in Documents)
            tab.Document.Dispose();
    }
}

public sealed partial class DocumentTabViewModel : ViewModelBase
{
    private readonly Action<DocumentTabViewModel> _activate;
    private readonly Action<DocumentTabViewModel> _close;
    private readonly Func<bool> _canClose;
    private bool _isActive;

    public MainViewModel Document { get; }
    public string Header => $"{Document.FileName}{(Document.IsDirty ? " •" : string.Empty)}";
    public bool CanClose => _canClose() && !Document.IsBusy;

    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive && !value)
            {
                OnPropertyChanged(nameof(IsActive));
                return;
            }
            if (!SetProperty(ref _isActive, value) || !value) return;
            _activate(this);
        }
    }

    public DocumentTabViewModel(MainViewModel document, Action<DocumentTabViewModel> activate, Action<DocumentTabViewModel> close, Func<bool> canClose)
    {
        Document = document;
        _activate = activate;
        _close = close;
        _canClose = canClose;
        Document.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.FileName) or nameof(MainViewModel.IsDirty) or nameof(MainViewModel.IsBusy))
            {
                OnPropertyChanged(nameof(Header));
                OnPropertyChanged(nameof(CanClose));
                CloseCommand.NotifyCanExecuteChanged();
            }
        };
    }

    public void SetActive(bool value) => SetProperty(ref _isActive, value, nameof(IsActive));

    public void NotifyCloseAvailabilityChanged()
    {
        OnPropertyChanged(nameof(CanClose));
        CloseCommand.NotifyCanExecuteChanged();
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand(CanExecute = nameof(CanClose))]
    private void Close() => _close(this);
}
