using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MagicCSV.App.ViewModels;
using MagicCSV.Core;

namespace MagicCSV.App.Views;

public sealed class CsvDiffViewerWindow : Window
{
    private readonly MainViewModel _leftDocument;
    private readonly MainViewModel _rightDocument;
    private readonly SheetView _leftSheet = new() { ComparisonMode = true };
    private readonly SheetView _rightSheet = new() { ComparisonMode = true };

    public CsvDiffViewerWindow(MainViewModel leftDocument, MainViewModel rightDocument)
    {
        _leftDocument = leftDocument;
        _rightDocument = rightDocument;
        var diff = new CsvPositionDiff(
            leftDocument.DataRowCount,
            leftDocument.DataColumnCount,
            leftDocument.Columns.ToArray(),
            leftDocument.TryGetDocumentCell,
            rightDocument.DataRowCount,
            rightDocument.DataColumnCount,
            rightDocument.Columns.ToArray(),
            rightDocument.TryGetDocumentCell);

        _leftSheet.ComparisonRowCount = diff.RowCount;
        _rightSheet.ComparisonRowCount = diff.RowCount;
        _leftSheet.DifferentCell = (row, column) => diff.IsCellDifferent(row, column) == true;
        _rightSheet.DifferentCell = _leftSheet.DifferentCell;
        _leftSheet.DifferentHeader = diff.IsHeaderDifferent;
        _rightSheet.DifferentHeader = diff.IsHeaderDifferent;
        _leftSheet.DifferentRow = diff.IsRowAddedOrRemoved;
        _rightSheet.DifferentRow = diff.IsRowAddedOrRemoved;
        _leftSheet.ViewModel = leftDocument;
        _rightSheet.ViewModel = rightDocument;

        _leftSheet.ViewportChanged += SyncRightViewport;
        _rightSheet.ViewportChanged += SyncLeftViewport;
        _leftDocument.SheetChanged += OnSourceChanged;
        _rightDocument.SheetChanged += OnSourceChanged;
        Closed += (_, _) =>
        {
            _leftSheet.ViewportChanged -= SyncRightViewport;
            _rightSheet.ViewportChanged -= SyncLeftViewport;
            _leftDocument.SheetChanged -= OnSourceChanged;
            _rightDocument.SheetChanged -= OnSourceChanged;
        };

        Title = $"CSV Diff — {leftDocument.FileName} vs {rightDocument.FileName}";
        Width = 1320;
        Height = 780;
        MinWidth = 840;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var paneGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            RowDefinitions = new RowDefinitions("Auto,*"),
        };
        AddPaneHeader(paneGrid, 0, leftDocument.FileName);
        AddPaneHeader(paneGrid, 1, rightDocument.FileName);
        Grid.SetRow(_leftSheet, 1);
        Grid.SetColumn(_leftSheet, 0);
        Grid.SetRow(_rightSheet, 1);
        Grid.SetColumn(_rightSheet, 1);
        paneGrid.Children.Add(_leftSheet);
        paneGrid.Children.Add(_rightSheet);

        var legend = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(12, 8),
            Children =
            {
                new Border
                {
                    Width = 16,
                    Height = 16,
                    Background = new SolidColorBrush(Color.FromRgb(255, 214, 143), 0.75),
                    BorderBrush = Brushes.Gray,
                    BorderThickness = new Thickness(1),
                },
                new TextBlock { Text = "Different cells, headers, or added/removed rows", VerticalAlignment = VerticalAlignment.Center },
                new TextBlock
                {
                    Text = "Position-aligned; sorting and filters are ignored.",
                    Margin = new Thickness(18, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                },
            },
        };

        var legendBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = new SolidColorBrush(Colors.Gray, 0.4),
            Child = legend,
        };
        DockPanel.SetDock(legendBorder, Dock.Top);
        Content = new DockPanel { Children = { legendBorder, paneGrid } };
    }

    private static void AddPaneHeader(Grid grid, int column, string fileName)
    {
        var header = new Border
        {
            Padding = new Thickness(10, 7),
            Background = new SolidColorBrush(Colors.Gray, 0.15),
            BorderBrush = new SolidColorBrush(Colors.Gray, 0.35),
            BorderThickness = new Thickness(0, 0, 1, 1),
            Child = new TextBlock
            {
                Text = fileName,
                FontWeight = FontWeight.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            },
        };
        Grid.SetColumn(header, column);
        grid.Children.Add(header);
    }

    private void SyncRightViewport(int row, int column) => _rightSheet.SetViewport(row, column);

    private void SyncLeftViewport(int row, int column) => _leftSheet.SetViewport(row, column);

    private void OnSourceChanged(object? sender, EventArgs e)
    {
        _leftSheet.RefreshComparison();
        _rightSheet.RefreshComparison();
    }
}
