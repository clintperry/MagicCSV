using Avalonia.Controls;
using Avalonia.Data;

namespace MagicCSV.App.Views;

/// <summary>
/// A text column whose cells show one value and edit another: the grid shows a formula's
/// result (<see cref="DisplayBinding"/>) and the editor shows the formula itself (<see cref="DataGridBoundColumn.Binding"/>).
/// </summary>
public sealed class FormulaTextColumn : DataGridTextColumn
{
    public BindingBase? DisplayBinding { get; set; }

    protected override Control GenerateElement(DataGridCell cell, object dataItem)
    {
        var element = base.GenerateElement(cell, dataItem);
        if (DisplayBinding is not null && element is TextBlock text)
            text.Bind(TextBlock.TextProperty, DisplayBinding);
        return element;
    }
}
