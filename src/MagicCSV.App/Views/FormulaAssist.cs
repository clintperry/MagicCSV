using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using MagicCSV.Core.Formulas;

namespace MagicCSV.App.Views;

/// <summary>
/// Excel style inline help for whichever text box a formula is being typed in (the cell editor or
/// the formula bar): a list of matching functions while a name is typed (Tab or double-click inserts
/// it, Up/Down choose, Esc closes), and a tip with the function's arguments, the current one in bold.
/// </summary>
public sealed class FormulaAssist
{
    private const int MaxVisibleItems = 8;

    private readonly Popup _popup;
    private readonly ListBox _list;
    private readonly TextBlock _signature;
    private readonly TextBlock _description;
    private TextBox? _box;
    private FormulaContext _context = FormulaContext.None;

    /// <summary>Esc hides the help until the text changes again.</summary>
    private string? _dismissedText;

    public FormulaAssist(Popup popup)
    {
        _popup = popup;
        _popup.Placement = PlacementMode.BottomEdgeAlignedLeft;
        _popup.IsLightDismissEnabled = false;

        _signature = new TextBlock { TextWrapping = TextWrapping.Wrap };
        _description = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 2, 0, 0) };
        _list = new ListBox
        {
            Focusable = false,
            MaxHeight = 0, // set per update
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Margin = new Thickness(-6, -4, -6, 4),
        };
        _list.Classes.Add("formulaSuggestions");
        _list.SelectionChanged += (_, _) => ShowSelectedDescription();
        _list.DoubleTapped += (_, e) => { Accept(); e.Handled = true; };

        var border = new Border
        {
            Child = new StackPanel { Children = { _list, _signature, _description } },
            Padding = new Thickness(8, 5),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            MaxWidth = 460,
            MinWidth = 220,
            BoxShadow = BoxShadows.Parse("0 2 8 0 #40000000"),
        };
        border.Bind(Border.BackgroundProperty, border.GetResourceObservable("SystemControlBackgroundAltHighBrush"));
        border.Bind(Border.BorderBrushProperty, border.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        border.Bind(TextBlock.FontSizeProperty, border.GetResourceObservable("GridFontSize"));
        _popup.Child = border;
    }

    /// <summary>True while the function list is showing (so Tab, Up and Down belong to it).</summary>
    public bool IsListOpen => _popup.IsOpen && _list.IsVisible;

    public void Attach(TextBox box)
    {
        if (ReferenceEquals(box, _box)) return;
        Detach();
        _box = box;
        _dismissedText = null;
        box.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        box.PropertyChanged += OnBoxPropertyChanged;
        box.LostFocus += OnLostFocus;
        Update();
    }

    public void Detach()
    {
        if (_box is { } box)
        {
            box.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
            box.PropertyChanged -= OnBoxPropertyChanged;
            box.LostFocus -= OnLostFocus;
        }
        _box = null;
        _popup.IsOpen = false;
    }

    private void OnLostFocus(object? sender, RoutedEventArgs e) => _popup.IsOpen = false;

    private void OnBoxPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TextBox.TextProperty || e.Property == TextBox.CaretIndexProperty)
            Update();
    }

    private void Update()
    {
        if (_box is not { } box) return;
        var text = box.Text ?? string.Empty;
        if (_dismissedText is not null && _dismissedText != text) _dismissedText = null;

        _context = _dismissedText is null ? FormulaHelp.Analyze(text, box.CaretIndex) : FormulaContext.None;

        if (_context.Suggestions.Count > 0)
        {
            var previous = (_list.SelectedItem as ListBoxItem)?.Tag as FunctionHelp;
            _list.ItemsSource = _context.Suggestions.Select(f => new ListBoxItem
            {
                Content = f.Name,
                Tag = f,
                Padding = new Thickness(6, 2),
                MinHeight = 0,
            }).ToList();
            int keep = previous is null ? 0 : Math.Max(0, _context.Suggestions.ToList().FindIndex(f => f.Name == previous.Name));
            _list.SelectedIndex = keep;
            _list.IsVisible = true;
            _list.MaxHeight = MaxVisibleItems * (_box.FontSize * 1.4 + 4) + 4;
            ShowSelectedDescription();
        }
        else if (_context.Function is { } function)
        {
            _list.IsVisible = false;
            _list.ItemsSource = null;
            ShowSignature(function, function.ArgumentFor(_context.ArgumentIndex));
            _description.Text = function.Description;
        }
        else
        {
            _popup.IsOpen = false;
            return;
        }

        _popup.PlacementTarget = box;
        _popup.IsOpen = box.IsKeyboardFocusWithin;
    }

    /// <summary>While choosing from the list, show the highlighted function's arguments and description.</summary>
    private void ShowSelectedDescription()
    {
        if ((_list.SelectedItem as ListBoxItem)?.Tag is FunctionHelp f)
        {
            ShowSignature(f, -1);
            _description.Text = f.Description;
            _list.ScrollIntoView(_list.SelectedIndex);
        }
    }

    private void ShowSignature(FunctionHelp function, int current)
    {
        _signature.Inlines ??= [];
        var inlines = _signature.Inlines;
        inlines.Clear();
        inlines.Add(new Run(function.Name + "("));
        for (int i = 0; i < function.Arguments.Count; i++)
        {
            if (i > 0) inlines.Add(new Run(", "));
            var run = new Run(function.Arguments[i]);
            if (i == current) run.FontWeight = FontWeight.Bold;
            inlines.Add(run);
        }
        inlines.Add(new Run(")"));
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_popup.IsOpen) return;

        if (e.Key == Key.Escape)
        {
            // First Esc closes the help; the next one reaches the editor (cancel / revert).
            _dismissedText = _box?.Text ?? string.Empty;
            _popup.IsOpen = false;
            e.Handled = true;
            return;
        }

        if (!IsListOpen || e.KeyModifiers != KeyModifiers.None) return;
        int count = _list.ItemCount;
        switch (e.Key)
        {
            case Key.Down:
                _list.SelectedIndex = (_list.SelectedIndex + 1) % count;
                e.Handled = true;
                break;
            case Key.Up:
                _list.SelectedIndex = (_list.SelectedIndex - 1 + count) % count;
                e.Handled = true;
                break;
            case Key.Tab:
                Accept();
                e.Handled = true;
                break;
        }
    }

    /// <summary>Replaces the partly typed name with the chosen function and an opening parenthesis.</summary>
    private void Accept()
    {
        if (_box is not { } box || (_list.SelectedItem as ListBoxItem)?.Tag is not FunctionHelp f || _context.PrefixStart < 0) return;
        var text = box.Text ?? string.Empty;
        int start = _context.PrefixStart;
        int end = Math.Min(start + _context.Prefix.Length, text.Length);

        string insert = f.Arguments.Count > 0 ? f.Name + "("
            : f.Name is "TRUE" or "FALSE" ? f.Name
            : f.Name + "()";
        box.Text = string.Concat(text.AsSpan(0, start), insert, text.AsSpan(end));
        box.CaretIndex = start + insert.Length;
        Update();
    }
}
