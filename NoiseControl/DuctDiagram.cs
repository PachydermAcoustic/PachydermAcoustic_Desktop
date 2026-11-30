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
using Pachyderm_Noise_Control;

namespace Pachyderm.Desktop.Noise;

internal sealed class DuctDiagram : Drawable
{
    private const int CardWidth = 248;
    private const int HeaderHeight = 36;
    private const int PortSpacing = 15;
    private const int Margin = 30;
    private const int TableRowHeight = 14;
    private static readonly string[] Bands = { "63", "125", "250", "500", "1k", "2k", "4k", "8k" };
    private Calculation calculation;
    private readonly Dictionary<Step, List<(string Label, string[] Levels)>> spectrumRows = new();
    private readonly Dictionary<string, float> cellWidths = new();
    private readonly Dictionary<Step, string> titles = new();
    private readonly Dictionary<string, PointF> outlets = new();
    private readonly HashSet<string> connected = new();
    private readonly List<DiagramWire> wires = new();
    private readonly Dictionary<Step, List<DiagramWire>> incidentWires = new();
    private static readonly Color Ink = Color.FromArgb(29, 49, 62);
    private static readonly Color Accent = Color.FromArgb(0, 117, 111);
    private static readonly Color Border = Color.FromArgb(163, 181, 188);
    private readonly Font titleFont = Fonts.Sans(9, FontStyle.Bold);
    private readonly Font detailFont = Fonts.Sans(8);
    private IReadOnlyList<Step> steps = Array.Empty<Step>();
    private Step selected;
    private Step dragging;
    private Step clickNode;
    private bool dragMoved;
    private float zoom = 1;
    private Size viewPadding;
    private readonly Dictionary<Step, string[]> operatingRows = new();
    private PointF dragOffset;
    private string activePort;
    private ContextMenu palette;
    private bool panning;
    private PointF panOrigin;
    private RectangleF? visibleArea;

    internal event Action<Step> Selected;
    internal event Action<Component, string> AddRequested;
    internal event Action<string, Step> ConnectionRequested;
    internal event Action<string> PortSelected;
    internal event Action<Step> SpreadsheetRequested;
    internal event Action<Step> DeleteRequested;
    internal string ActivePort => activePort;
    internal float Zoom => zoom;
    internal event Action<float, PointF> ZoomRequested;
    internal event Action<Step> CenterRequested;
    internal event Action PanStarted;
    internal event Action<PointF> PanRequested;
    internal RectangleF NodeBounds(Step step) => Card(step);

    internal RectangleF ContentBounds()
    {
        if (steps.Count == 0) return new RectangleF(0, 0, 680, 320);
        var cards = steps.Select(Card).ToArray();
        float x = cards.Min(card => card.X), y = cards.Min(card => card.Y);
        return new RectangleF(x, y, cards.Max(card => card.Right) - x, cards.Max(card => card.Bottom) - y);
    }

    internal PointF DiagramPoint(PointF point) =>
        new((point.X - viewPadding.Width) / zoom, (point.Y - viewPadding.Height) / zoom);

    internal PointF CanvasPoint(PointF point) =>
        new(point.X * zoom + viewPadding.Width, point.Y * zoom + viewPadding.Height);

    internal void SetVisibleArea(RectangleF area)
    {
        if (visibleArea == area) return;
        visibleArea = area;
        Invalidate();
    }

    internal void SetViewportSize(Size size)
    {
        var padding = new Size(Math.Max(0, size.Width / 2), Math.Max(0, size.Height / 2));
        if (padding == viewPadding) return;
        viewPadding = padding;
        UpdateSize();
        Invalidate();
    }

    internal void SetZoom(float value)
    {
        zoom = Math.Clamp(value, 0.001f, 4);
        UpdateSize();
        Invalidate();
    }

    internal DuctDiagram()
    {
        BackgroundColor = Color.FromArgb(242, 247, 249);
    }

    internal static bool HasInlet(Component kind) => kind != Component.Source && kind != Component.Fan && !Network.IsRadiatingEquipment(kind) && kind != Component.Room;

    internal static int PortCount(Step step)
    {
        if (step.Kind is Component.Outlet or Component.Room || Network.IsRadiatingEquipment(step.Kind)) return 0;
        return step.Kind == Component.Junction
            ? (step.Branches ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length
            : 1;
    }

    internal static string PortId(Step step, int port) => $"{step.Id}.{port}";

    internal void UpdateNodes(IReadOnlyList<Step> value, Step selection)
    {
        bool openedWorksheet = !ReferenceEquals(steps, value);
        steps = value;
        if (openedWorksheet)
        {
            spectrumRows.Clear();
            operatingRows.Clear();
        }
        selected = selection;
        titles.Clear();
        Arrange(false);
        if (openedWorksheet)
        {
            var cards = steps.Select(Card).ToArray();
            if (cards.Where((card, index) => cards.Take(index).Any(previous => previous.Intersects(card))).Any())
                Arrange(true);
        }
        if (activePort != null && !steps.Any(step =>
            Enumerable.Range(1, PortCount(step)).Any(port => PortId(step, port) == activePort)))
            SelectPort(null);
        RebuildGeometry();
        UpdateSize();
        Invalidate();
    }

    internal void SetCalculation(Calculation value)
    {
        calculation = value;
        if (value != null)
        {
            var heights = steps.Select(CardHeight).ToArray();
            spectrumRows.Clear();
            cellWidths.Clear();
            operatingRows.Clear();
            foreach (var step in steps)
            {
                if (FlowRowCount(step) == 0) continue;
                operatingRows[step] = Enumerable.Range(1, FlowRowCount(step)).Select(port =>
                {
                    string prefix = FlowRowCount(step) > 1 ? $"{port}  " : "";
                    if (!value.Ports.TryGetValue(PortId(step, port), out var condition))
                        return prefix + "— CFM   — fpm   ΔP — in.w.g.";
                    string flow = condition.FlowCfm.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
                    string velocity = condition.VelocityFpm.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
                    string pressure = condition.PressureDropInWg?.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) ?? "—";
                    return $"{prefix}{flow} CFM   {velocity} fpm   ΔP {pressure} in.w.g.";
                }).ToArray();
            }
            foreach (var step in steps)
                spectrumRows.Add(step, ReadSpectrumRows(value, step)
                    .Select(row => (row.Label, row.Levels.Select(FormatLevel).ToArray())).ToList());
            if (steps.Where((step, index) => CardHeight(step) > heights[index]).Any())
            {
                var cards = steps.Select(Card).ToArray();
                if (cards.Where((card, index) => cards.Take(index).Any(previous => previous.Intersects(card))).Any())
                {
                    SeparateOverlaps();
                    RebuildGeometry();
                }
            }
            UpdateSize();
        }
        Invalidate();
    }

    private static List<(string Label, double[] Levels)> ReadSpectrumRows(Calculation value, Step step)
    {
        var rows = new List<(string, double[])>();
        if (!value.Plots.TryGetValue((step.Id, PowerView.Total), out var ports)) return rows;
        var equipment = value.Plots.GetValueOrDefault((step.Id, PowerView.Equipment));
        var aerodynamic = value.Plots.GetValueOrDefault((step.Id, PowerView.Aerodynamic));
        for (int i = 0; i < ports.Count; i++)
        {
            string prefix = ports.Count > 1 ? $"{i + 1} " : "";
            var total = ports[i];
            if (total.Attenuation != null && HasInlet(step.Kind))
                rows.Add((prefix + "Loss (dB)", total.Attenuation));
            rows.Add((prefix + (HasInlet(step.Kind) ? "Total Lw" : "Source Lw"), total.Levels));
            AddPower("Equipment", equipment?.ElementAtOrDefault(i));
            AddPower("Regenerated", aerodynamic?.ElementAtOrDefault(i));

            void AddPower(string label, PowerTrace trace)
            {
                if (trace == null || trace.Levels.All(double.IsNegativeInfinity)) return;
                if (!HasInlet(step.Kind) && total.Levels.SequenceEqual(trace.Levels)) return;
                rows.Add((prefix + label, trace.Levels));
            }
        }
        if (value.Plots.TryGetValue((step.Id, PowerView.Breakout), out var breakout))
            foreach (var trace in breakout.Where(trace => !trace.Levels.All(double.IsNegativeInfinity)))
                rows.Add(("Breakout Lw", trace.Levels));
        return rows;
    }

    internal void SelectNode(Step step)
    {
        selected = step;
        Invalidate();
    }

    internal void ClearPort() => SelectPort(null);

    internal void Tidy()
    {
        Arrange(true);
        RebuildGeometry();
        UpdateSize();
        Invalidate();
    }

    internal void ShowPalette(PointF location, string upstream = null, Step node = null, Control host = null)
    {
        palette?.Dispose();
        palette = new ContextMenu();
        IEnumerable<ButtonMenuItem> Choices(string port)
        {
            foreach (Component kind in Enum.GetValues<Component>())
            {
                if (kind == Component.Vav && !VavCatalog.HasBundledCatalog) continue;
                if (HasInlet(kind) != (port != null)) continue;
                if (kind == Component.Outlet && steps.Any(step => step.Upstream.Trim() == port)) continue;
                var item = new ButtonMenuItem { Text = ComponentName(kind) };
                item.Click += (_, _) => AddRequested?.Invoke(kind, port);
                yield return item;
            }
        }
        if (host != null && upstream == null && node != null && PortCount(node) == 1)
            upstream = PortId(node, 1);
        if (upstream != null || node == null)
            foreach (var item in Choices(upstream)) palette.Items.Add(item);
        var parent = host != null ? node : null;
        if (upstream == null && parent != null)
        {
            for (int port = 1; port <= PortCount(parent); port++)
            {
                string outlet = PortId(parent, port);
                var add = new ButtonMenuItem { Text = $"Add at #{parent.Id} outlet {port}" };
                foreach (var item in Choices(outlet)) add.Items.Add(item);
                palette.Items.Add(add);
            }
        }
        if (node != null && node.Kind != Component.Room)
        {
            var sheet = new ButtonMenuItem { Text = "Export calculations to Excel…" };
            sheet.Click += (_, _) => SpreadsheetRequested?.Invoke(node);
            palette.Items.Add(sheet);
        }
        if (node != null)
        {
            if (palette.Items.Count > 0) palette.Items.Add(new SeparatorMenuItem());
            var delete = new ButtonMenuItem { Text = "Delete component" };
            delete.Click += (_, _) => DeleteRequested?.Invoke(node);
            palette.Items.Add(delete);
        }
        PopupMenus.ShowAt(palette, host ?? this, location);
    }

    internal static string ComponentName(Component kind) => kind switch
    {
        Component.Room => "Room",
        Component.Plenum => "Acoustic plenum",
        Component.PackagedAirHandler => "Packaged air handler",
        Component.CoolingTower => "Cooling tower",
        Component.RoundDuct => "Round duct",
        Component.RectangularDuct => "Rectangular duct",
        Component.Flex => "Flexible duct",
        Component.RoundElbow => "Round elbow",
        Component.RectangularElbow => "Rectangular elbow",
        Component.InsertionLoss => "Insertion loss / silencer",
        Component.InlineSource => "Inline sound source",
        Component.Vav => "VAV terminal",
        _ => kind.ToString()
    };

    private void Arrange(bool reset)
    {
        if (!reset && steps.All(step => step.DiagramX.HasValue && step.DiagramY.HasValue)) return;
        const int columnGap = 42;
        const int branchGap = 22;
        var outlets = new Dictionary<string, (Step Node, int Port)>();
        foreach (var step in steps)
            for (int port = 1; port <= PortCount(step); port++)
                outlets[PortId(step, port)] = (step, port);

        var parents = new Dictionary<Step, (Step Node, int Port)>();
        foreach (var step in steps.Where(step => HasInlet(step.Kind)))
            if (outlets.TryGetValue(step.Upstream.Trim(), out var parent))
                parents[step] = parent;

        var children = parents.ToLookup(entry => entry.Value.Node);
        var positions = new Dictionary<Step, (int X, int Y)>();

        int Place(Step step, int depth, int top)
        {
            if (positions.ContainsKey(step)) return top;
            int x = Margin + depth * (CardWidth + columnGap);
            positions.Add(step, (x, top));
            int bottom = top;
            int? firstAligned = null;
            int lastAligned = top;
            foreach (var child in children[step].OrderBy(entry => entry.Value.Port))
            {
                if (positions.ContainsKey(child.Key)) continue;
                int portOffset = (child.Value.Port - 1) * PortSpacing;
                int childTop = Math.Max(bottom, top + portOffset);
                bottom = Place(child.Key, depth + 1, childTop) + branchGap;
                lastAligned = positions[child.Key].Y - portOffset;
                firstAligned ??= lastAligned;
            }
            // Align a straight run exactly. At a split, center the parent across
            // its ordered branch blocks after allowing for the outlet offsets.
            int y = firstAligned.HasValue ? (firstAligned.Value + lastAligned) / 2 : top;
            positions[step] = (x, y);
            return Math.Max(bottom, y + CardHeight(step));
        }

        int nextTop = Margin;
        // Roots first, then any incomplete or cyclic fragments of a worksheet.
        foreach (var step in steps.Where(step => !parents.ContainsKey(step)).Concat(steps))
            if (!positions.ContainsKey(step))
                nextTop = Place(step, 0, nextTop) + branchGap;

        var placed = reset ? new List<RectangleF>() : steps
            .Where(step => step.DiagramX.HasValue && step.DiagramY.HasValue)
            .Select(Card).ToList();
        foreach (var step in steps)
        {
            if (!reset && step.DiagramX.HasValue && step.DiagramY.HasValue) continue;
            (step.DiagramX, step.DiagramY) = positions[step];
            while (placed.Any(card => card.Intersects(Card(step))))
                step.DiagramY += CardHeight(step) + branchGap;
            placed.Add(Card(step));
        }
    }

    internal void PlaceNewNode(Step step, Step parent, Step downstream)
    {
        if (parent == null) return;
        int port = int.Parse(step.Upstream[(step.Upstream.LastIndexOf('.') + 1)..], System.Globalization.CultureInfo.InvariantCulture);
        var from = Outlet(parent, port);
        int reserveHeight = TableOffset(step) + TableRowHeight * (2 + Math.Max(1, PortCount(step)) * 4)
            + FlowRowCount(step) * TableRowHeight + 4;
        float x = from.X + 42;
        float y = from.Y - HeaderHeight - 8;
        if (downstream != null)
        {
            var to = Inlet(downstream);
            x = Math.Max(Margin, (from.X + to.X - CardWidth) / 2);
            y = Math.Min(Card(parent).Y, Card(downstream).Y) - reserveHeight - 22;
        }
        var others = steps.Where(item => item != step).ToArray();
        bool overlaps;
        do
        {
            if (y < Margin)
            {
                int shift = (int)Math.Ceiling(Margin - y);
                foreach (var item in others) item.DiagramY = (item.DiagramY ?? Margin) + shift;
                y += shift;
            }
            var candidate = new RectangleF(x - 10, y - 10, CardWidth + 20, reserveHeight + 20);
            overlaps = others.Any(item => Card(item).Intersects(candidate));
            if (overlaps) y += downstream == null ? reserveHeight + 22 : -reserveHeight - 22;
        } while (overlaps);
        step.DiagramX = (int)x;
        step.DiagramY = (int)y;
    }

    private void SeparateOverlaps()
    {
        var placed = new List<RectangleF>();
        foreach (var step in steps.OrderBy(item => item.DiagramY).ThenBy(item => item.DiagramX))
        {
            var card = Card(step);
            while (placed.Any(previous => previous.Intersects(card)))
            {
                float bottom = placed.Where(previous => previous.Intersects(card)).Max(previous => previous.Bottom);
                step.DiagramY = (int)Math.Ceiling(bottom) + 22;
                card = Card(step);
            }
            placed.Add(card);
        }
    }

    private static int FlowRowCount(Step step) =>
        step.Kind == Component.Room || Network.IsRadiatingEquipment(step.Kind) ? 0 : Math.Max(1, PortCount(step));

    private static int TableOffset(Step step) => HeaderHeight + Math.Max(1, PortCount(step)) * PortSpacing;
    private int CardHeight(Step step) => TableOffset(step) +
        TableRowHeight * (1 + Math.Max(1, spectrumRows.GetValueOrDefault(step)?.Count ?? 0) + FlowRowCount(step)) + 4;
    private RectangleF Card(Step step) => new(step.DiagramX ?? Margin, step.DiagramY ?? Margin, CardWidth, CardHeight(step));
    private static PointF Inlet(Step step) =>
        new((step.DiagramX ?? Margin), (step.DiagramY ?? Margin) + HeaderHeight + 8);

    private static PointF Outlet(Step step, int port) =>
        new((step.DiagramX ?? Margin) + CardWidth, (step.DiagramY ?? Margin) + HeaderHeight + 8 + (port - 1) * PortSpacing);

    private void UpdateSize()
    {
        Size = new Size(Math.Max(680, (int)Math.Ceiling(steps.Select(step => (Card(step).Right + Margin) * zoom).DefaultIfEmpty(0).Max()) + 2 * viewPadding.Width),
            Math.Max(320, (int)Math.Ceiling(steps.Select(step => (Card(step).Bottom + Margin) * zoom).DefaultIfEmpty(0).Max()) + 2 * viewPadding.Height));
    }

    private void RebuildGeometry()
    {
        foreach (var wire in wires) wire.Dispose();
        wires.Clear();
        incidentWires.Clear();
        outlets.Clear();
        connected.Clear();
        var parents = new Dictionary<string, (Step Node, int Port)>();
        foreach (var step in steps)
        {
            connected.Add(step.Upstream.Trim());
            for (int port = 1; port <= PortCount(step); port++)
            {
                string id = PortId(step, port);
                outlets[id] = Outlet(step, port);
                parents[id] = (step, port);
            }
        }
        foreach (var step in steps)
        {
            if (!HasInlet(step.Kind) || !parents.TryGetValue(step.Upstream.Trim(), out var parent)) continue;
            var wire = new DiagramWire(parent.Node, parent.Port, step);
            wires.Add(wire);
            Track(parent.Node, wire);
            Track(step, wire);
        }

        void Track(Step step, DiagramWire wire)
        {
            if (!incidentWires.TryGetValue(step, out var incident))
                incidentWires.Add(step, incident = new List<DiagramWire>());
            incident.Add(wire);
        }
    }

    private sealed class DiagramWire : IDisposable
    {
        private readonly Step parent;
        private readonly int port;
        private readonly Step child;
        internal GraphicsPath Path { get; private set; }
        internal RectangleF Bounds { get; private set; }

        internal DiagramWire(Step parent, int port, Step child)
        {
            this.parent = parent;
            this.port = port;
            this.child = child;
            Update();
        }

        internal void Update()
        {
            var from = Outlet(parent, port);
            var to = Inlet(child);
            float bend = Math.Max(12, Math.Abs(to.X - from.X) / 2);
            Path?.Dispose();
            Path = new GraphicsPath();
            Path.AddBezier(from, new PointF(from.X + bend, from.Y), new PointF(to.X - bend, to.Y), to);
            // A Bezier stays within its control points, including connections drawn backwards.
            float left = Math.Min(from.X, to.X - bend) - 2;
            float top = Math.Min(from.Y, to.Y) - 2;
            Bounds = new RectangleF(left, top, Math.Max(from.X + bend, to.X) + 2 - left,
                Math.Max(from.Y, to.Y) + 2 - top);
        }

        public void Dispose() => Path.Dispose();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        using var transform = g.SaveTransformState();
        g.TranslateTransform(viewPadding.Width, viewPadding.Height);
        g.ScaleTransform(zoom);
        // Some backends invalidate the entire scrollable canvas. Restrict work
        // to the actual viewport as well as the native paint clip.
        var visible = visibleArea.HasValue ? RectangleF.Intersect(e.ClipRectangle, visibleArea.Value) : e.ClipRectangle;
        var clip = new RectangleF((visible.X - viewPadding.Width) / zoom, (visible.Y - viewPadding.Height) / zoom,
            visible.Width / zoom, visible.Height / zoom);
        using var pen = new Pen(Accent, Math.Max(2, 0.7f / zoom));
        foreach (var wire in wires)
            if (wire.Bounds.Intersects(clip))
                g.DrawPath(pen, wire.Path);

        foreach (var step in steps)
        {
            var card = Card(step);
            var bounds = new RectangleF(card.X - 6, card.Y - 6, card.Width + 12, card.Height + 12);
            if (!bounds.Intersects(clip)) continue;
            g.FillRectangle(Colors.White, card);
            g.FillRectangle(step == selected ? Accent : Ink, card.X, card.Y, card.Width, 19);
            g.DrawRectangle(step == selected ? Accent : Border, card);
            // At overview scale text is smaller than a few pixels. Draw the
            // connected card silhouettes instead of thousands of unreadable cells.
            if (zoom < 0.25f) continue;
            string title = string.IsNullOrWhiteSpace(step.Name) ? ComponentName(step.Kind) : step.Name;
            DrawTitle(g, step, $"#{step.Id}  {title}", card);
            g.DrawText(detailFont, Ink, card.X + 10, card.Y + 21, ComponentName(step.Kind));

            if (HasInlet(step.Kind))
            {
                var inlet = Inlet(step);
                PaintPort(g, inlet, outlets.ContainsKey(step.Upstream.Trim()) ? Accent : Colors.DarkOrange);
                g.DrawText(detailFont, Ink, inlet.X + 10, inlet.Y - 8, "In");
            }

            for (int port = 1; port <= PortCount(step); port++)
            {
                var outlet = Outlet(step, port);
                string id = PortId(step, port);
                PaintPort(g, outlet, id == activePort ? Colors.DarkOrange : connected.Contains(id) ? Accent : Colors.White);
                g.DrawText(detailFont, Ink, outlet.X - 37, outlet.Y - 8, $"Out {port}");
            }
            if (zoom < 0.65f) continue;
            DrawSpectrum(g, step, card);
            int flowCount = FlowRowCount(step);
            for (int row = 0; row < flowCount; row++)
            {
                float y = card.Bottom - 4 - (flowCount - row) * TableRowHeight;
                g.FillRectangle(Color.FromArgb(226, 237, 240), card.X, y, card.Width, TableRowHeight);
                string text = calculation != null && operatingRows.TryGetValue(step, out var values)
                    ? values[row] : "Airflow / velocity / ΔP awaiting calculation";
                g.DrawText(detailFont, Ink, card.X + 7, y + 2, text);
            }
        }
    }

    private void DrawSpectrum(Graphics g, Step step, RectangleF card)
    {
        float top = card.Y + TableOffset(step);
        if (step.Kind == Component.Room)
        {
            g.DrawText(detailFont, Ink, card.X + 7, top + 3, "Room SPL and ear-height mapping");
            return;
        }
        const float labelWidth = 72;
        float bandWidth = (card.Width - labelWidth) / Bands.Length;
        g.FillRectangle(Color.FromArgb(226, 237, 240), card.X, top, card.Width, TableRowHeight);
        g.DrawText(detailFont, Ink, card.X + 7, top + 3, "Lw (dB)");
        for (int band = 0; band < Bands.Length; band++)
            DrawCell(Bands[band], band, top);

        if (calculation == null || !spectrumRows.TryGetValue(step, out var rows) || rows.Count == 0)
        {
            g.DrawText(detailFont, Ink, card.X + 7, top + TableRowHeight + 3, "Awaiting calculation");
            return;
        }

        for (int i = 0; i < rows.Count; i++)
            DrawRow(rows[i].Label, rows[i].Levels, top + TableRowHeight * (i + 1),
                i % 2 == 0 ? Colors.White : Color.FromArgb(242, 247, 249));

        void DrawRow(string label, string[] values, float y, Color background)
        {
            g.FillRectangle(background, card.X, y, card.Width, TableRowHeight);
            g.DrawLine(Border, card.X, y, card.Right, y);
            g.DrawText(detailFont, Ink, card.X + 7, y + 3, label);
            for (int band = 0; band < Bands.Length; band++)
            {
                DrawCell(band < values.Length ? values[band] : "—", band, y);
            }
        }

        void DrawCell(string text, int band, float y)
        {
            float x = card.X + labelWidth + bandWidth * band;
            g.DrawLine(Border, x, y, x, y + TableRowHeight);
            if (!cellWidths.TryGetValue(text, out float width))
                cellWidths.Add(text, width = detailFont.MeasureString(text).Width);
            g.DrawText(detailFont, Ink, x + (bandWidth - width) / 2, y + 3, text);
        }
    }

    private static string FormatLevel(double level) => double.IsFinite(level)
        ? Math.Round(level, MidpointRounding.AwayFromZero).ToString("0", System.Globalization.CultureInfo.InvariantCulture)
        : double.IsNegativeInfinity(level) ? "−∞" : "—";

    private void DrawTitle(Graphics graphics, Step step, string title, RectangleF card)
    {
        if (!titles.TryGetValue(step, out string line))
        {
            line = title;
            while (line.Length > 1 && titleFont.MeasureString(line).Width > card.Width - 18)
                line = line.EndsWith("…") ? line[..^2] + "…" : line[..^1] + "…";
            titles.Add(step, line);
        }
        graphics.DrawText(titleFont, Colors.White, card.X + 9, card.Y + 3, line);
    }

    private static void PaintPort(Graphics g, PointF center, Color fill)
    {
        var circle = new RectangleF(center.X - 5, center.Y - 5, 10, 10);
        g.FillEllipse(fill, circle);
        g.DrawEllipse(Accent, circle);
    }

    private bool Near(PointF a, PointF b) =>
        Math.Abs(a.X - b.X) <= Math.Max(5, 10 / zoom) && Math.Abs(a.Y - b.Y) <= Math.Max(5, 9 / zoom);

    private void SelectPort(string port)
    {
        activePort = port;
        PortSelected?.Invoke(port);
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        var location = DiagramPoint(e.Location);
        clickNode = null;
        dragMoved = false;
        if ((e.Buttons & MouseButtons.Primary) != 0 && (e.Modifiers & Keys.Shift) != 0)
        {
            panning = true;
            panOrigin = PointToScreen(e.Location);
            PanStarted?.Invoke();
            CaptureMouse();
            e.Handled = true;
            return;
        }
        bool context = (e.Buttons & MouseButtons.Alternate) != 0;
        if (!context && (e.Buttons & MouseButtons.Primary) == 0) return;

        foreach (var step in steps.Reverse())
            for (int port = 1; port <= PortCount(step); port++)
            {
                if (!Near(location, Outlet(step, port))) continue;
                if (!context) clickNode = step;
                string id = PortId(step, port);
                SelectPort(id);
                Selected?.Invoke(step);
                if (context)
                    ShowPalette(e.Location, id, step);
                e.Handled = true;
                return;
            }

        foreach (var step in steps.Reverse())
        {
            if (!context && activePort != null && HasInlet(step.Kind) && Near(location, Inlet(step)))
            {
                ConnectionRequested?.Invoke(activePort, step);
                e.Handled = true;
                return;
            }

            var card = Card(step);
            if (!card.Contains(location)) continue;
            if (!context) clickNode = step;
            SelectPort(null);
            Selected?.Invoke(step);
            if (context)
            {
                ShowPalette(e.Location, node: step);
            }
            else
            {
                dragging = step;
                dragOffset = new PointF(location.X - card.X, location.Y - card.Y);
            }
            e.Handled = true;
            return;
        }

        SelectPort(null);
        if (context) ShowPalette(e.Location);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (panning)
        {
            if ((e.Buttons & MouseButtons.Primary) == 0)
            {
                panning = false;
                if (IsMouseCaptured) ReleaseMouseCapture();
                return;
            }
            // Screen coordinates stay fixed while scrolling moves the canvas.
            var point = PointToScreen(e.Location);
            PanRequested?.Invoke(new PointF(point.X - panOrigin.X, point.Y - panOrigin.Y));
            e.Handled = true;
            return;
        }
        if (dragging == null) return;
        if ((e.Buttons & MouseButtons.Primary) == 0)
        {
            FinishDrag();
            return;
        }
        var location = DiagramPoint(e.Location);
        int x = Math.Clamp((int)(location.X - dragOffset.X), 16, 100000);
        int y = Math.Clamp((int)(location.Y - dragOffset.Y), 16, 100000);
        dragMoved |= x != dragging.DiagramX || y != dragging.DiagramY;
        dragging.DiagramX = x;
        dragging.DiagramY = y;
        for (int port = 1; port <= PortCount(dragging); port++)
            outlets[PortId(dragging, port)] = Outlet(dragging, port);
        if (incidentWires.TryGetValue(dragging, out var incident))
            foreach (var wire in incident) wire.Update();
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (panning)
        {
            panning = false;
            if (IsMouseCaptured) ReleaseMouseCapture();
            e.Handled = true;
            return;
        }
        var clicked = !dragMoved ? clickNode : null;
        clickNode = null;
        FinishDrag();
        if (clicked != null) CenterRequested?.Invoke(clicked);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (e.Delta.Height != 0)
        {
            ZoomRequested?.Invoke(MathF.Pow(1.15f, e.Delta.Height), e.Location);
            e.Handled = true;
            return;
        }
        base.OnMouseWheel(e);
    }

    private void FinishDrag()
    {
        if (dragging == null) return;
        dragging = null;
        UpdateSize();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            palette?.Dispose();
            foreach (var wire in wires) wire.Dispose();
            titleFont.Dispose();
            detailFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
