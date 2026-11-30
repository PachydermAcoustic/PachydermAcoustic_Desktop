//'Pachyderm-Acoustic: Geometrical Acoustics for Rhinoceros (GPL)
//'
//'This file is part of Pachyderm-Acoustic.
//'
//'Copyright (c) 2008-2026, Open Research in Acoustical Science and Education, Inc. - a 501(c)3 nonprofit
//'Pachyderm-Acoustic is free software; you can redistribute it and/or modify
//'it under the terms of the GNU General Public License as published
//'by the Free Software Foundation; either version 3 of the License, or
//'(at your option) any later version.
//'Pachyderm-Acoustic is distributed in the hope that it will be useful,
//'but WITHOUT ANY WARRANTY; without even the implied warranty of
//'MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
//'GNU General Public License for more details.
//'
//'You should have received a copy of the GNU General Public
//'License along with Pachyderm-Acoustic; if not, write to the Free Software
//'Foundation, Inc., 675 Mass Ave, Cambridge, MA 02139, USA.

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
