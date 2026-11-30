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
using ScottPlot.Eto;
using Pachyderm_Acoustic.Utilities;

namespace Pachyderm.Desktop.Noise;

internal sealed class AlternativesPanel : Panel
{
    private readonly DropDown selector = new() { Width = 210 };
    private readonly TextBox name = new() { Width = 220 };
    private readonly TextBox baselineName = new() { Text = "Baseline", Width = 180 };
    private readonly Label baselineLabel = new() { Wrap = WrapMode.Word };
    private readonly Label target = new() { Wrap = WrapMode.Word };
    private readonly Label notes = new() { Wrap = WrapMode.Word };
    private readonly TextArea changes = new() { ReadOnly = true, Wrap = true, Height = 150 };
    private readonly EtoPlot graph = new() { Height = 280 };
    private readonly DropDown contours = new() { Width = 110 };
    private readonly GridView spectra = new() { Height = 220 };
    private readonly GridView metrics = new() { Height = 180 };
    private readonly Button capture = new() { Text = "Save baseline" };
    private readonly Button fromBaseline = new() { Text = "Duplicate baseline", Enabled = false };
    private readonly Button remove = new() { Text = "Remove alternative" };
    private readonly Button export = new() { Text = "Export comparison…", Enabled = false };
    private readonly List<(CheckBox Enabled, NumericStepper Value, Func<ComparisonLimits, double?> Read)> limits = new();
    private DesignStudy study;
    private AlternativeComparison comparison;
    private bool loading;
    internal Control Header { get; }
    internal event Action<Guid> SwitchRequested;
    internal event Action DuplicateRequested;
    internal event Action BaselineDuplicateRequested;
    internal event Action<string> CaptureRequested;
    internal event Action<string> RenameRequested;
    internal event Action RemoveRequested;
    internal event Action CompareRequested;
    internal event Action LimitsChanged;

    internal AlternativesPanel()
    {
        var duplicate = new Button { Text = "Duplicate alternative" };
        duplicate.Click += (_, _) => DuplicateRequested?.Invoke();
        var compare = new Button { Text = "Compare designs" };
        compare.Click += (_, _) => CompareRequested?.Invoke();
        Header = InputLayout.Horizontal(new Label { Text = "Alternative" }, selector, duplicate, compare);
        selector.SelectedIndexChanged += (_, _) =>
        {
            if (!loading && Guid.TryParse(selector.SelectedKey, out var id)) SwitchRequested?.Invoke(id);
        };
        var rename = new Button { Text = "Rename" };
        rename.Click += (_, _) => RenameRequested?.Invoke(name.Text);
        capture.Click += (_, _) => CaptureRequested?.Invoke(baselineName.Text);
        fromBaseline.Click += (_, _) => BaselineDuplicateRequested?.Invoke();
        remove.Click += (_, _) => RemoveRequested?.Invoke();
        var identity = new DynamicLayout { Padding = 6, Spacing = new Size(6, 6) };
        identity.Add(InputLayout.Horizontal(new Label { Text = "Name" }, name, rename));
        identity.AddSeparateRow(remove, null);
        identity.Add(baselineLabel);
        identity.AddSeparateRow(fromBaseline, null);
        identity.Add(InputLayout.Horizontal(new Label { Text = "Baseline name" }, baselineName, capture));
        var limitFields = new DynamicLayout { Padding = 6, Spacing = new Size(6, 6) };
        Control Limit(string label, Func<ComparisonLimits, double?> read, Action<ComparisonLimits, double?> write)
        {
            var enabled = new CheckBox { Text = label };
            var number = new NumericStepper { MinValue = 0, MaxValue = 1000000, MaximumDecimalPlaces = 2, Width = 85, Enabled = false };
            void Changed()
            {
                number.Enabled = enabled.Checked == true;
                if (loading || study == null) return;
                write(study.Limits, enabled.Checked == true ? number.Value : null);
                LimitsChanged?.Invoke();
            }
            enabled.CheckedChanged += (_, _) => Changed(); number.ValueChanged += (_, _) => Changed();
            limits.Add((enabled, number, read));
            return InputLayout.Horizontal(enabled, number);
        }
        limitFields.Add(InputLayout.Horizontal(Limit("Max velocity (FPM)", x => x.MaxVelocityFpm, (x, v) => x.MaxVelocityFpm = v),
            Limit("Max path ΔP (in. w.g.)", x => x.MaxPathPressureInWg, (x, v) => x.MaxPathPressureInWg = v)));
        limitFields.Add(InputLayout.Horizontal(Limit("Room NC", x => x.MaxNc, (x, v) => x.MaxNc = v),
            Limit("Room RC level", x => x.MaxRc, (x, v) => x.MaxRc = v)));
        contours.Items.Add("NC contours"); contours.Items.Add("RC contours"); contours.SelectedIndex = 0;
        contours.SelectedIndexChanged += (_, _) => DrawGraph();
        export.Click += (_, _) =>
        {
            if (comparison == null) return;
            using var dialog = new SaveFileDialog { FileName = "Design comparison.html" };
            dialog.Filters.Add(new FileFilter("Comparison report", ".html"));
            if (dialog.ShowDialog(ParentWindow) == DialogResult.Ok)
            {
                try { comparison.Export(dialog.FileName); }
                catch (Exception error) { MessageBox.Show(ParentWindow, error.Message, "Export comparison"); }
            }
        };
        void Columns(GridView grid, params (string Title, int Width)[] columns)
        {
            for (int i = 0; i < columns.Length; i++) grid.Columns.Add(new GridColumn { HeaderText = columns[i].Title, Width = columns[i].Width, DataCell = new TextBoxCell(i) });
        }
        Columns(spectra, ("Spectrum / Hz", 160), ("Baseline", 95), ("Alternative", 95), ("Δ dB", 85));
        Columns(metrics, ("Metric", 205), ("Unit", 75), ("Baseline", 75), ("Alternative", 75), ("Δ", 65), ("Limit", 65), ("Check", 110));
        var layout = new DynamicLayout { Padding = 8, Spacing = new Size(6, 8) };
        layout.Add(new GroupBox { Text = "Designs", Content = identity });
        layout.Add(new GroupBox { Text = "Optional design limits", Content = limitFields });
        layout.Add(target);
        layout.AddSeparateRow(contours, export, null);
        layout.Add(graph);
        layout.Add(notes);
        layout.Add(new Label { Text = "Octave-band levels — alternative minus baseline; negative means quieter" });
        layout.Add(spectra);
        layout.Add(new Label { Text = "Performance and limits" });
        layout.Add(metrics);
        layout.Add(new Label { Text = "Changes from baseline" });
        layout.Add(changes);
        Content = new Scrollable { Content = layout, ExpandContentWidth = true, ExpandContentHeight = false, Border = BorderType.None };
    }
    internal void LoadStudy(DesignStudy value)
    {
        loading = true;
        try
        {
            study = value; selector.Items.Clear();
            foreach (var alternative in value.Alternatives) selector.Items.Add(new ListItem { Key = alternative.Id.ToString(), Text = alternative.Name });
            selector.SelectedKey = value.ActiveId.ToString();
            name.Text = value.Active.Name;
            baselineLabel.Text = value.Baseline == null ? "No baseline saved. Save a snapshot before editing a proposal." : $"Preserved baseline: {value.Baseline.Name}. Switching or editing alternatives does not alter it.";
            baselineName.Text = value.Baseline?.Name ?? "Baseline";
            capture.Text = value.Baseline == null ? "Save baseline" : "Replace baseline";
            remove.Enabled = value.Alternatives.Count > 1;
            fromBaseline.Enabled = value.Baseline != null;
            foreach (var field in limits)
            {
                double? limit = field.Read(value.Limits);
                field.Enabled.Checked = limit.HasValue; field.Value.Value = limit ?? 0; field.Value.Enabled = limit.HasValue;
            }
        }
        finally { loading = false; }
    }
    internal void ShowComparison(AlternativeComparison value)
    {
        comparison = value;
        target.Text = $"{value.Target} · {value.BaselineName} → {value.AlternativeName}";
        notes.Text = string.Join(Environment.NewLine, value.Notes);
        changes.Text = value.Changes.Count == 0 ? "No model changes from baseline." : string.Join(Environment.NewLine, value.Changes);
        var rows = new List<string[]>(); var bands = new[] { 63, 125, 250, 500, 1000, 2000, 4000, 8000 };
        foreach (var spectrum in value.Spectra)
            for (int i = 0; i < bands.Length; i++)
            {
                double? a = spectrum.Baseline?.ElementAtOrDefault(i), b = spectrum.Alternative?.ElementAtOrDefault(i);
                rows.Add(new[] { $"{spectrum.Label} / {bands[i]}", AlternativeComparison.Number(a), AlternativeComparison.Number(b), AlternativeComparison.Number(b - a) });
            }
        spectra.DataStore = rows;
        metrics.DataStore = value.Metrics.Select(row => new[] { row.Quantity, row.Unit, AlternativeComparison.Number(row.Baseline), AlternativeComparison.Number(row.Alternative), AlternativeComparison.Number(row.Difference), AlternativeComparison.Number(row.Limit), row.Check }).ToArray();
        export.Enabled = study?.Baseline != null;
        contours.Visible = value.IsRoom;
        DrawGraph();
    }
    private void DrawGraph()
    {
        var plot = graph.Plot;
        plot.Clear();
        var x = Enumerable.Range(0, 8).Select(i => (double)i).ToArray();
        var labels = new[] { "63", "125", "250", "500", "1k", "2k", "4k", "8k" };
        plot.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericManual(
            x.Select((value, i) => new ScottPlot.Tick(value, labels[i])).ToArray());
        plot.XLabel("Octave band (Hz)");
        plot.YLabel(comparison?.IsRoom == true ? "SPL (dB re 20 µPa)" : "Sound power (dB re 1 pW)");
        if (comparison?.IsRoom == true)
            for (int rating = 15; rating <= 70; rating += 5)
            {
                var levels = contours.SelectedIndex == 0
                    ? AcousticalMath.Noise_Criteria(rating) : AcousticalMath.Room_Criteria(rating);
                var curve = plot.Add.Scatter(x, levels, ScottPlot.Colors.LightGray);
                curve.MarkerSize = 0;
            }
        if (comparison != null)
            for (int i = 0; i < comparison.Spectra.Count; i++)
            {
                var spectrum = comparison.Spectra[i];
                foreach (bool baseline in new[] { true, false })
                {
                    var levels = baseline ? spectrum.Baseline : spectrum.Alternative;
                    if (levels?.Any(double.IsFinite) != true) continue;
                    var color = baseline ? ScottPlot.Colors.Gray :
                        new[] { ScottPlot.Colors.Red, ScottPlot.Colors.Orange, ScottPlot.Colors.Turquoise }[i % 3];
                    var curve = plot.Add.Scatter(x,
                        levels.Select(value => double.IsFinite(value) ? value : double.NaN).ToArray(), color);
                    curve.LinePattern = baseline ? ScottPlot.LinePattern.Dashed : ScottPlot.LinePattern.Solid;
                    curve.LineWidth = baseline ? 2 : 3;
                    curve.MarkerSize = 0;
                    curve.LegendText = $"{(baseline ? comparison.BaselineName : comparison.AlternativeName)} · {spectrum.Label}";
                }
            }
        if (comparison?.Spectra.Count > 0)
        {
            plot.ShowLegend(ScottPlot.Alignment.UpperRight);
            plot.Legend.FontSize = 9;
        }
        else plot.HideLegend();
        plot.Axes.AutoScale();
        plot.Axes.SetLimitsX(-0.2, 7.2);
        graph.Refresh();
    }
}
