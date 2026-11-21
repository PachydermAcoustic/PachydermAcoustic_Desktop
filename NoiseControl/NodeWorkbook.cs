using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using Pachyderm_Noise_Control;

namespace Pachyderm.Desktop.Noise;

internal sealed class NodeWorkbook
{
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private readonly Sheet summary = new("Results");
    private readonly Sheet forward = new("Forward path");
    private readonly Sheet math = new("Power calculations");

    internal static NodeWorkbook Calculate(IReadOnlyList<Step> ordered, HashSet<int> path, int target)
    {
        var book = new NodeWorkbook();
        var steps = ordered.ToDictionary(step => step.Id);
        var targetStep = steps[target];
        book.summary.Text($"Component {target} · {targetStep.Name}");
        book.summary.Text("Full-network solve. Results show the selected path and include incoming sound from other branches.");
        book.summary.Text("Edit source powers or transfer inputs on Power calculations. Re-export after geometry, fitting, or catalog changes.");
        book.summary.Text("Octave-band sound power (dB re 1 pW). −∞ is silence. Unknown is unavailable.");
        book.summary.Header();
        book.math.Text("Source spectra and transfer inputs are resolved by Pachyderm for the exported model.");
        book.math.Text("Transfer loss is cumulative through the model. Negative values represent gain.");
        book.math.Header();
        book.forward.Text($"Forward duct calculation · component {target} {targetStep.Name}");
        book.forward.Text("Sound travels from the source toward the selected component. Noise returning from downstream fittings and other branches is excluded.");
        book.forward.Text("dB re 1 pW. Edit losses and source levels to recompute this path.");
        book.forward.Header();
        var selectedPorts = ordered.Where(step => path.Contains(step.Id) && DuctDiagram.HasInlet(step.Kind))
            .Select(step => step.Upstream.Trim()).ToHashSet();
        var forwardPorts = new Dictionary<string, (int Row, int Path, int Node)>();
        Duct_Model.NoiseAudit trace = null;
        var results = new List<(int Id, string Name, int Row, double[] Levels)>();
        Network.Solve(ordered, (id, view, port, levels, attenuation, state, model, diffuser, segments) =>
        {
            if (!path.Contains(id)) return;
            if (Network.IsRadiatingEquipment(steps[id].Kind))
            {
                string name = $"{id} {steps[id].Name} · {view}";
                int row = book.math.Values(name + " · radiated equipment Lw (Pachyderm)", levels);
                if (view == PowerView.Total)
                    book.forward.Values("Standalone radiated equipment Lw (Pachyderm)", levels);
                results.Add((id, name, row, levels));
                return;
            }
            trace ??= model.CaptureNoiseAudit();
            string label = $"{id} {steps[id].Name} {port} · {view}";
            if (view == PowerView.Total && (id == target || selectedPorts.Contains($"{id}.{port.Substring(4)}")))
                book.Forward(steps[id], port, state, trace, attenuation, diffuser, forwardPorts);
            book.math.Text(label);
            int output;
            if (segments != null)
            {
                var radiated = new List<int>();
                foreach (var segment in segments)
                {
                    var inputs = trace.BreakoutInputs(segment.PathId, segment.NodeId);
                    int incident = book.Contributions(trace.BreakoutIncident(segment.PathId, segment.NodeId), PowerView.Total);
                    if (inputs[4] != null)
                    {
                        int regen = book.math.Values("Breakout regenerated Lw", inputs[4]);
                        incident = book.math.Sum("Incident with regeneration", new[] { incident, regen });
                    }
                    int tl = book.math.Values("Wall transmission loss (dB)", inputs[0]);
                    int lining = book.math.Values("Lagging loss (dB)", inputs[1]);
                    int area = book.math.Values("Radiating area ratio × segment weight", inputs[2]);
                    int longitudinal = book.math.Values("Longitudinal attenuation (dB)", inputs[3]);
                    int k = book.math.Formulas("Longitudinal exponent k", c => $"{c}{longitudinal}*LN(10)/10");
                    int factor = book.math.Formulas("Effective fraction", c =>
                        $"IF(ABS({c}{k})<0.0000001,1-{c}{k}/2+{c}{k}^2/6,(1-EXP(-{c}{k}))/{c}{k})");
                    radiated.Add(book.math.Formulas($"Radiated Lw · path {segment.PathId + 1}, node {segment.NodeId}", c =>
                        $"IF({c}{area}=0,\"−∞\",IF(ISNUMBER({c}{incident}),{c}{incident}-{c}{tl}-{c}{lining}+10*LOG10({c}{area}*{c}{factor}),{c}{incident}))",
                        segment.BreakoutLevels));
                }
                output = book.math.Sum("Combined breakout Lw", radiated, levels);
            }
            else
            {
                int incident = book.Contributions(trace.At(state.PathId, state.ModelNode), view);
                if (steps[id].Kind == Component.Outlet)
                {
                    int loss = book.math.Values("End reflection loss (dB)", attenuation);
                    int entering = incident;
                    incident = book.math.Formulas("Transmitted duct Lw", c =>
                        $"IF(ISNUMBER({c}{entering}),{c}{entering}-{c}{loss},{c}{entering})");
                }
                var terms = new List<int> { incident };
                if (diffuser != null) terms.Add(book.math.Values("Diffuser sound power (Pachyderm)", diffuser));
                output = book.math.Sum("Resulting Lw", terms, levels);
            }

            results.Add((id, label, output, levels));
            if (attenuation != null && view == PowerView.Total) book.math.Values("Component attenuation shown on node (dB)", attenuation);
        });
        if (!results.Any(result => result.Id == target))
            throw new InvalidOperationException("The selected component has no calculated spectra.");
        foreach (var result in results.OrderByDescending(value => value.Id == target))
            book.summary.Formulas(result.Name, c => $"'Power calculations'!{c}{result.Row}", result.Levels);
        return book;
    }

    private void Forward(Step step, string port, Pachyderm_Noise_Control.State state, Duct_Model.NoiseAudit trace,
        double[] loss, double[] diffuser, Dictionary<string, (int Row, int Path, int Node)> ports)
    {
        forward.Text($"{step.Id} {step.Name} {port}");
        string key = step.Kind == Component.Outlet ? null : $"{step.Id}.{port.Substring(4)}";
        if (!DuctDiagram.HasInlet(step.Kind))
        {
            var sources = trace.At(state.PathId, state.ModelNode).Where(entry => entry.IsLocal);
            int starting = forward.Sum("Source discharge Lw",
                sources.Select(entry => forward.Values($"Source {entry.SourceId} · emitted Lw", entry.Emitted)).ToArray());
            ports[key] = (starting, state.PathId, state.ModelNode);
            return;
        }

        var up = ports[step.Upstream.Trim()];
        int entering = forward.Formulas("Entering Lw", c => $"{c}{up.Row}");
        bool terminal = step.Kind == Component.Outlet;
        int attenuation = forward.Values(terminal ? "End reflection loss" : "Forward attenuation",
            terminal ? loss : trace.ForwardLoss(up.Path, up.Node, state.ModelNode));
        int transmitted = forward.Formulas("Transmitted Lw", c =>
            $"IF(ISNUMBER({c}{entering}),{c}{entering}-{c}{attenuation},{c}{entering})");
        var terms = new List<int> { transmitted };
        if (terminal)
        {
            if (diffuser != null) terms.Add(forward.Values("Diffuser self-noise Lw", diffuser));
        }
        else
        {
            foreach (var source in trace.ForwardSources(up.Path, up.Node, state.ModelNode))
                terms.Add(forward.Values($"Local source {source.SourceId} · Lw at outlet", source.Received));
        }
        int leaving = forward.Sum("Leaving Lw", terms);
        if (!terminal) ports[key] = (leaving, state.PathId, state.ModelNode);
    }

    private int Contributions(IReadOnlyList<Duct_Model.NoiseContribution> entries, PowerView view)
    {
        var received = new List<int>();
        foreach (var entry in entries)
        {
            if (view == PowerView.Equipment && entry.Type != Duct_Model.NoiseType.Equipment ||
                view == PowerView.Aerodynamic && entry.Type != Duct_Model.NoiseType.Aerodynamic) continue;
            int source = math.Values($"Source {entry.SourceId} · {entry.Type} emitted Lw", entry.Emitted);
            int loss = math.Values("Path transfer loss (dB)", entry.Emitted.Zip(entry.Received,
                (start, end) => double.IsNegativeInfinity(start) && double.IsNegativeInfinity(end) ? 0 : start - end).ToArray());
            received.Add(math.Formulas($"Source {entry.SourceId} received Lw", c =>
                $"IF({c}{source}=\"−∞\",\"−∞\",IF(AND(ISNUMBER({c}{source}),ISNUMBER({c}{loss})),{c}{source}-{c}{loss},\"Unknown\"))",
                entry.Received));
        }
        return math.Sum("Combined incident Lw", received);
    }

    internal void Save(string path)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                const string main = "application/vnd.openxmlformats-officedocument.spreadsheetml.";
                XNamespace types = "http://schemas.openxmlformats.org/package/2006/content-types";
                Add(zip, "[Content_Types].xml", new XElement(types + "Types",
                    new XElement(types + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                    new XElement(types + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
                    Override("/xl/workbook.xml", main + "sheet.main+xml"),
                    Override("/xl/worksheets/sheet1.xml", main + "worksheet+xml"),
                    Override("/xl/worksheets/sheet2.xml", main + "worksheet+xml"),
                    Override("/xl/worksheets/sheet3.xml", main + "worksheet+xml")));
                XElement Override(string name, string type) => new(types + "Override", new XAttribute("PartName", name), new XAttribute("ContentType", type));
                Add(zip, "_rels/.rels", Relationships(("rId1", "officeDocument", "xl/workbook.xml")));
                Add(zip, "xl/_rels/workbook.xml.rels", Relationships(("rId1", "worksheet", "worksheets/sheet1.xml"),
                    ("rId2", "worksheet", "worksheets/sheet2.xml"), ("rId3", "worksheet", "worksheets/sheet3.xml")));
                Add(zip, "xl/workbook.xml", new XElement(S + "workbook", new XElement(S + "sheets",
                    SheetLink(summary.Name, 1), SheetLink(forward.Name, 3), SheetLink(math.Name, 2)),
                    new XElement(S + "calcPr", new XAttribute("fullCalcOnLoad", 1))));
                Add(zip, "xl/worksheets/sheet1.xml", summary.Xml());
                Add(zip, "xl/worksheets/sheet2.xml", math.Xml());
                Add(zip, "xl/worksheets/sheet3.xml", forward.Xml());
            }
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    private static XElement SheetLink(string name, int id) => new(S + "sheet", new XAttribute("name", name),
        new XAttribute("sheetId", id), new XAttribute(R + "id", $"rId{id}"));

    private static XElement Relationships(params (string Id, string Type, string Target)[] items)
    {
        XNamespace ns = "http://schemas.openxmlformats.org/package/2006/relationships";
        return new XElement(ns + "Relationships", items.Select(item => new XElement(ns + "Relationship",
            new XAttribute("Id", item.Id), new XAttribute("Type", R.NamespaceName + "/" + item.Type), new XAttribute("Target", item.Target))));
    }

    private static void Add(ZipArchive zip, string name, XElement data)
    {
        using var stream = zip.CreateEntry(name).Open();
        new XDocument(data).Save(stream);
    }

    private sealed class Sheet
    {
        private readonly List<XElement> rows = new();
        internal string Name { get; }
        internal Sheet(string name) => Name = name;

        internal void Text(string text) => Row(text);
        internal void Header() => Row("Calculation / input", new[] { "63 Hz", "125 Hz", "250 Hz", "500 Hz",
            "1 kHz", "2 kHz", "4 kHz", "8 kHz" }.Select(value => Cell(value)).ToArray());
        internal int Values(string label, double[] values) => Row(label, values.Select(value => Cell(value)).ToArray());
        internal int Formulas(string label, Func<char, string> formula, double[] cached = null) => Row(label,
            Enumerable.Range(0, 8).Select(band => Cell(cached?[band], formula((char)('B' + band)))).ToArray());

        internal int Sum(string label, IReadOnlyList<int> terms, double[] cached = null)
        {
            if (terms.Count == 0) return Values(label, Enumerable.Repeat(double.NegativeInfinity, 8).ToArray());
            int first = rows.Count + 1;
            foreach (int term in terms)
                Formulas($"Linear power from row {term} (pW)", c =>
                    $"IF(ISNUMBER({c}{term}),10^({c}{term}/10),IF({c}{term}=\"−∞\",0,\"Unknown\"))");
            int last = rows.Count;
            return Formulas(label, c =>
                $"IF(COUNT({c}{first}:{c}{last})<{terms.Count},\"Unknown\",IF(SUM({c}{first}:{c}{last})=0,\"−∞\",10*LOG10(SUM({c}{first}:{c}{last}))))", cached);
        }

        private int Row(string label, params XElement[] cells)
        {
            int index = rows.Count + 1;
            var all = new[] { Cell(label) }.Concat(cells).ToArray();
            for (int col = 0; col < all.Length; col++) all[col].SetAttributeValue("r", $"{(char)('A' + col)}{index}");
            rows.Add(new XElement(S + "row", new XAttribute("r", index), all));
            return index;
        }

        private static XElement Cell(object value, string formula = null)
        {
            var cell = new XElement(S + "c");
            if (formula != null) cell.Add(new XElement(S + "f", formula));
            if (value is double number && double.IsFinite(number))
                cell.Add(new XElement(S + "v", number.ToString("R", CultureInfo.InvariantCulture)));
            else if (value != null)
            {
                string text = value is double level ? double.IsNegativeInfinity(level) ? "−∞" : "Unknown" : (string)value;
                if (formula == null)
                {
                    cell.SetAttributeValue("t", "inlineStr");
                    cell.Add(new XElement(S + "is", new XElement(S + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text)));
                }
                else
                {
                    cell.SetAttributeValue("t", "str");
                    cell.Add(new XElement(S + "v", text));
                }
            }
            return cell;
        }

        internal XElement Xml() => new(S + "worksheet",
            new XElement(S + "cols", Column(1, 1, 62), Column(2, 9, 19)),
            new XElement(S + "sheetData", rows));

        private static XElement Column(int min, int max, int width) => new(S + "col", new XAttribute("min", min),
            new XAttribute("max", max), new XAttribute("width", width), new XAttribute("customWidth", 1));
    }
}

