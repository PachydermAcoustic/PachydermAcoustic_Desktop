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

using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using Pachyderm_Acoustic.Utilities;

namespace Pachyderm.Desktop.Noise;

internal sealed record SpectrumComparison(string Label, double[] Baseline, double[] Alternative);
internal sealed record MetricComparison(string Quantity, string Unit, double? Baseline, double? Alternative, double? Limit = null)
{
    public double? Difference => Baseline.HasValue && Alternative.HasValue ? Alternative - Baseline : null;
    public string Check => !Limit.HasValue ? "" : !Alternative.HasValue ? "Unavailable" : Alternative <= Limit ? "Within limit" : "Above limit";
}
internal sealed class AlternativeComparison
{
    public string BaselineName { get; init; }
    public string AlternativeName { get; init; }
    public string Target { get; init; }
    public bool IsRoom { get; init; }
    public List<SpectrumComparison> Spectra { get; } = new();
    public List<MetricComparison> Metrics { get; } = new();
    public List<string> Changes { get; } = new();
    public List<string> Notes { get; } = new();
    public DateTime CalculatedUtc { get; } = DateTime.UtcNow;

    internal static AlternativeComparison Build(DesignStudy study, Step selected, Calculation baseline, Calculation current)
    {
        var result = new AlternativeComparison
        {
            BaselineName = study.Baseline?.Name ?? "No baseline",
            AlternativeName = study.Active.Name,
            Target = selected == null ? "No component selected" : $"#{selected.Id} {selected.Name}",
            IsRoom = selected?.Kind == Component.Room
        };
        if (study.Baseline == null) { result.Notes.Add("Save a baseline to start comparing alternatives."); return result; }
        result.Changes.AddRange(ChangesBetween(study.Baseline.Steps, study.Active.Steps));
        if (baseline != null && current != null)
        {
            double? MaximumVelocity(Calculation calculation) => calculation.Ports.Count == 0 ? null : calculation.Ports.Values.Max(port => port.VelocityFpm);
            result.Metrics.Add(new MetricComparison("Maximum velocity (whole model)", "FPM", MaximumVelocity(baseline), MaximumVelocity(current), study.Limits.MaxVelocityFpm));
            double? PathLoss(Calculation calculation)
            {
                var values = calculation.Rows.Where(row => row.Quantity == "Maximum terminal pressure loss" && row.Pressure.HasValue).Select(row => row.Pressure.Value).ToArray();
                return values.Length == 0 ? null : values.Max();
            }
            result.Metrics.Add(new MetricComparison("Maximum path pressure drop (whole model)", "in. w.g.", PathLoss(baseline), PathLoss(current), study.Limits.MaxPathPressureInWg));
            result.Notes.AddRange(baseline.Warnings.Select(w => "Baseline: " + w));
            result.Notes.AddRange(current.Warnings.Select(w => "Alternative: " + w));
        }
        if (selected == null) { result.Notes.Add("Select a component or room on the diagram, then return to Alternatives."); return result; }
        var original = study.Baseline.Steps.SingleOrDefault(step => step.Id == selected.Id);
        if (original == null) { result.Notes.Add("This component was added after the baseline; no baseline result exists for it."); return result; }
        if (original.Kind != selected.Kind) { result.Notes.Add("This ID now has a different component type; its results are not treated as a matching component."); return result; }
        if (baseline == null || current == null) { result.Notes.Add("Both models must calculate successfully before their results can be compared."); return result; }
        if (selected.Kind == Component.Room)
        {
            try
            {
                var first = RoomSpectrum(study.Baseline, original, baseline);
                var second = RoomSpectrum(study.Active, selected, current);
                result.Spectra.Add(new SpectrumComparison("Room SPL", first, second));
                if (first.Concat(second).All(double.IsFinite))
                {
                    double firstNc = AcousticalMath.Noise_Criteria(first, out _, out _);
                    double secondNc = AcousticalMath.Noise_Criteria(second, out _, out _);
                    double firstRc = AcousticalMath.Room_Criteria(first, true, false, out _, out _, out _, out _);
                    double secondRc = AcousticalMath.Room_Criteria(second, true, false, out _, out _, out _, out _);
                    result.Metrics.Add(new MetricComparison("NC", "rating", firstNc, secondNc, study.Limits.MaxNc));
                    result.Metrics.Add(new MetricComparison("RC level only", "rating", firstRc, secondRc, study.Limits.MaxRc));
                    result.Notes.Add("RC is a level rating only: 16 and 31.5 Hz data are unavailable, so no RC sound-quality classification is claimed.");
                }
                else result.Notes.Add("NC/RC ratings require finite levels in all eight octave bands.");
                if (original.Room.PredictionMode != selected.Room.PredictionMode) result.Notes.Add("The room prediction methods differ between designs.");
                if (original.Room.Receiver != selected.Room.Receiver || original.Room.EstimateReceiver != selected.Room.EstimateReceiver || original.Room.Center != selected.Room.Center)
                    result.Notes.Add("Room/receiver positions differ; this is not a comparison at an unchanged receiver.");
            }
            catch (ArgumentException error) { result.Notes.Add(error.Message); }
        }
        else
        {
            baseline.Plots.TryGetValue((selected.Id, PowerView.Total), out var first);
            current.Plots.TryGetValue((selected.Id, PowerView.Total), out var second);
            int count = Math.Max(first?.Count ?? 0, second?.Count ?? 0);
            for (int port = 0; port < count; port++)
            {
                var a = first?.ElementAtOrDefault(port)?.Levels;
                var b = second?.ElementAtOrDefault(port)?.Levels;
                result.Spectra.Add(new SpectrumComparison(count > 1 ? $"Outlet {port + 1} Lw" : "Total output Lw", a, b));
                if (a == null || b == null) result.Notes.Add($"Outlet {port + 1} exists in only one design; no spectrum difference is calculated.");
                string key = $"{selected.Id}.{port + 1}";
                baseline.Ports.TryGetValue(key, out var pa); current.Ports.TryGetValue(key, out var pb);
                string prefix = count > 1 ? $"Outlet {port + 1} " : "";
                result.Metrics.Add(new MetricComparison(prefix + "Air volume", "CFM", pa?.FlowCfm, pb?.FlowCfm));
                result.Metrics.Add(new MetricComparison(prefix + "Velocity", "FPM", pa?.VelocityFpm, pb?.VelocityFpm, study.Limits.MaxVelocityFpm));
                result.Metrics.Add(new MetricComparison(prefix + "Component pressure drop", "in. w.g.", pa?.PressureDropInWg, pb?.PressureDropInWg));
            }
            if (count == 0) result.Notes.Add("No output sound-power spectrum is available for this component.");
            result.Notes.Add("Duct/equipment spectra are sound power. NC and RC limits apply only to room sound pressure.");
        }
        return result;
    }
    private static double[] RoomSpectrum(DesignAlternative alternative, Step room, Calculation calculation)
    {
        var settings = room.Room ?? throw new ArgumentException("Configure the room prediction first.");
        if (settings.PredictionMode is 1 or 2) return RoomEstimateInput.Calculate(calculation, settings).Total;
        if (settings.PredictionMode == 3)
        {
            if (!alternative.RoomResults.TryGetValue(room.Id, out var saved) || saved == null ||
                saved.ModelSignature != DesignStudy.Signature(alternative.Steps) || saved.Levels?.Length != 8 ||
                saved.Levels.Any(level => double.IsNaN(level) || double.IsPositiveInfinity(level)))
                throw new ArgumentException($"{alternative.Name}: run the selected room simulation for this model before comparing. A missing or stale simulation is never reused.");
            return saved.Levels;
        }
        throw new ArgumentException("Measured room input is not a model prediction. Choose an estimate or run a simulation to compare room alternatives.");
    }
    private static IEnumerable<string> ChangesBetween(IReadOnlyList<Step> baseline, IReadOnlyList<Step> current)
    {
        var first = baseline.ToDictionary(step => step.Id); var second = current.ToDictionary(step => step.Id);
        foreach (int id in first.Keys.Union(second.Keys).OrderBy(id => id))
        {
            if (!first.TryGetValue(id, out var a)) { yield return $"Added #{id} {second[id].Name} ({second[id].Kind})"; continue; }
            if (!second.TryGetValue(id, out var b)) { yield return $"Removed #{id} {a.Name} ({a.Kind})"; continue; }
            var old = JsonSerializer.SerializeToElement(a, DesignStudy.Json); var updated = JsonSerializer.SerializeToElement(b, DesignStudy.Json);
            foreach (var property in old.EnumerateObject())
            {
                if (property.Name is nameof(Step.DiagramX) or nameof(Step.DiagramY)) continue;
                string before = property.Value.GetRawText(), after = updated.GetProperty(property.Name).GetRawText();
                if (before != after) yield return $"#{id} {b.Name} / {property.Name}: {before} -> {after}";
            }
        }
    }
    internal static string Number(double? value) => value.HasValue && double.IsFinite(value.Value) ? value.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : "—";

    internal void Export(string filename)
    {
        string H(object value) => WebUtility.HtmlEncode(value?.ToString() ?? "");
        var text = new StringBuilder("<!doctype html><html><head><meta charset=\"utf-8\"><title>Pachyderm design comparison</title><style>body{font:15px/1.5 Segoe UI,Arial,sans-serif;margin:36px;color:#17313c}table{border-collapse:collapse;width:100%;margin:20px 0}th,td{padding:8px;text-align:left;border-bottom:1px solid #ccc}th{background:#edf3f5}h1,h2{color:#006d77}li{overflow-wrap:anywhere}@media print{body{margin:0}tr{break-inside:avoid}}</style></head><body>");
        text.Append($"<h1>Pachyderm design comparison</h1><p>{H(BaselineName)} → {H(AlternativeName)}<br>{H(Target)}<br>Calculated {H(CalculatedUtc.ToString("u"))}</p><p>Spectrum differences are alternative minus baseline. Negative dB means quieter. Unavailable values are shown as a dash.</p>");
        foreach (var spectrum in Spectra)
        {
            text.Append($"<h2>{H(spectrum.Label)}</h2><table><tr><th>Hz</th><th>Baseline</th><th>Alternative</th><th>Difference (dB)</th></tr>");
            var bands = new[] { 63, 125, 250, 500, 1000, 2000, 4000, 8000 };
            for (int band = 0; band < 8; band++)
            {
                double? a = spectrum.Baseline?.ElementAtOrDefault(band), b = spectrum.Alternative?.ElementAtOrDefault(band);
                text.Append($"<tr><td>{bands[band]}</td><td>{H(Number(a))}</td><td>{H(Number(b))}</td><td>{H(Number(b - a))}</td></tr>");
            }
            text.Append("</table>");
        }
        text.Append("<h2>Metrics and limits</h2><table><tr><th>Quantity</th><th>Unit</th><th>Baseline</th><th>Alternative</th><th>Difference</th><th>Limit</th><th>Check</th></tr>");
        foreach (var metric in Metrics) text.Append($"<tr><td>{H(metric.Quantity)}</td><td>{H(metric.Unit)}</td><td>{H(Number(metric.Baseline))}</td><td>{H(Number(metric.Alternative))}</td><td>{H(Number(metric.Difference))}</td><td>{H(Number(metric.Limit))}</td><td>{H(metric.Check)}</td></tr>");
        text.Append("</table><h2>Changes from baseline</h2><ul>");
        foreach (string change in Changes) text.Append("<li>" + H(change) + "</li>");
        text.Append("</ul><h2>Notes and method limits</h2><ul>");
        foreach (string note in Notes) text.Append("<li>" + H(note) + "</li>");
        text.Append("</ul></body></html>");
        File.WriteAllText(filename, text.ToString());
    }
}