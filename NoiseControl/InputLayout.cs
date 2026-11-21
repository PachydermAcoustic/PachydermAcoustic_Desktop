using Eto.Drawing;
using Eto.Forms;

namespace Pachyderm.Desktop.Noise;

internal static class InputLayout
{
    internal static void UseNumericInput(Control control)
    {
#if WINDOWS
        // Numeric fields use invariant number entry. Keep them out of the native
        // text-composition focus path implicated by TextStore.OnLayoutUpdated.
        if (control.ControlObject is System.Windows.DependencyObject nativeControl)
            System.Windows.Input.InputMethod.SetIsInputMethodEnabled(nativeControl, false);
#endif
    }

    internal static TableLayout Horizontal(params Control[] controls) =>
        new()
        {
            Spacing = new Size(8, 4),
            Rows =
            {
                new TableRow(controls.Select(control => new TableCell(control))
                    .Append(new TableCell(null, true)).ToArray())
            }
        };

    internal static TableLayout Row(Label label, Control input)
    {
        label.Width = 160;
        label.Wrap = WrapMode.Word;
        label.VerticalAlignment = VerticalAlignment.Center;
        return new TableLayout
        {
            Spacing = new Size(8, 4),
            Rows = { new TableRow(label, input, new TableCell(null, true)) }
        };
    }

    internal static TableLayout Row(string caption, Control input) =>
        Row(new Label { Text = caption }, input);
}
