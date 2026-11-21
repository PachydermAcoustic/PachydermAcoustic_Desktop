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

