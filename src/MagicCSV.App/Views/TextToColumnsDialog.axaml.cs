using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MagicCSV.Core;

namespace MagicCSV.App.Views;

/// <summary>Result of the Text to Columns dialog.</summary>
public sealed record TextToColumnsRequest(TextToColumnsOptions Options, bool SplitHeader);

/// <summary>
/// Excel style "Convert Text to Columns" wizard on one page: choose delimiters or fixed-width
/// breaks and see a live preview of the split. Returns a <see cref="TextToColumnsRequest"/> or null.
/// </summary>
public partial class TextToColumnsDialog : Window
{
    private const int PreviewRows = 25;
    private readonly string _header;
    private readonly IReadOnlyList<string> _sample;

    public TextToColumnsDialog() : this("Column", []) { }

    public TextToColumnsDialog(string header, IReadOnlyList<string> sample)
    {
        InitializeComponent();
        _header = header;
        _sample = sample;
        IntroText.Text = $"Split the values in \"{header}\" into several columns. New columns are inserted to the right, so no existing data is overwritten.";

        DelimitedRadio.IsCheckedChanged += (_, _) => OnModeChanged();
        foreach (var box in new[] { TabBox, SemicolonBox, CommaBox, SpaceBox, OtherBox, ConsecutiveBox, TrimBox, SplitHeaderBox })
            box.IsCheckedChanged += (_, _) => UpdatePreview();
        OtherText.TextChanged += (_, _) =>
        {
            if (!string.IsNullOrEmpty(OtherText.Text)) OtherBox.IsChecked = true;
            UpdatePreview();
        };
        BreaksText.TextChanged += (_, _) => UpdatePreview();
        QualifierBox.SelectionChanged += (_, _) => UpdatePreview();

        OkButton.Click += (_, _) => Close(new TextToColumnsRequest(Options, SplitHeaderBox.IsChecked == true));
        CancelButton.Click += (_, _) => Close(null);

        // Pre-select the delimiter that best fits the data.
        var guess = CsvParser.DetectDelimiter(string.Join('\n', sample.Take(PreviewRows)));
        bool guessUsed = sample.Any(s => s.Contains(guess));
        CommaBox.IsChecked = !guessUsed || guess == ',';
        SemicolonBox.IsChecked = guessUsed && guess == ';';
        TabBox.IsChecked = guessUsed && guess == '\t';
        if (guessUsed && guess == '|') { OtherBox.IsChecked = true; OtherText.Text = "|"; }
        if (!sample.Any(s => s.Contains(',')) && !guessUsed && sample.Any(s => s.Contains(' ')))
        {
            CommaBox.IsChecked = false;
            SpaceBox.IsChecked = true;
        }

        UpdatePreview();
    }

    private TextToColumnsOptions Options
    {
        get
        {
            var delimiters = new HashSet<char>();
            if (TabBox.IsChecked == true) delimiters.Add('\t');
            if (SemicolonBox.IsChecked == true) delimiters.Add(';');
            if (CommaBox.IsChecked == true) delimiters.Add(',');
            if (SpaceBox.IsChecked == true) delimiters.Add(' ');
            if (OtherBox.IsChecked == true && !string.IsNullOrEmpty(OtherText.Text))
                foreach (var ch in OtherText.Text) delimiters.Add(ch);

            var breaks = (BreaksText.Text ?? string.Empty)
                .Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries)
                .Select(s => int.TryParse(s, out var n) ? n : 0)
                .Where(n => n > 0)
                .ToList();

            return new TextToColumnsOptions
            {
                Mode = FixedRadio.IsChecked == true ? SplitMode.FixedWidth : SplitMode.Delimited,
                Delimiters = delimiters,
                TreatConsecutiveDelimitersAsOne = ConsecutiveBox.IsChecked == true,
                TextQualifier = QualifierBox.SelectedIndex switch { 0 => '"', 1 => '\'', _ => null },
                ColumnBreaks = breaks,
                TrimWhitespace = TrimBox.IsChecked == true,
            };
        }
    }

    private void OnModeChanged()
    {
        bool delimited = DelimitedRadio.IsChecked == true;
        DelimitedPanel.IsVisible = delimited;
        FixedPanel.IsVisible = !delimited;
        // Fixed-width data is usually padded with spaces.
        TrimBox.IsChecked = !delimited;
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        if (PreviewGrid is null) return;
        var options = Options;
        var header = SplitHeaderBox.IsChecked == true ? TextToColumns.Split(_header, options) : [_header];
        var rows = _sample.Take(PreviewRows).Select(s => TextToColumns.Split(s, options)).ToList();
        int width = Math.Max(header.Length, rows.Count == 0 ? 1 : rows.Max(r => r.Length));

        PreviewGrid.Children.Clear();
        PreviewGrid.ColumnDefinitions.Clear();
        PreviewGrid.RowDefinitions.Clear();
        for (int c = 0; c < width; c++)
            PreviewGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        for (int r = 0; r <= rows.Count; r++)
            PreviewGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        for (int c = 0; c < width; c++)
        {
            string text = c < header.Length && header[c].Length > 0 ? header[c] : c == 0 ? _header : $"{_header} ({c + 1})";
            AddCell(0, c, text, bold: true);
        }
        for (int r = 0; r < rows.Count; r++)
            for (int c = 0; c < rows[r].Length; c++)
                AddCell(r + 1, c, rows[r][c], bold: false);

        OkButton.IsEnabled = options.Mode == SplitMode.FixedWidth ? options.ColumnBreaks.Count > 0 : options.Delimiters.Count > 0;
    }

    private void AddCell(int row, int column, string text, bool bold)
    {
        var cell = new Border
        {
            BorderThickness = new Thickness(0, 0, 1, 1),
            Padding = new Thickness(6, 2),
            Child = new TextBlock
            {
                Text = text,
                FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
                MaxWidth = 220,
                TextTrimming = TextTrimming.CharacterEllipsis,
            },
        };
        cell.Bind(Border.BorderBrushProperty, cell.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        Grid.SetRow(cell, row);
        Grid.SetColumn(cell, column);
        PreviewGrid.Children.Add(cell);
    }
}
