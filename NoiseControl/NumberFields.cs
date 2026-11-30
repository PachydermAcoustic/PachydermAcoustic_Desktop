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

internal sealed class NumberFields : Panel
{
    private readonly TextBox[] fields;
    private bool loading;
    private string stored = "";
    internal event Action Changed;

    internal static NumberFields Octaves() => new("63", "125", "250", "500", "1k", "2k", "4k", "8k");
    internal static NumberFields Coordinates() => new("X", "Y", "Z");

    internal NumberFields(params string[] labels)
    {
        int fieldWidth = labels.Length switch
        {
            7 or 8 => 43,
            6 => 58,
            _ => 62
        };
        fields = labels.Select(label => new TextBox { Width = fieldWidth, ToolTip = label }).ToArray();
        foreach (var field in fields) InputLayout.UseNumericInput(field);
        var headers = labels.Select(label => new TableCell(new Label
        {
            Text = label,
            TextAlignment = TextAlignment.Center
        }));
        var inputs = fields.Select(field => new TableCell(field));
        var table = new TableLayout { Spacing = new Size(5, 2) };
        table.Rows.Add(new TableRow(headers.Append(new TableCell(null, true)).ToArray()));
        table.Rows.Add(new TableRow(inputs.Append(new TableCell(null, true)).ToArray()));
        Content = table;
        foreach (var field in fields)
            field.TextChanged += (_, _) =>
            {
                if (loading) return;
                stored = fields.All(box => string.IsNullOrWhiteSpace(box.Text)) ? "" :
                    string.Join(" ", fields.Select(box => string.IsNullOrWhiteSpace(box.Text) ? "-" : box.Text.Trim()));
                Changed?.Invoke();
            };
    }

    internal string Text
    {
        get => stored;
        set
        {
            stored = value ?? "";
            var tokens = stored.Split(new[] { ' ', ',', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            loading = true;
            try
            {
                for (int i = 0; i < fields.Length; i++)
                    fields[i].Text = tokens.Length == 1 && fields.Length == 8 ? tokens[0] : tokens.ElementAtOrDefault(i) is { } token && token != "-" ? token : "";
            }
            finally { loading = false; }
            Changed?.Invoke();
        }
    }
}

