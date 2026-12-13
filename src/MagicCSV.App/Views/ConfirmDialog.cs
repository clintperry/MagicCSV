using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace MagicCSV.App.Views;

/// <summary>A small yes/no dialog. ShowDialog returns true when the user confirms.</summary>
public sealed class ConfirmDialog : Window
{
    public ConfirmDialog() : this("Confirm", "Are you sure?", "OK") { }

    public ConfirmDialog(string title, string message, string confirmText, string cancelText = "Cancel")
    {
        Title = title;
        Width = 400;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var confirm = new Button { Content = confirmText, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = cancelText, MinWidth = 80, IsDefault = true, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        cancel.Classes.Add("accent");
        confirm.Click += (_, _) => Close(true);
        cancel.Click += (_, _) => Close(false);

        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 14,
            Children =
            {
                new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { confirm, cancel } },
            },
        };

        Opened += (_, _) => cancel.Focus();
    }
}
