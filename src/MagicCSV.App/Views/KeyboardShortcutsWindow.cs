using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace MagicCSV.App.Views;

/// <summary>Help > Keyboard Shortcuts: every shortcut, spelled for this platform (Cmd on macOS, Ctrl elsewhere).</summary>
public sealed class KeyboardShortcutsWindow : Window
{
    public KeyboardShortcutsWindow() : this(OperatingSystem.IsMacOS()) { }

    public KeyboardShortcutsWindow(bool mac)
    {
        Title = "Keyboard Shortcuts";
        Width = 520;
        Height = 620;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        string cmd = mac ? "Cmd" : "Ctrl";
        string K(string keys) => keys.Replace("Cmd", cmd);

        var sections = new (string Title, (string Action, string Keys)[] Items)[]
        {
            ("File", [
                ("New", K("Cmd+N")),
                ("Open", K("Cmd+O")),
                ("Save", K("Cmd+S")),
                ("Save As", K("Cmd+Shift+S")),
                ("Close tab", K("Cmd+W")),
                ("Next / previous tab", $"Ctrl+Tab / Ctrl+Shift+Tab, {cmd}+PageDown / {cmd}+PageUp"),
                ("Command palette", K("Cmd+Shift+P")),
            ]),
            ("Edit", [
                ("Undo", K("Cmd+Z")),
                ("Redo", mac ? "Cmd+Shift+Z" : "Ctrl+Y or Ctrl+Shift+Z"),
                ("Cut / Copy / Paste", K("Cmd+X / Cmd+C / Cmd+V")),
                ("Edit the active cell", "F2, or start typing"),
                ("Clear the selected cells", mac ? "Delete" : "Delete or Backspace"),
                ("Insert row below", K("Cmd+Shift+Enter")),
            ]),
            ("Find", [
                ("Find", K("Cmd+F")),
                ("Find next", mac ? "Cmd+G, or Enter in the find bar" : "F3, Ctrl+G, or Enter in the find bar"),
                ("Find previous", mac ? "Cmd+Shift+G, or Shift+Enter" : "Shift+F3, Ctrl+Shift+G, or Shift+Enter"),
                ("Close the find bar", "Esc"),
                ("Find and Replace", mac ? "Cmd+Option+F" : "Ctrl+H"),
            ]),
            ("Select and move", [
                ("Select all", K("Cmd+A or Cmd+Shift+Space")),
                ("Extend the selection one cell", "Shift+Arrow"),
                ("Extend the selection to the end of the data", K("Cmd+Shift+Arrow") + (mac ? " (or Ctrl+Shift+Arrow)" : "")),
                ("Jump to the end of the data", K("Cmd+Arrow")),
                ("Go to the first / last data cell", mac ? "Cmd+Fn+Left / Cmd+Fn+Right" : "Ctrl+Home / Ctrl+End"),
                ("Select the row / column", "Shift+Space / Ctrl+Space"),
                ("Fill down beside data", "Double-click the fill handle (the square at the selection's corner)"),
            ]),
            ("Data", [
                ("Filter the active column", K("Cmd+Shift+L")),
            ]),
        };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(16) };
        int row = 0;
        foreach (var (title, items) in sections)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var header = new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, row == 0 ? 0 : 12, 0, 4) };
            Grid.SetRow(header, row++);
            Grid.SetColumnSpan(header, 2);
            grid.Children.Add(header);
            foreach (var (action, keys) in items)
            {
                grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                var name = new TextBlock { Text = action, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 16, 2) };
                var shortcut = new TextBlock
                {
                    Text = keys, TextWrapping = TextWrapping.Wrap, MaxWidth = 240, Margin = new Thickness(0, 2),
                    Foreground = Brushes.Gray, HorizontalAlignment = HorizontalAlignment.Right, TextAlignment = TextAlignment.Right,
                };
                Grid.SetRow(name, row);
                Grid.SetRow(shortcut, row++);
                Grid.SetColumn(shortcut, 1);
                grid.Children.Add(name);
                grid.Children.Add(shortcut);
            }
        }

        var close = new Button { Content = "Close", MinWidth = 80, IsDefault = true, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        close.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(16, 0, 16, 16), Children = { close } };
        DockPanel.SetDock(buttons, Dock.Bottom);

        Content = new DockPanel { Children = { buttons, new ScrollViewer { Content = grid } } };
    }
}
