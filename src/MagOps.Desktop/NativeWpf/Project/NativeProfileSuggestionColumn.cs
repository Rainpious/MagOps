using System.Windows;
using Wpf = System.Windows.Controls;

namespace MagOps.Desktop.NativeWpf.Project;

internal sealed class NativeProfileSuggestionColumn(Func<IEnumerable<string>> readChoices) : Wpf.DataGridBoundColumn
{
    protected override FrameworkElement GenerateElement(Wpf.DataGridCell cell, object dataItem)
    {
        var text = new Wpf.TextBlock { VerticalAlignment = VerticalAlignment.Center };
        text.SetBinding(Wpf.TextBlock.TextProperty, Binding);
        return text;
    }

    protected override FrameworkElement GenerateEditingElement(Wpf.DataGridCell cell, object dataItem)
    {
        var editable = new Wpf.ComboBox
        {
            ItemsSource = readChoices(),
            IsEditable = true,
            IsTextSearchEnabled = true,
            StaysOpenOnEdit = true,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        editable.SetBinding(Wpf.ComboBox.TextProperty, Binding);
        return editable;
    }

    protected override object PrepareCellForEdit(FrameworkElement editingElement, RoutedEventArgs editingEventArgs)
    {
        var editable = (Wpf.ComboBox)editingElement;
        editable.ApplyTemplate();
        editable.Focus();
        if (editable.Template.FindName("PART_EditableTextBox", editable) is Wpf.TextBox input)
            input.SelectAll();
        return editable.Text;
    }

    protected override bool CommitCellEdit(FrameworkElement editingElement)
    {
        var editable = (Wpf.ComboBox)editingElement;
        editable.GetBindingExpression(Wpf.ComboBox.TextProperty)?.UpdateSource();
        return !Wpf.Validation.GetHasError(editable);
    }

    protected override void CancelCellEdit(FrameworkElement editingElement, object uneditedValue)
    {
        var editable = (Wpf.ComboBox)editingElement;
        editable.GetBindingExpression(Wpf.ComboBox.TextProperty)?.UpdateTarget();
    }
}
