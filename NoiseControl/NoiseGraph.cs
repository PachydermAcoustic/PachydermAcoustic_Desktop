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
using Pachyderm_Acoustic.Utilities;
using Alignment = ScottPlot.Alignment;
using Tick = ScottPlot.Tick;
using ScottPlot.Eto;
using Pachyderm_Noise_Control;

namespace Pachyderm.Desktop.Noise;

internal sealed class NoiseGraph : Panel
{
    private readonly EtoPlot graph = new();
    private readonly EtoPlot mapPlot = new();
    private readonly DropDown view = new() { Width = 145 };
    private readonly NumberFields roomLevels = NumberFields.Octaves();
    private readonly DropDown roomMode = new() { Width = 175 };
    private readonly RoomEstimateInput estimate = new();
    private readonly RoomTraceInput traceInput = new();
    private readonly DropDown mapBand = new() { Width = 108 };
    private readonly Dictionary<Step, (RoomTraceResult Result, string Status)> roomResults = new();
    private readonly Panel roomEditor = new();
    private readonly TextBox roomName = new() { Width = 190 };
    private Step room;
    private string componentName;
    private sealed record ComponentPowerTrace(string Label, double[] Levels, PowerView View, bool Incoming);
    private readonly List<ComponentPowerTrace> componentTraces = new();
    private IReadOnlyList<PowerTrace> downstreamTraces = Array.Empty<PowerTrace>();

    internal void SetComponentSpectrum(Step selected, Calculation calculation, IReadOnlyList<PowerTrace> downstream)
    {
        componentName = selected?.Kind == Component.Room ? null : selected?.Name;
        componentTraces.Clear();
        downstreamTraces = downstream;
        if (selected != null && selected.Kind != Component.Room && calculation != null)
        {
            var upstream = (selected.Upstream ?? "").Trim().Split('.');
            bool hasInlet = DuctDiagram.HasInlet(selected.Kind) && upstream.Length == 2 &&
                int.TryParse(upstream[0], out _) && int.TryParse(upstream[1], out _);
            foreach (var (view, name) in new[]
            {
                (PowerView.Total, "Total"), (PowerView.Equipment, "Equipment"), (PowerView.Aerodynamic, "Regenerated")
            })
            {
                // Use the connected port's calculated spectrum, including local sources, rather than reconstructing it from loss.
                if (hasInlet && calculation.Plots.TryGetValue((int.Parse(upstream[0]), view), out var inletTraces))
                {
                    int port = int.Parse(upstream[1]);
                    if (port > 0 && port <= inletTraces.Count)
                        componentTraces.Add(new ComponentPowerTrace($"{name} in", inletTraces[port - 1].Levels, view, true));
                }
                if (calculation.Plots.TryGetValue((selected.Id, view), out var outletTraces))
                    for (int port = 0; port < outletTraces.Count; port++)
                    {
                        string label = outletTraces.Count > 1 ? $"{name} out {port + 1}" : $"{name} out";
                        componentTraces.Add(new ComponentPowerTrace(label, outletTraces[port].Levels, view, false));
                    }
            }
        }
        RefreshGraph();
    }
    private bool loadingRoom;
    private RoomTraceResult simulation;
    private string traceStatus = "Set room bounds and run the simulation. Sources are found automatically.";
    private int revision;
    private bool running;
    private readonly Label status = new() { Wrap = WrapMode.Word };
    private readonly double[] bands;
    private readonly string[] octaveLabels;
    private readonly DynamicLayout roomInput;


    internal NoiseGraph(IEnumerable<string> octaveLabels)
    {
        string[] labels = this.octaveLabels = octaveLabels.ToArray();
        bands = Enumerable.Range(0, labels.Length).Select(i => (double)i).ToArray();

        foreach (string name in new[] { "NC contours", "RC contours", "Component power" })
            view.Items.Add(name);
        view.SelectedIndex = 0;
        view.SelectedIndexChanged += (_, _) => RefreshGraph();
        roomLevels.Changed += () => RefreshGraph();

        foreach (string mode in new[] { "Measured SPL", "Diffuse estimate", "Estimate at receiver", "Simulated SPL" })
            roomMode.Items.Add(mode);
        roomMode.SelectedIndex = 0;
        roomMode.SelectedIndexChanged += (_, _) => InvalidateSimulation();
        estimate.Changed += InvalidateSimulation;
        traceInput.Changed += InvalidateSimulation;
        traceInput.RunRequested += RunSimulation;
        roomName.TextChanged += (_, _) =>
        {
            if (loadingRoom || room == null) return;
            room.Name = roomName.Text;
            RoomRenamed?.Invoke(room);
        };
        var settings = new DynamicLayout { Padding = 8, Spacing = new Size(6, 6) };
        var identity = new DynamicLayout { Padding = 6, Spacing = new Size(6, 4) };
        identity.Add(InputLayout.Row("Name", roomName));
        identity.Add(InputLayout.Row("Prediction", roomMode));
        settings.Add(new GroupBox { Text = "Room", Content = identity });
        settings.Add(traceInput);
        settings.Add(estimate);
        roomEditor.Content = settings;
        mapBand.Items.Add("Broadband");
        foreach (string label in labels) mapBand.Items.Add(label);
        mapBand.SelectedIndex = 0;
        mapBand.SelectedIndexChanged += (_, _) => DrawMap(simulation);
        var mapLayout = new DynamicLayout { Padding = 6, Spacing = new Size(6, 4) };
        mapLayout.AddSeparateRow(mapBand, null);
        mapLayout.Add(mapPlot, xscale: true, yscale: true);
        MapView = mapLayout;

        roomInput = new DynamicLayout { Spacing = new Size(6, 4) };
        roomInput.Add(new Label { Text = "Measured SPL by octave band (dB)" });
        roomInput.Add(roomLevels);
        var layout = new DynamicLayout { Padding = 6, Spacing = new Size(6, 4) };
        layout.AddSeparateRow(view, null);
        layout.Add(roomInput);
        layout.Add(status);
        layout.Add(graph, xscale: true, yscale: true);
        Content = layout;

        graph.Plot.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericManual(
            bands.Select((x, i) => new Tick(x, labels[i])).ToArray());
        graph.Plot.XLabel("Octave band");
        RefreshGraph();
    }

    internal Control MapView { get; }

    internal event Action<Step> RoomRenamed;
    internal event Action RoomGeometryChanged;
    internal event Action ComparisonChanged;
    internal IReadOnlyDictionary<int, double[]> CompletedRoomSpectra() =>
        roomResults.ToDictionary(pair => pair.Key.Id, pair => (double[])pair.Value.Result.Levels[0].Clone());
    internal event Action ShowResults;
    internal Control RoomEditor => roomEditor;

    internal void SelectRoom(Step step)
    {
        if (ReferenceEquals(room, step)) return;
        room = step;
        loadingRoom = true;
        try
        {
            if (room != null)
            {
                room.Room ??= RoomTraceInput.CreateDefaultSettings();
                roomName.Text = room.Name;
                traceInput.Load(room.Room);
                estimate.Load(room.Room);
                roomMode.SelectedIndex = Math.Clamp(room.Room.PredictionMode, 0, 3);
            }
        }
        finally { loadingRoom = false; }
        revision++;
        if (room != null && roomResults.TryGetValue(room, out var saved))
            (simulation, traceStatus) = saved;
        else
        {
            simulation = null;
            traceStatus = "Set room bounds and run the simulation. Sources are found automatically.";
        }
        RefreshGraph();
    }

    internal void SetRoomSources(Calculation calculation)
    {
        roomResults.Clear();
        loadingRoom = true;
        try { estimate.SetSources(calculation); }
        finally { loadingRoom = false; }
        InvalidateSimulation();
    }

    internal void ResetRoomSources() => SelectRoom(null);

    private void InvalidateSimulation()
    {
        if (loadingRoom) return;
        if (room != null)
        {
            roomResults.Remove(room);
            room.Room.PredictionMode = roomMode.SelectedIndex;
            string center = room.Room.Center, dimensions = room.Room.Dimensions;
            traceInput.Store(room.Room);
            if (room.Room.Center != center || room.Room.Dimensions != dimensions)
                RoomGeometryChanged?.Invoke();
            estimate.Store(room.Room);
        }
        revision++;
        simulation = null;
        traceStatus = "Set room bounds and run the simulation. Sources are found automatically.";
        RefreshGraph();
        ComparisonChanged?.Invoke();
    }

    private async void RunSimulation()
    {
        if (running || room == null) return;
        RoomProgressWindow progressWindow = null;
        try
        {
            var model = estimate.Model;
            var request = traceInput.Read(model.RoomOutlets.Concat(model.RadiatingEquipment).ToArray(), model.Breakout.ToArray());
            int inputRevision = revision;
            running = true;
            simulation = null;
            traceInput.SetRunning(true);
            if (view.SelectedIndex == 2) view.SelectedIndex = 0;
            ShowResults?.Invoke();
            RefreshGraph();
            progressWindow = new RoomProgressWindow(room.Name, ParentWindow);
            progressWindow.Show();
            var progress = new Progress<RoomTraceProgress>(progressWindow.Update);
            var result = await Task.Run(() => RectangularRoomTrace.Run(request, progress));
            if (revision == inputRevision)
            {
                simulation = result;
                traceStatus = $"{result.SourceCount} sources · {result.Columns} × {result.Rows} map · {request.EarHeight:0.##} m above floor · {request.DurationMs:0} ms cutoff";
                if (request.Plenum != null) traceStatus += $" · {result.CeilingSourceCount} above-ceiling intervals";
                roomResults[room] = (result, traceStatus);
            }
            else if (simulation == null) traceStatus = "Inputs changed during the run. Run the simulation again.";
        }
        catch (Exception error)
        {
            traceStatus = error.GetBaseException().Message;
        }
        finally
        {
            progressWindow?.Finish();
            running = false;
            if (!IsDisposed)
            {
                traceInput.SetRunning(false);
                RefreshGraph();
                ComparisonChanged?.Invoke();
            }
        }
    }

    private void DrawMap(RoomTraceResult result)
    {
        var plot = mapPlot.Plot;
        plot.Clear();
        foreach (var bar in plot.Axes.GetPanels().OfType<ScottPlot.Panels.ColorBar>().ToArray())
            plot.Axes.Remove(bar);
        plot.Axes.Rules.Clear();
        if (result == null)
        {
            mapPlot.Refresh();
            return;
        }
        plot.HideLegend();
        plot.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericAutomatic();
        plot.XLabel("X (m)");
        plot.YLabel("Y (m)");
        var levels = new double[result.Rows, result.Columns];
        int band = mapBand.SelectedIndex - 1;
        for (int y = 0; y < result.Rows; y++)
            for (int x = 0; x < result.Columns; x++)
            {
                var spectrum = result.Levels[1 + y * result.Columns + x];
                double value = band < 0 ? spectrum.Aggregate(double.NegativeInfinity, Duct_Model.SumPowerLevels) : spectrum[band];
                levels[result.Rows - 1 - y, x] = double.IsFinite(value) ? value : double.NaN;
            }
        if (levels.Cast<double>().Any(double.IsFinite))
        {
            var heatmap = plot.Add.Heatmap(levels);
            heatmap.Rectangle = new ScottPlot.CoordinateRect(result.Min.x, result.Max.x, result.Min.y, result.Max.y);
            var bar = plot.Add.ColorBar(heatmap);
            bar.Label = "SPL (dB)";
        }
        plot.Axes.SquareUnits();
        plot.Axes.AutoScale();
        mapPlot.Refresh();
    }

    private void RefreshGraph()
    {
        var plot = graph.Plot;
        plot.Clear();
        DrawMap(simulation);
        bool predicting = room != null && roomMode.SelectedIndex > 0;
        roomMode.Visible = room != null;
        bool componentPower = view.SelectedIndex == 2;
        roomInput.Visible = !componentPower && !predicting && componentName == null;
        estimate.Visible = predicting && roomMode.SelectedIndex != 3;
        bool tracing = room != null && roomMode.SelectedIndex == 3;
        estimate.ShowEstimate(!tracing, roomMode.SelectedIndex == 2);
        traceInput.Visible = predicting;
        traceInput.ShowSimulationFields(tracing);
        plot.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericManual(
            bands.Select((x, i) => new Tick(x, octaveLabels[i])).ToArray());
        plot.XLabel("Octave band");
        bool hasPower = componentTraces.Any(trace => trace.Levels.Any(double.IsFinite)) ||
            downstreamTraces.Any(trace => trace.Levels.Any(double.IsFinite));
        bool overlayPower = !componentPower && room == null && hasPower;
        plot.YLabel(componentPower ? "Sound power (dB re 1 pW)" :
            overlayPower ? "Level (dB)" : "SPL (dB re 20 µPa)");
        plot.Axes.Right.IsVisible = false;
        if (!componentPower)
        {
            bool nc = view.SelectedIndex == 0;
            for (int i = 0; i < AcousticalMath.nc.Length; i++)
            {
                int rating = 15 + 5 * i;
                var levels = nc ? AcousticalMath.Noise_Criteria(rating) : AcousticalMath.Room_Criteria(rating);
                var curve = plot.Add.Scatter(bands, levels, ScottPlot.Colors.Gray);
                curve.MarkerSize = 0;
                if (i % 2 == 0 || i == AcousticalMath.nc.Length - 1)
                {
                    var label = plot.Add.Text(rating.ToString(), bands[^1] + 0.1, levels[^1]);
                    label.LabelFontSize = 10;
                    label.LabelAlignment = Alignment.MiddleLeft;
                }
            }
        }

        status.Text = "Enter unweighted room SPL in octave order to compare with the contours.";
        int contourCount = plot.GetPlottables().Count();
        if (componentPower || overlayPower)
        {
            status.Text = hasPower ? $"{componentName} · Incoming / outgoing sound power" :
                componentName == null ? "Select a duct or equipment card to see its sound power." :
                $"{componentName} · No sound power spectrum available.";
            if (overlayPower) status.Text += " (Lw). NC/RC references use room SPL.";
            // Draw run ends first so the selected component remains visible over them.
            foreach (var spectrum in downstreamTraces)
            {
                var trace = AddSpectrum(spectrum.Levels, $"{spectrum.Label} (Lw)", ScottPlot.Colors.Gray, 1.5f);
                if (trace == null) continue;
                trace.LinePattern = ScottPlot.LinePattern.Dashed;
                trace.MarkerSize = 0;
            }
            foreach (var spectrum in componentTraces)
            {
                var color = spectrum.View switch
                {
                    PowerView.Equipment => ScottPlot.Colors.Orange,
                    PowerView.Aerodynamic => ScottPlot.Colors.Turquoise,
                    _ => ScottPlot.Colors.Red
                };
                var trace = AddSpectrum(spectrum.Levels, $"{spectrum.Label} (Lw)", color, 3);
                if (trace == null) continue;
                trace.LinePattern = spectrum.Incoming ? ScottPlot.LinePattern.Dashed : ScottPlot.LinePattern.Solid;
                trace.MarkerSize = 0;
            }
        }
        else if (tracing)
        {
            status.Text = running ? "Tracing the room and ear-height receiver grid…" : traceStatus;
            if (simulation != null)
                AddSpectrum(simulation.Levels[0], "Simulated receiver SPL", ScottPlot.Colors.DodgerBlue, 3);
        }
        else if (predicting)
        {
            try
            {
                bool receiver = roomMode.SelectedIndex == 2;
                var (min, max) = traceInput.BoundsForSources();
                var levels = estimate.Calculate(receiver, min, max);
                AddSpectrum(levels.Total, "Predicted SPL", ScottPlot.Colors.DodgerBlue, 3);
                if (receiver)
                {
                    AddSpectrum(levels.Direct, "Direct", ScottPlot.Colors.Orange, 1);
                    AddSpectrum(levels.Reverberant, "Reverberant", ScottPlot.Colors.Green, 1);
                }
                status.Text = "";
            }
            catch (ArgumentException error)
            {
                status.Text = error.Message;
            }
        }
        else if (roomInput.Visible && !string.IsNullOrWhiteSpace(roomLevels.Text))
        {
            try
            {
                var levels = Network.Numbers(roomLevels.Text, bands.Length);
                AddSpectrum(levels, "Measured SPL", ScottPlot.Colors.DodgerBlue, 3);
                status.Text = "";
            }
            catch (ArgumentException error)
            {
                status.Text = error.Message;
            }
        }
        if (plot.GetPlottables().Count() == contourCount)
        {
            plot.HideLegend();
        }
        else
        {
            plot.ShowLegend(Alignment.UpperRight);
            plot.Legend.FontSize = 9;
        }
        plot.Axes.AutoScale();
        plot.Axes.SetLimitsX(-0.25, bands[^1] + (componentPower ? 0.3 : 0.7));
        graph.Refresh();
    }

    private ScottPlot.Plottables.Scatter AddSpectrum(double[] levels, string label, ScottPlot.Color? color, float width)
    {
        if (!levels.Any(double.IsFinite)) return null;
        var trace = graph.Plot.Add.Scatter(bands,
            levels.Select(level => double.IsFinite(level) ? level : double.NaN).ToArray(), color);
        trace.LineWidth = width;
        trace.LegendText = label;
        return trace;
    }
}

