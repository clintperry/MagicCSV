using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace MagicCSV.App.Views;

public sealed record SplitCsvRequest(int RowsPerChunk, bool RepeatHeader);

public sealed class SplitCsvDialog : Window
{
    private readonly NumericUpDown _rows = new()
    {
        Minimum = 1,
        Maximum = 1_048_576,
        Increment = 10_000,
        Value = 100_000,
        FormatString = "N0",
    };
    private readonly CheckBox _repeatHeader = new() { Content = "Include the header in every part", IsChecked = true };

    public SplitCsvDialog()
    {
        Title = "Split CSV into Chunks";
        Width = 430;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var split = new Button { Content = "Choose Folder…", MinWidth = 110, IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        split.Classes.Add("accent");
        var cancel = new Button { Content = "Cancel", MinWidth = 80, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        split.Click += (_, _) => Close(new SplitCsvRequest((int)(_rows.Value ?? 100_000), _repeatHeader.IsChecked == true));
        cancel.Click += (_, _) => Close(null);

        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = "Maximum data rows per part (the header is not counted):" },
                _rows,
                _repeatHeader,
                new TextBlock { Text = "When unchecked, only the first part includes the header.", Opacity = 0.7, FontSize = 12 },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { split, cancel },
                },
            },
        };
    }
}
