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
        book.math.Text("Power calculations");
        book.math.Text("Source spectra and transfer inputs are resolved by Pachyderm. Shaded numeric cells are editable inputs.");
        book.math.Text("Transfer loss is cumulative through the model. Negative values represent gain.");
        book.math.Text("Use the + outline controls to expand calculation details. Display rounding does not change calculation precision.");
        book.math.Header();
        book.forward.Text($"Forward duct calculation · component {target} {targetStep.Name}");
        book.forward.Text("Sound travels from the source toward the selected component. Noise returning from downstream fittings and other branches is excluded.");
        book.forward.Text("dB re 1 pW. Edit losses and source levels to recompute this path.");
        book.forward.Text("Use the + outline controls to inspect entering power and intermediate arithmetic.");
        book.forward.Header();
        var selectedPorts = ordered.Where(step => path.Contains(step.Id) && DuctDiagram.HasInlet(step.Kind))
            .Select(step => step.Upstream.Trim()).ToHashSet();
        var forwardPorts = new Dictionary<string, (int Row, int Path, int Node)>();
        Duct_Model.NoiseAudit trace = null;
        var results = new List<(int Id, string Port, PowerView View, string Description, int Row, double[] Levels)>();
        Network.Solve(ordered, (id, view, port, levels, attenuation, state, model, diffuser, segments) =>
        {
            if (!path.Contains(id)) return;
            if (Network.IsRadiatingEquipment(steps[id].Kind))
            {
                string name = $"{id} {steps[id].Name} · {PowerLabel(view)}";
                int row = book.math.Values(name + " · radiated equipment Lw (Pachyderm)", levels);
                if (view == PowerView.Total)
                    book.forward.Values("Standalone radiated equipment Lw (Pachyderm)", levels);
                results.Add((id, "Radiated equipment", view, null, row, levels));
                return;
            }
            trace ??= model.CaptureNoiseAudit();
            string label = $"{id} {steps[id].Name} {port} · {PowerLabel(view)}";
            if (view == PowerView.Total && (id == target || selectedPorts.Contains($"{id}.{port.Substring(4)}")))
                book.Forward(steps[id], port, state, trace, attenuation, diffuser, forwardPorts);
            book.math.Text(label);
            int detailStart = book.math.Count + 1;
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

            book.math.Details(detailStart, output - 1);
            book.math.Emphasize(output);
            string description = null;
            if (state != null)
            {
                var section = DuctPort.Read(state, null);
                string size = section.HeightIn == 0 ? $"Diameter {section.WidthIn:0.##} in" : $"{section.WidthIn:0.##} × {section.HeightIn:0.##} in";
                description = $"{size}; lining {section.LiningIn:0.##} in; {section.FlowCfm:0} CFM";
                if (steps[id].Kind is Component.RoundDuct or Component.RectangularDuct or Component.Flex)
                    description += $"; length {steps[id].LengthFt:0.##} ft";
            }
            results.Add((id, port, view, description, output, levels));
            if (attenuation != null && view == PowerView.Total) book.math.Values("Component attenuation shown on node (dB)", attenuation);
        });
        if (!results.Any(result => result.Id == target))
            throw new InvalidOperationException("The selected component has no calculated spectra.");
        foreach (var component in results.OrderByDescending(value => value.Id == target).GroupBy(value => (value.Id, value.Port)))
        {
            string port = string.IsNullOrEmpty(component.Key.Port) ? "" : $" · {component.Key.Port}";
            book.summary.Text($"{component.Key.Id} — {steps[component.Key.Id].Name}{port}");
            if (component.First().Description != null) book.summary.Text(component.First().Description, note: true);
            foreach (var result in component.OrderBy(value => value.View))
            {
                int row = book.summary.Formulas(PowerLabel(result.View), c => $"'Power calculations'!{c}{result.Row}", result.Levels);
                if (result.View == PowerView.Total) book.summary.Emphasize(row);
            }
            book.summary.Blank();
        }
        return book;
    }

    private static string PowerLabel(PowerView view) => view switch
    {
        PowerView.Aerodynamic => "Regenerated",
        PowerView.Breakout => "Breakout (radiated)",
        _ => view.ToString()
    };

    private void Forward(Step step, string port, Pachyderm_Noise_Control.State state, Duct_Model.NoiseAudit trace,
        double[] loss, double[] diffuser, Dictionary<string, (int Row, int Path, int Node)> ports)
    {
        forward.Text($"{step.Id} {step.Name} {port}");
        string key = step.Kind == Component.Outlet ? null : $"{step.Id}.{port.Substring(4)}";
        if (!DuctDiagram.HasInlet(step.Kind))
        {
            int detailStart = forward.Count + 1;
            var sources = trace.At(state.PathId, state.ModelNode).Where(entry => entry.IsLocal);
            int starting = forward.Sum("Source discharge Lw",
                sources.Select(entry => forward.Values($"Source {entry.SourceId} · emitted Lw", entry.Emitted)).ToArray());
            forward.Details(detailStart, starting - 1);
            ports[key] = (starting, state.PathId, state.ModelNode);
            return;
        }

        var up = ports[step.Upstream.Trim()];
        int entering = forward.Formulas("Entering Lw", c => $"{c}{up.Row}");
        forward.Details(entering, entering);
        bool terminal = step.Kind == Component.Outlet;
        int attenuation = forward.Values(terminal ? "End reflection loss" : "Forward attenuation",
            terminal ? loss : trace.ForwardLoss(up.Path, up.Node, state.ModelNode));
        int transmitted = forward.Formulas("Transmitted Lw", c =>
            $"IF(ISNUMBER({c}{entering}),{c}{entering}-{c}{attenuation},{c}{entering})");
        forward.Details(transmitted, transmitted);
        var terms = new List<int> { transmitted };
        if (terminal)
        {
            if (diffuser != null) terms.Add(forward.Values("Diffuser self-noise Lw", diffuser));
        }
        else
        {
            foreach (var source in trace.ForwardSources(up.Path, up.Node, state.ModelNode))
                terms.Add(forward.Values($"{(source.Type == Duct_Model.NoiseType.Aerodynamic ? "Regenerated" : "Equipment")} source {source.SourceId} · Lw", source.Received));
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
            string type = entry.Type == Duct_Model.NoiseType.Aerodynamic ? "Regenerated" : entry.Type.ToString();
            int source = math.Values($"Source {entry.SourceId} · {type} emitted Lw", entry.Emitted);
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
                    Override("/xl/worksheets/sheet3.xml", main + "worksheet+xml"),
                    Override("/xl/styles.xml", main + "styles+xml")));
                XElement Override(string name, string type) => new(types + "Override", new XAttribute("PartName", name), new XAttribute("ContentType", type));
                Add(zip, "_rels/.rels", Relationships(("rId1", "officeDocument", "xl/workbook.xml")));
                Add(zip, "xl/_rels/workbook.xml.rels", Relationships(("rId1", "worksheet", "worksheets/sheet1.xml"),
                    ("rId2", "worksheet", "worksheets/sheet2.xml"), ("rId3", "worksheet", "worksheets/sheet3.xml"),
                    ("rId4", "styles", "styles.xml")));
                Add(zip, "xl/workbook.xml", new XElement(S + "workbook", new XElement(S + "sheets",
                    SheetLink(summary.Name, 1), SheetLink(forward.Name, 3), SheetLink(math.Name, 2)),
                    new XElement(S + "definedNames", new[] { summary, forward, math }.Select((sheet, index) =>
                        new XElement(S + "definedName", new XAttribute("name", "_xlnm.Print_Titles"),
                            new XAttribute("localSheetId", index), $"'{sheet.Name}'!$1:${sheet.HeaderRow}"))),
                    new XElement(S + "calcPr", new XAttribute("fullCalcOnLoad", 1))));
                Add(zip, "xl/styles.xml", Styles());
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

    // Style indices are shared by all sheets. Only displayed precision changes;
    // stored values and calculation formulas retain their original precision.
    private enum Style { Label, Number, Title, Note, Header, Section, TotalLabel, TotalNumber, Level, Input }

    private static XElement Styles()
    {
        XElement Font(int size, string color, bool bold = false) => new(S + "font",
            new XElement(S + "sz", new XAttribute("val", size)), new XElement(S + "name", new XAttribute("val", "Calibri")),
            new XElement(S + "color", new XAttribute("rgb", color)), bold ? new XElement(S + "b") : null);
        XElement Fill(string color) => new(S + "fill", new XElement(S + "patternFill", new XAttribute("patternType", "solid"),
            new XElement(S + "fgColor", new XAttribute("rgb", color)), new XElement(S + "bgColor", new XAttribute("indexed", 64))));
        XElement Format(int font = 0, int fill = 0, int number = 0, bool wrap = false, bool right = false) => new(S + "xf",
            new XAttribute("fontId", font), new XAttribute("fillId", fill), new XAttribute("borderId", 0),
            new XAttribute("numFmtId", number), new XAttribute("xfId", 0), new XAttribute("applyFont", 1),
            new XAttribute("applyFill", 1), new XAttribute("applyNumberFormat", 1), new XAttribute("applyAlignment", 1),
            new XElement(S + "alignment", new XAttribute("vertical", "center"),
                new XAttribute("horizontal", right ? "right" : "left"), new XAttribute("wrapText", wrap ? 1 : 0)));
        return new XElement(S + "styleSheet",
            new XElement(S + "numFmts", new XAttribute("count", 1),
                new XElement(S + "numFmt", new XAttribute("numFmtId", 164), new XAttribute("formatCode", "0.####"))),
            new XElement(S + "fonts", new XAttribute("count", 5), Font(11, "FF253746"), Font(16, "FF253746", true),
                Font(10, "FF526575"), Font(11, "FFFFFFFF", true), Font(11, "FF253746", true)),
            new XElement(S + "fills", new XAttribute("count", 4),
                new XElement(S + "fill", new XElement(S + "patternFill", new XAttribute("patternType", "none"))),
                new XElement(S + "fill", new XElement(S + "patternFill", new XAttribute("patternType", "gray125"))),
                Fill("FF253F50"), Fill("FFEAF0F4")),
            new XElement(S + "borders", new XAttribute("count", 1), new XElement(S + "border",
                new XElement(S + "left"), new XElement(S + "right"), new XElement(S + "top"), new XElement(S + "bottom"), new XElement(S + "diagonal"))),
            new XElement(S + "cellStyleXfs", new XAttribute("count", 1), new XElement(S + "xf",
                new XAttribute("numFmtId", 0), new XAttribute("fontId", 0), new XAttribute("fillId", 0), new XAttribute("borderId", 0))),
            new XElement(S + "cellXfs", new XAttribute("count", 10),
                Format(wrap: true), Format(number: 164, right: true), Format(font: 1, wrap: true), Format(font: 2, wrap: true),
                Format(font: 3, fill: 2), Format(font: 4, fill: 3, wrap: true), Format(font: 4),
                Format(font: 4, number: 1, right: true), Format(number: 1, right: true), Format(number: 164, fill: 3, right: true)),
            new XElement(S + "cellStyles", new XAttribute("count", 1), new XElement(S + "cellStyle",
                new XAttribute("name", "Normal"), new XAttribute("xfId", 0), new XAttribute("builtinId", 0))));
    }

    private sealed class Sheet
    {
        private readonly List<XElement> rows = new();
        private readonly List<string> merges = new();
        internal string Name { get; }
        internal int Count => rows.Count;
        internal int HeaderRow { get; private set; }
        internal Sheet(string name) => Name = name;

        internal void Text(string text, bool note = false)
        {
            int row = Row(text);
            var style = row == 1 ? Style.Title : HeaderRow == 0 || note ? Style.Note : Style.Section;
            rows[row - 1].Element(S + "c").SetAttributeValue("s", (int)style);
            rows[row - 1].SetAttributeValue("ht", style == Style.Title ? 32 : note ? 22 : 30);
            merges.Add($"A{row}:I{row}");
        }
        internal void Blank()
        {
            int row = Row("");
            rows[row - 1].SetAttributeValue("ht", 10);
        }
        internal void Header()
        {
            HeaderRow = Row("Component / power", new[] { "63 Hz", "125 Hz", "250 Hz", "500 Hz",
                "1 kHz", "2 kHz", "4 kHz", "8 kHz" }.Select(value => Cell(value)).ToArray());
            foreach (var cell in rows[HeaderRow - 1].Elements(S + "c")) cell.SetAttributeValue("s", (int)Style.Header);
            rows[HeaderRow - 1].SetAttributeValue("ht", 25);
        }
        internal int Values(string label, double[] values)
        {
            int row = Row(label, values.Select(value => Cell(value)).ToArray());
            foreach (var cell in rows[row - 1].Elements(S + "c").Skip(1))
                cell.SetAttributeValue("s", (int)(Name == "Power calculations" ? Style.Input : Style.Level));
            return row;
        }
        internal int Formulas(string label, Func<char, string> formula, double[] cached = null) => Row(label,
            Enumerable.Range(0, 8).Select(band => Cell(cached?[band], formula((char)('B' + band)))).ToArray());

        internal void Emphasize(int index)
        {
            foreach (var cell in rows[index - 1].Elements(S + "c"))
                cell.SetAttributeValue("s", (int)(cell == rows[index - 1].Element(S + "c") ? Style.TotalLabel : Style.TotalNumber));
        }

        internal void Details(int first, int last)
        {
            for (int index = first; index <= last; index++)
            {
                rows[index - 1].SetAttributeValue("outlineLevel", 1);
                rows[index - 1].SetAttributeValue("hidden", 1);
                rows[index - 1].Attribute("collapsed")?.Remove();
            }
            // Excel places the expand control on the following visible result.
            if (first <= last && last < rows.Count) rows[last].SetAttributeValue("collapsed", 1);
        }

        internal int Sum(string label, IReadOnlyList<int> terms, double[] cached = null)
        {
            if (terms.Count == 0) return Values(label, Enumerable.Repeat(double.NegativeInfinity, 8).ToArray());
            int first = rows.Count + 1;
            foreach (int term in terms)
                Formulas($"Linear power from row {term} (pW)", c =>
                    $"IF(ISNUMBER({c}{term}),10^({c}{term}/10),IF({c}{term}=\"−∞\",0,\"Unknown\"))");
            int last = rows.Count;
            int result = Formulas(label, c =>
                $"IF(COUNT({c}{first}:{c}{last})<{terms.Count},\"Unknown\",IF(SUM({c}{first}:{c}{last})=0,\"−∞\",10*LOG10(SUM({c}{first}:{c}{last}))))", cached);
            Details(first, last);
            Emphasize(result);
            return result;
        }

        private int Row(string label, params XElement[] cells)
        {
            int index = rows.Count + 1;
            var all = new[] { Cell(label) }.Concat(cells).ToArray();
            for (int col = 0; col < all.Length; col++)
            {
                all[col].SetAttributeValue("r", $"{(char)('A' + col)}{index}");
                all[col].SetAttributeValue("s", (int)(col == 0 ? Style.Label : Name == "Power calculations" ? Style.Number : Style.Level));
            }
            rows.Add(new XElement(S + "row", new XAttribute("r", index), new XAttribute("ht", Name == "Power calculations" ? 30 : 22),
                new XAttribute("customHeight", 1), all));
            if (index > 1 && (string)rows[index - 2].Attribute("hidden") == "1")
                rows[index - 1].SetAttributeValue("collapsed", 1);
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
            new XElement(S + "sheetPr", new XElement(S + "outlinePr", new XAttribute("summaryBelow", 1)),
                new XElement(S + "pageSetUpPr", new XAttribute("fitToPage", 1))),
            new XElement(S + "sheetViews", new XElement(S + "sheetView", new XAttribute("workbookViewId", 0),
                new XAttribute("showGridLines", 0), new XElement(S + "pane", new XAttribute("xSplit", 1),
                    new XAttribute("ySplit", HeaderRow), new XAttribute("topLeftCell", $"B{HeaderRow + 1}"),
                    new XAttribute("activePane", "bottomRight"), new XAttribute("state", "frozen")),
                new XElement(S + "selection", new XAttribute("pane", "bottomRight"),
                    new XAttribute("activeCell", $"B{HeaderRow + 1}"), new XAttribute("sqref", $"B{HeaderRow + 1}")))),
            new XElement(S + "sheetFormatPr", new XAttribute("defaultRowHeight", 30), new XAttribute("outlineLevelRow", 1)),
            new XElement(S + "cols", Column(1, 1, 48), Column(2, 9, 10)),
            new XElement(S + "sheetData", rows),
            new XElement(S + "mergeCells", new XAttribute("count", merges.Count),
                merges.Select(range => new XElement(S + "mergeCell", new XAttribute("ref", range)))),
            new XElement(S + "printOptions", new XAttribute("horizontalCentered", 1)),
            new XElement(S + "pageMargins", new XAttribute("left", .3), new XAttribute("right", .3),
                new XAttribute("top", .4), new XAttribute("bottom", .4), new XAttribute("header", .2), new XAttribute("footer", .2)),
            new XElement(S + "pageSetup", new XAttribute("orientation", "landscape"),
                new XAttribute("fitToWidth", 1), new XAttribute("fitToHeight", 0)));

        private static XElement Column(int min, int max, int width) => new(S + "col", new XAttribute("min", min),
            new XAttribute("max", max), new XAttribute("width", width), new XAttribute("customWidth", 1));
    }
}

