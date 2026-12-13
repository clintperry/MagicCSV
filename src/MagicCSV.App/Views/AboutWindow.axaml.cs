using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using MagicCSV.Core;
using MagicCSV.Core.Formulas;

namespace MagicCSV.App.Views;

/// <summary>One row in the About window's feature list.</summary>
public sealed record AboutFeature(string Name, string Description, Geometry Icon);

/// <summary>Help > About MagicCSV, styled like ProtoSim's About window.</summary>
public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        DataContext = this;
    }

    public static string Version
    {
        get
        {
            var assembly = typeof(AboutWindow).Assembly;
            var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrEmpty(informational))
                return informational.Split('+')[0]; // drop the source-revision suffix
            var v = assembly.GetName().Version ?? new Version(1, 0);
            return $"{v.Major}.{v.Minor}" + (v.Build > 0 ? $".{v.Build}" : "");
        }
    }

    /// <summary>"Cmd" on macOS, "Ctrl" elsewhere.</summary>
    private static string CommandKey => System.OperatingSystem.IsMacOS() ? "Cmd" : "Ctrl";

    public IReadOnlyList<AboutFeature> Features { get; } =
    [
        new("Excel-like grid", "Type to edit, copy and paste with Excel, insert and delete rows and columns, right-click header menus.",
            Geometry.Parse("M0,0 H14 V14 H0 Z M1.5,1.5 V4.5 H12.5 V1.5 Z M1.5,6 V12.5 H6 V6 Z M7.5,6 V12.5 H12.5 V6 Z")),
        new("Fill handle", $"Drag the corner of a cell to copy its value, double-click to fill down. Hold {CommandKey} while dragging to fill a series.",
            Geometry.Parse("M0,0 H9 V9 H0 Z M1.5,1.5 V7.5 H7.5 V1.5 Z M10,10 H14 V14 H10 Z")),
        new("Sort and filter", "Dropdowns on every column header. The view changes; the file keeps its order until you choose to apply the sort.",
            Geometry.Parse("M0,0 H14 L8.5,6.5 V13 L5.5,11.5 V6.5 Z")),
        new("Text to Columns", "Split a column by delimiters or fixed widths, with a live preview.",
            Geometry.Parse("M0,0 H6 V14 H0 Z M8,0 H14 V14 H8 Z")),
        new("Formulas", "FIND, SUBSTITUTE, LEFT, MID, UPPER and more, with inline help as you type.",
            Geometry.Parse("M4,0 H10 V1.5 H5.5 V6 H9 V7.5 H5.5 V14 H4 Z")),
        new("Undo and redo", System.OperatingSystem.IsMacOS()
            ? "Cmd+Z and Cmd+Shift+Z for edits, fills, pastes, splits and row or column changes."
            : "Ctrl+Z and Ctrl+Y for edits, fills, pastes, splits and row or column changes.",
            Geometry.Parse("M5,1 L0,5 L5,9 V6.5 C9,6.5 11.5,8 12.5,12 C13.5,6.5 10.5,3.5 5,3.5 Z")),
    ];

    public IReadOnlyList<FunctionHelp> Formulas { get; } = FormulaHelp.All;
    public int FormulaCount => Formulas.Count;

    public string Runtime => $"{RuntimeInformation.FrameworkDescription}, Avalonia {typeof(Window).Assembly.GetName().Version?.ToString(3)}";
    public string OperatingSystem => $"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})";
    public string SettingsPath => AppSettings.DefaultPath;

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
