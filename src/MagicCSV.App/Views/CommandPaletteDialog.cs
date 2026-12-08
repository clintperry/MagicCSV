using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MagicCSV.Core;

namespace MagicCSV.App.Views;

public sealed record CommandPaletteAction(
    string Title,
    string Shortcut,
    string SearchTerms,
    bool IsEnabled,
    Func<Task> Execute);

public sealed class CommandPaletteDialog : Window
{
    private readonly IReadOnlyList<CommandPaletteAction> _actions;
    private readonly TextBox _search = new() { PlaceholderText = "Type an action name or shortcut…" };
    private readonly ListBox _results = new();
    private readonly TextBlock _empty = new() { Text = "No matching actions", Opacity = 0.7, IsVisible = false };

    public CommandPaletteDialog(IReadOnlyList<CommandPaletteAction> actions)
    {
        _actions = actions;
        Title = "Command Palette";
        Width = 620;
        Height = 500;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _search.TextChanged += (_, _) => UpdateResults();
        _search.KeyDown += OnSearchKeyDown;
        _results.KeyDown += OnResultsKeyDown;
        _results.DoubleTapped += (_, _) => AcceptSelection();

        Content = new StackPanel
        {
            Margin = new Thickness(14),
            Spacing = 8,
            Children =
            {
                _search,
                _results,
                _empty,
                new TextBlock { Text = "Enter to run · Up/Down to navigate · Esc to close", Opacity = 0.65, FontSize = 12 },
            },
        };
        _results.Height = 400;

        Opened += (_, _) =>
        {
            UpdateResults();
            _search.Focus();
        };
    }

    private void UpdateResults()
    {
        string query = _search.Text ?? string.Empty;
        var matches = _actions
            .Select(action => (Action: action, Score: FuzzyMatcher.Score(query, $"{action.Title} {action.Shortcut} {action.SearchTerms}")))
            .Where(item => item.Score is not null)
            .OrderBy(item => item.Score)
            .ThenBy(item => item.Action.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select(item => item.Action)
            .ToList();

        _results.Items.Clear();
        foreach (var action in matches)
        {
            var title = new TextBlock { Text = action.Title, VerticalAlignment = VerticalAlignment.Center };
            var shortcut = new TextBlock
            {
                Text = action.Shortcut,
                Opacity = 0.65,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 16, Children = { title, shortcut } };
            Grid.SetColumn(shortcut, 1);
            _results.Items.Add(new ListBoxItem
            {
                Content = row,
                Tag = action,
                IsEnabled = action.IsEnabled,
                Padding = new Thickness(8, 5),
            });
        }

        _empty.IsVisible = matches.Count == 0;
        _results.SelectedIndex = matches.FindIndex(action => action.IsEnabled);
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down)
        {
            MoveSelection(1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            MoveSelection(-1);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            AcceptSelection();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Close(null);
            e.Handled = true;
        }
    }

    private void MoveSelection(int direction)
    {
        int index = _results.SelectedIndex;
        while (true)
        {
            index += direction;
            if (index < 0 || index >= _results.Items.Count) return;
            if (_results.Items[index] is ListBoxItem { IsEnabled: true })
            {
                _results.SelectedIndex = index;
                return;
            }
        }
    }

    private void OnResultsKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            AcceptSelection();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Close(null);
            e.Handled = true;
        }
    }

    private void AcceptSelection()
    {
        if (_results.SelectedItem is ListBoxItem { Tag: CommandPaletteAction { IsEnabled: true } action })
            Close(action);
    }
}
