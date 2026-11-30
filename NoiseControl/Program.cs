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
using System.ComponentModel;
using Eto.Drawing;
using Eto.Forms;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Pachyderm_Acoustic.Utilities;
using Pachyderm_Acoustic.Pach_Graphics;

namespace Pachyderm.Desktop.Noise;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.FirstOrDefault() == "--mcp-stdio")
            return DuctMcpServer.Bridge(args);

        var app = DesktopApplication.Create();
        ModelViewport.RegisterPlatform();
        app.Run(new Worksheet());
        return 0;
    }
}

internal sealed class Worksheet : Form
{
    private const string DiagramNavigation = "Shift-drag to pan · Scroll to zoom · Right-click the diagram or a duct outlet to add components.";
    private static readonly string[] Columns =
    {
        "Item / port", "Quantity", "63 Hz", "125 Hz", "250 Hz", "500 Hz",
        "1 kHz", "2 kHz", "4 kHz", "8 kHz", "CFM", "FPM", "ΔP (in. w.g.)"
    };
    private static readonly JsonSerializerOptions Json = DesignStudy.Json;
    private Calculation currentCalculation;
    private DuctMcpServer mcpServer;
    private McpHttpsConnection mcpHttps;
    private McpHttpsOptions httpsOptions = new();
    private readonly GridView components = new();
    private readonly DuctDiagram diagram = new();
    private readonly Scrollable diagramScroll = new() { ExpandContentWidth = true, ExpandContentHeight = true };
    private readonly Label diagramZoom = new() { Text = "100%", Width = 58, TextAlignment = TextAlignment.Center };
    private readonly NoiseGraph noiseGraph = new(Columns.Skip(2).Take(8));
    private readonly Label diagramStatus = new() { Text = DiagramNavigation };
    private readonly TextArea calculationStatus = new() { ReadOnly = true, Wrap = true };
    private readonly TabPage outputPage = new() { Text = "Output" };
    private readonly UITimer calculationTimer = new() { Interval = 0.25 };
    private PowerView modelPower;
    private readonly Scrollable editor = new();
    private readonly Drawable editorContents = new();
    private readonly ModelViewport modelViewport = new();
    private readonly Command export = new() { MenuText = "Export CSV…", Enabled = false };
    private readonly DropDown modelBand = new() { Width = 84 };
    private readonly DropDown modelPalette = new() { Width = 105 };
    private readonly CheckBox autoRange = new() { Text = "Auto range", Checked = true };
    private readonly NumericStepper colorMin = new() { Width = 62, MinValue = -300, MaxValue = 300, Value = 30 };
    private readonly NumericStepper colorMax = new() { Width = 62, MinValue = -300, MaxValue = 300, Value = 100 };
    private readonly DuctColorLegend legend = new();
    private readonly Label scaleStatus = new();
    private IReadOnlyList<DuctSection> sections = Array.Empty<DuctSection>();
    private List<Step> steps = new();
    private DesignStudy study = DesignStudy.Create(new());
    private readonly AlternativesPanel alternatives = new();
    private Calculation baselineCalculation;
    private string baselineError;
    private IReadOnlyList<string[]> displayedResults = Array.Empty<string[]>();
    internal Worksheet()
    {
        Title = "Pachyderm Noise Control";
        using var splash = LoadArtwork("OraseSplash.png");
        var markBounds = new Rectangle(60, 25, 325, 295);
        var mark = splash.Clone(markBounds);
        var orase = mark.WithSize(32, 32);
        Icon = orase;
#if WINDOWS
        // Eto's fitted icon may leave the underlying WPF title-bar image unset.
        if (ControlObject is System.Windows.Window nativeWindow && nativeWindow.Icon == null)
        {
            using var stream = typeof(Worksheet).Assembly.GetManifestResourceStream("OraseSplash.png");
            var frame = System.Windows.Media.Imaging.BitmapFrame.Create(stream,
                System.Windows.Media.Imaging.BitmapCreateOptions.None,
                System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            var cropped = new System.Windows.Media.Imaging.CroppedBitmap(frame,
                new System.Windows.Int32Rect(markBounds.X, markBounds.Y, markBounds.Width, markBounds.Height));
            double scale = 32.0 / Math.Max(markBounds.Width, markBounds.Height);
            nativeWindow.Icon = new System.Windows.Media.Imaging.TransformedBitmap(cropped,
                new System.Windows.Media.ScaleTransform(scale, scale));
        }
#endif
        var pachyderm = LoadArtwork("Pachyderm.png");
        // Decorate the editor content inside its scroll container. A scroll container
        // inside a Drawable can keep WPF layout invalid and stall other scroll views.
        var badge = editorContents;
        editor.Content = badge;
        editor.BackgroundColor = Colors.Transparent;
        badge.SizeChanged += (_, _) => badge.Invalidate();
        badge.Paint += (_, e) =>
        {
            using var outline = new GraphicsPath();
            float size = Math.Max(0, Math.Min(160, Math.Min(badge.Width, badge.Height) - 24));
            if (size == 0) return;
            float scale = Math.Min(size / pachyderm.Width, size / pachyderm.Height);
            float width = pachyderm.Width * scale, height = pachyderm.Height * scale;
            float x = badge.Width - width - 12, y = 12;
            outline.AddEllipse(x, y, width, height);
            e.Graphics.SetClip(outline);
            e.Graphics.DrawImage(pachyderm, x, y, width, height);
            e.Graphics.FillRectangle(new Color(SystemColors.ControlBackground, 0.9f), x, y, width, height);
            e.Graphics.ResetClip();
        };
        ClientSize = new Size(1250, 820);
        MinimumSize = new Size(850, 600);

        AddColumn<Step>(components, "ID", step => step.Id.ToString(), 48);
        AddColumn<Step>(components, "Component", step => step.Name, 150);
        AddColumn<Step>(components, "Type", step => step.Kind.ToString(), 100);
        AddColumn<Step>(components, "Upstream", step => step.Upstream, 80);
        components.SelectionChanged += (_, _) =>
        {
            if (!syncingSelection)
            {
                SelectComponent(components.SelectedItem as Step);
                CenterDiagramOn(SelectedStep());
            }
        };
        diagram.Selected += step => SelectComponent(step, syncGrid: true);
        diagram.CenterRequested += CenterDiagramOn;
        diagram.ZoomRequested += (factor, point) => ZoomDiagram(factor, point);
        Point panStart = default;
        diagram.PanStarted += () => panStart = diagramScroll.ScrollPosition;
        diagram.PanRequested += delta => diagramScroll.ScrollPosition = new Point(
            Math.Max(0, panStart.X - (int)delta.X), Math.Max(0, panStart.Y - (int)delta.Y));
        diagram.PortSelected += port => diagramStatus.Text = port == null
            ? DiagramNavigation
            : $"Outlet {port} selected. Add or insert a component, or click an inlet to connect.";
        diagram.AddRequested += (kind, port) => Guard(() => Add(kind, port));
        diagram.SpreadsheetRequested += step => Guard(() => ExportSpreadsheet(step));
        diagram.DeleteRequested += step => Guard(() => Remove(step));
        diagram.ConnectionRequested += (port, step) => Guard(() => Connect(port, step));

        foreach (string band in Columns.Skip(2).Take(8)) modelBand.Items.Add(band);
        modelBand.SelectedIndex = 3;
        foreach (var preset in DuctColorPalette.All)
            modelPalette.Items.Add(preset.Name);
        modelPalette.SelectedIndex = 0;
        modelBand.SelectedIndexChanged += (_, _) => UpdateDuctColors();
        modelPalette.SelectedIndexChanged += (_, _) => UpdateDuctColors();
        autoRange.CheckedChanged += (_, _) => UpdateDuctColors();
        colorMin.ValueChanged += (_, _) => UpdateDuctColors();
        colorMax.ValueChanged += (_, _) => UpdateDuctColors();
        modelViewport.ComponentSelected += id =>
        {
            var step = steps.FirstOrDefault(step => step.Id == id);
            if (step == null) return;
            SelectComponent(step, syncGrid: true);
            CenterDiagramOn(step);
        };
        modelViewport.ContextRequested += (id, point) =>
        {
            var step = steps.FirstOrDefault(step => step.Id == id);
            if (step != null) SelectComponent(step, syncGrid: true);
            diagram.ShowPalette(point, node: step, host: modelViewport);
        };
        modelViewport.RenderingFailed += message =>
        {
            calculationStatus.Text = "3D renderer: " + message;
            outputPage.Text = "Output*";
        };
        calculationTimer.Elapsed += (_, _) => Calculate();
        Closed += (_, _) =>
        {
            StopMcp();
            calculationTimer.Stop();
            calculationTimer.Dispose();
            orase.Dispose();
            mark.Dispose();
            pachyderm.Dispose();
        };

        var diagramPage = new DynamicLayout { Spacing = new Size(6, 6) };
        var zoomOut = new Button { Text = "−", Width = 30, ToolTip = "Zoom out" };
        var zoomIn = new Button { Text = "+", Width = 30, ToolTip = "Zoom in (mouse wheel also zooms)" };
        var locate = new Button { Text = "Locate nodes", ToolTip = "Fit all diagram nodes in the view" };
        zoomOut.Click += (_, _) => ZoomDiagram(0.8f);
        zoomIn.Click += (_, _) => ZoomDiagram(1.25f);
        locate.Click += (_, _) => FitDiagram();
        diagramPage.Add(InputLayout.Horizontal(zoomOut, diagramZoom, zoomIn, locate));
        diagramStatus.Wrap = WrapMode.Word;
        diagramPage.Add(diagramStatus);
        diagramScroll.Content = diagram;
        void UpdateDiagramViewport()
        {
            var size = diagramScroll.ClientSize;
            diagram.SetViewportSize(size);
            diagram.SetVisibleArea(new RectangleF(diagramScroll.ScrollPosition, size));
        }
        diagramScroll.SizeChanged += (_, _) => UpdateDiagramViewport();
        diagramScroll.Scroll += (_, _) => UpdateDiagramViewport();
        diagramPage.Add(diagramScroll, xscale: true, yscale: true);
        var views = new TabControl();
        views.Pages.Add(new TabPage { Text = "Duct diagram", Content = diagramPage });
        views.Pages.Add(new TabPage { Text = "Components", Content = components });
        var mapPage = new TabPage { Text = "Ear-height map", Content = noiseGraph.MapView };
        var modelPage = new TabPage { Text = "3D model" };
        views.Pages.Add(modelPage);
        views.Pages.Add(mapPage);
        outputPage.Content = calculationStatus;
        views.Pages.Add(outputPage);
        var modelControls = new DynamicLayout { Spacing = new Size(6, 4) };
        var totalPower = new RadioButton { Text = "Total", Checked = true };
        RadioButton PowerButton(string label, PowerView mode)
        {
            var button = new RadioButton(totalPower) { Text = label };
            button.CheckedChanged += (_, _) =>
            {
                if (!button.Checked) return;
                modelPower = mode;
                UpdateDuctColors();
            };
            return button;
        }
        totalPower.CheckedChanged += (_, _) =>
        {
            if (!totalPower.Checked) return;
            modelPower = PowerView.Total;
            UpdateDuctColors();
        };
        var displayControls = new DynamicLayout { Padding = 6, Spacing = new Size(8, 4) };
        displayControls.Add(InputLayout.Horizontal(totalPower, PowerButton("Equipment", PowerView.Equipment),
            PowerButton("Regenerated", PowerView.Aerodynamic), PowerButton("Breakout", PowerView.Breakout)));
        var fit = new Button { Text = "Fit model" };
        fit.Click += (_, _) => modelViewport.Fit();
        displayControls.Add(InputLayout.Horizontal(new Label { Text = "Band" }, modelBand,
            new Label { Text = "Palette" }, modelPalette, fit));
        var scaleControls = new DynamicLayout { Padding = 6, Spacing = new Size(8, 4) };
        scaleControls.Add(InputLayout.Horizontal(autoRange, legend));
        scaleControls.Add(InputLayout.Horizontal(new Label { Text = "Min" }, colorMin,
            new Label { Text = "Max" }, colorMax, scaleStatus));
        modelControls.Add(InputLayout.Horizontal(new GroupBox { Text = "Model display", Content = displayControls },
            new GroupBox { Text = "Color scale", Content = scaleControls }));
        modelControls.AddSeparateRow(new Label { Text = "Click a component to edit · Right-click a component to add" }, null);
        modelControls.AddSeparateRow(new Label { Text = "Left drag to orbit · Shift-left or right drag to pan · Scroll to zoom · Double-click to center" }, null);
        var modelLayout = new DynamicLayout { Spacing = new Size(6, 4) };
        modelLayout.Add(modelViewport, xscale: true, yscale: true);
        modelLayout.Add(new Scrollable { Content = modelControls, Height = 140, Border = BorderType.None,
            ExpandContentWidth = true, ExpandContentHeight = false }, xscale: true);
        modelPage.Content = modelLayout;
        views.SelectedIndexChanged += (_, _) =>
        {
            if (views.SelectedPage == modelPage) modelViewport.SetRooms(steps, SelectedStep());
        };
        var alternativesPage = new TabPage { Text = "Alternatives", Content = alternatives };
        var designViews = new TabControl();
        alternatives.CompareRequested += () => designViews.SelectedPage = alternativesPage;
        alternatives.SwitchRequested += id => Guard(() => SwitchAlternative(id));
        alternatives.DuplicateRequested += () => Guard(() => DuplicateAlternative(study.Active));
        alternatives.BaselineDuplicateRequested += () => Guard(() => DuplicateAlternative(study.Baseline ??
            throw new InvalidOperationException("Save a baseline first.")));
        alternatives.CaptureRequested += name => Guard(() =>
        {
            if (currentCalculation == null && steps.Count > 0) Calculate();
            if (currentCalculation == null) throw new InvalidOperationException("Calculate a valid model before saving its baseline.");
            RememberCurrentRooms();
            study.CaptureBaseline(name);
            baselineCalculation = null; baselineError = null;
            alternatives.LoadStudy(study);
            UpdateComparison();
        });
        alternatives.RenameRequested += name => Guard(() =>
        {
            study.Rename(name); alternatives.LoadStudy(study); UpdateComparison();
        });
        alternatives.RemoveRequested += () => Guard(() =>
        {
            if (MessageBox.Show(this, $"Remove the alternative '{study.Active.Name}'? The baseline will be kept.",
                "Remove alternative", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            study.RemoveActive(); SetSteps(study.Active.Steps);
        });
        alternatives.LimitsChanged += UpdateComparison;
        noiseGraph.ComparisonChanged += UpdateComparison;
        var workspace = new Splitter { Orientation = Orientation.Vertical, Position = 325, Panel1MinimumSize = 150, Panel2MinimumSize = 300,
            Panel1 = editor, Panel2 = noiseGraph };
        var top = new Splitter { Orientation = Orientation.Horizontal, Position = 650, Panel1MinimumSize = 340, Panel2MinimumSize = 490, Panel1 = views, Panel2 = workspace };
        var layout = new DynamicLayout { Padding = 8, Spacing = new Size(6, 6) };
        designViews.Pages.Add(new TabPage { Text = "Model", Content = top });
        designViews.Pages.Add(alternativesPage);
        Menu = CreateMenus(views, () => designViews.SelectedPage = alternativesPage, () => designViews.SelectedIndex = 0);
        noiseGraph.ShowResults += () =>
        {
            designViews.SelectedIndex = 0;
            views.SelectedIndex = views.Pages.IndexOf(mapPage);
        };
        noiseGraph.RoomGeometryChanged += () => modelViewport.SetRooms(steps, SelectedStep());
        noiseGraph.RoomRenamed += step =>
        {
            int index = steps.IndexOf(step);
            if (index < 0) return;
            syncingSelection = true;
            try { components.ReloadData(index); }
            finally { syncingSelection = false; }
            diagram.Invalidate();
            modelViewport.Invalidate();
        };
        layout.Add(alternatives.Header);
        layout.Add(designViews, xscale: true, yscale: true);
        Content = layout;
        export.Executed += (_, _) => Guard(Export);
        SetSteps(Example());
    }

    private MenuBar CreateMenus(TabControl views, Action compareDesigns, Action showModel)
    {
        var common = Application.Instance.CommonModifier;
        ButtonMenuItem Item(string title, Action action, Keys shortcut = Keys.None)
        {
            var command = new Command { MenuText = title, Shortcut = shortcut };
            command.Executed += (_, _) => Guard(action);
            return new ButtonMenuItem(command);
        }

        var file = new ButtonMenuItem { Text = "&File" };
        file.Items.Add(Item("&New", () => LoadStudy(DesignStudy.Create(new())), common | Keys.N));
        file.Items.Add(Item("&Open…", Open, common | Keys.O));
        file.Items.Add(Item("&Save…", Save, common | Keys.S));
        file.Items.Add(Item("Open example", () => LoadStudy(DesignStudy.Create(Example()))));
        file.Items.Add(new SeparatorMenuItem());
        file.Items.Add(new ButtonMenuItem(export));
        file.Items.Add(Item("Export current worksheet JSON…", ExportWorksheet));
        file.Items.Add(Item("Export Grasshopper…", ExportGrasshopper));
        file.Items.Add(Item("Export selected component to Excel…", () =>
        {
            var step = SelectedStep();
            if (step == null || step.Kind == Component.Room)
                throw new InvalidOperationException("Select a duct or equipment component to export.");
            ExportSpreadsheet(step);
        }));

        var edit = new ButtonMenuItem { Text = "&Edit" };
        edit.Items.Add(Item("Add room", () => Add(Component.Room, null)));
        edit.Items.Add(Item("Disconnect inlet", Disconnect));
        edit.Items.Add(Item("Remove component", Remove));
        var view = new ButtonMenuItem { Text = "&View" };
        view.Items.Add(Item("Arrange diagram", diagram.Tidy));
        view.Items.Add(Item("Compare designs", compareDesigns));
        for (int i = 0; i < views.Pages.Count; i++)
        {
            int index = i;
            view.Items.Add(Item(views.Pages[index].Text, () => { showModel(); views.SelectedIndex = index; }));
        }

        var tools = new ButtonMenuItem { Text = "&Tools" };
        tools.Items.Add(Item("Connect an AI (MCP)…", StartMcp));
        tools.Items.Add(Item("MCP HTTPS settings…", ConfigureMcpHttps));
        tools.Items.Add(Item("Stop MCP servers", StopMcp));
        var menu = new MenuBar { Items = { file, edit, view, tools } };
        menu.HelpItems.Add(Item("Noise Control help", () => MessageBox.Show(this,
            "Right-click the diagram to add a source, equipment, or room. Right-click a duct outlet to add a fitting.\n\n" +
            "Select a room card to edit materials and ceiling breakout in the right-hand editor. Sources are found automatically from the room bounds. Choose a prediction mode there, and read the spectrum below the card controls. For ray tracing, click Run simulation.\n\n" +
            "Use File to save or export your worksheet and View to switch tabs or arrange the diagram.",
            "Pachyderm Noise Control Help")));
        foreach (var helpItem in PachydermHelp.CreateItems(() => MessageBox.Show(this,
            "Pachyderm Noise Control\nOpen Research in Acoustical Science and Education (ORASE)", "About Pachyderm")))
            menu.HelpItems.Add(helpItem);
        return menu;
    }

    private void StartMcp()
    {
        if (mcpServer?.IsRunning != true)
        {
            StopMcp();
            mcpServer = new DuctMcpServer(CallMcp);
        }

        MessageBox.Show(this,
            $"The local MCP server is running for this window. In your MCP client, set the command to the NoiseControl executable and the arguments to --mcp-stdio {Environment.ProcessId}.",
            "Noise Control MCP");
    }

    private void StopMcp()
    {
        mcpHttps?.Dispose();
        mcpHttps = null;
        mcpServer?.Dispose();
        mcpServer = null;
    }

    private void ConfigureMcpHttps()
    {
        using var dialog = new Dialog { Title = "MCP HTTPS", ClientSize = new Size(680, 620), Resizable = true };
        var endpoint = new TextBox { Text = httpsOptions.Endpoint, Width = 380 };
        var bind = new TextBox { Text = httpsOptions.BindAddress, Width = 180 };
        var certificate = new TextBox { Text = httpsOptions.CertificatePath, Width = 260 };
        var password = new PasswordBox { Width = 380 };
        var requireKey = new CheckBox { Text = "Require API key", Checked = httpsOptions.RequireApiKey };
        var header = new DropDown { Width = 160 };
        header.Items.Add("X-API-Key"); header.Items.Add("Authorization");
        header.SelectedIndex = httpsOptions.ApiKeyHeader == "Authorization" ? 1 : 0;
        var key = new PasswordBox { Width = 380 };
        var authHelp = new Label { Wrap = WrapMode.Word };
        var generate = new Button { Text = "Generate and copy key" };
        generate.Click += (_, _) =>
        {
            key.Text = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
            Clipboard.Instance.Text = key.Text;
        };
        var copy = new Button { Text = "Copy key" };
        copy.Click += (_, _) => Clipboard.Instance.Text = key.Text;
        void KeyControls()
        {
            header.Enabled = key.Enabled = generate.Enabled = copy.Enabled = requireKey.Checked == true;
            authHelp.Text = requireKey.Checked == true ? "Clients must supply the configured key in the selected header."
                : "Without authentication, any client reaching the endpoint can read and edit the active worksheet.";
        }
        requireKey.CheckedChanged += (_, _) => KeyControls();
        KeyControls();
        var browse = new Button { Text = "Browse…" };
        browse.Click += (_, _) =>
        {
            using var picker = new OpenFileDialog();
            picker.Filters.Add(new FileFilter("TLS certificate", ".pfx", ".p12"));
            if (picker.ShowDialog(dialog) == DialogResult.Ok) certificate.Text = picker.FileName;
        };
        var status = new Label { Text = mcpHttps?.IsRunning == true ? "HTTPS is running. Restart to apply changed settings." : "HTTPS is off.", Wrap = WrapMode.Word };
        var start = new Button { Text = "Start / restart HTTPS" };
        var stop = new Button { Text = "Stop HTTPS" };
        var close = new Button { Text = "Close" };
        close.Click += (_, _) => dialog.Close();
        stop.Click += async (_, _) =>
        {
            start.Enabled = stop.Enabled = close.Enabled = false;
            try { if (mcpHttps != null) await mcpHttps.Stop(); mcpHttps = null; status.Text = "HTTPS is off. The local MCP server remains available."; }
            catch (Exception error) { status.Text = error.Message; }
            finally { start.Enabled = stop.Enabled = close.Enabled = true; }
        };
        dialog.Closing += (_, e) => { if (!start.Enabled) e.Cancel = true; };
        start.Click += async (_, _) =>
        {
            start.Enabled = stop.Enabled = close.Enabled = false;
            try
            {
                var options = new McpHttpsOptions
                {
                    Endpoint = endpoint.Text.Trim(), BindAddress = bind.Text.Trim(), CertificatePath = certificate.Text,
                    RequireApiKey = requireKey.Checked == true, ApiKeyHeader = header.SelectedIndex == 1 ? "Authorization" : "X-API-Key"
                };
                options.Validate(key.Text);
                if (mcpHttps != null) await mcpHttps.Stop();
                mcpHttps = null;
                if (mcpServer?.IsRunning != true) { mcpServer?.Dispose(); mcpServer = new DuctMcpServer(CallMcp); }
                // Allow the old host to release its listening socket before restarting.
                status.Text = "Starting HTTPS…";
                mcpHttps = await McpHttpsConnection.Start(options, key.Text, password.Text);
                httpsOptions = options;
                status.Text = $"Running: {options.Endpoint}\n" + (options.RequireApiKey
                    ? options.ApiKeyHeader == "Authorization" ? "Send Authorization: Bearer <key>." : "Send X-API-Key: <key>."
                    : "API-key authentication is disabled. Clients reaching this endpoint can read and edit the active worksheet.");
            }
            catch (Exception error) { status.Text = error.Message; }
            finally { start.Enabled = stop.Enabled = close.Enabled = true; }
        };
        var layout = new DynamicLayout { Padding = 12, Spacing = new Size(8, 8) };
        layout.Add(new Label { Text = "HTTPS is optional and starts only when requested. It serves the same active worksheet as local MCP.", Wrap = WrapMode.Word });
        layout.Add(InputLayout.Row("Client endpoint", endpoint));
        layout.Add(InputLayout.Row("Bind IP address", bind));
        layout.Add(InputLayout.Row("TLS certificate", InputLayout.Horizontal(certificate, browse)));
        layout.Add(InputLayout.Row("Certificate password", password));
        layout.Add(requireKey);
        layout.Add(authHelp);
        layout.Add(InputLayout.Row("API-key header", header));
        layout.Add(InputLayout.Row("API key", key));
        layout.Add(InputLayout.Horizontal(generate, copy));
        layout.Add(new Label { Text = "Copilot Studio needs a reachable HTTPS address and a trusted certificate. Keys/passwords are kept only for this session. A copied key remains on your clipboard until replaced.", Wrap = WrapMode.Word });
        layout.Add(status);
        layout.Add(null, yscale: true);
        layout.Add(InputLayout.Horizontal(start, stop, close));
        dialog.Content = new Scrollable { Content = layout };
        dialog.ShowModal(this);
    }

    private async Task<object> CallMcp(string name, JsonElement args, CancellationToken token)
    {
        var result = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = token.Register(() => result.TrySetCanceled(token));
        Application.Instance.AsyncInvoke(() =>
        {
            if (token.IsCancellationRequested) return;
            try
            {
                result.TrySetResult(DuctMcpTools.Call(name, args, steps, (document, replace) =>
                {
                    token.ThrowIfCancellationRequested();
                    SetSteps(document, replace, replace ? null : SelectedStep()?.Id);
                }));
            }
            catch (Exception error) { result.TrySetException(error); }
        });
        return await result.Task.ConfigureAwait(false);
    }

    private static Bitmap LoadArtwork(string name)
    {
        using var resource = typeof(Worksheet).Assembly.GetManifestResourceStream(name);
        return new Bitmap(resource);
    }

    private void UpdateDuctColors()
    {
        bool automatic = autoRange.Checked == true;
        colorMin.Enabled = colorMax.Enabled = !automatic;
        bool invalidRange = !automatic && colorMax.Value <= colorMin.Value;
        int mode = (int)modelPower;
        int band = modelBand.SelectedIndex;
        var levels = sections.Select(section => section.Levels[mode][band]).ToArray();
        var finite = levels.Where(double.IsFinite).ToArray();
        double min = colorMin.Value, max = colorMax.Value;
        if ((automatic || invalidRange) && finite.Length > 0)
        {
            min = Math.Floor(finite.Min());
            max = Math.Max(min + 1, Math.Ceiling(finite.Max()));
        }

        var scale = new DuctColorScale(min, Math.Max(min + 1, max), modelPalette.SelectedIndex);
        legend.SetScale(scale, finite.Length > 0);
        scaleStatus.Text = invalidRange ? "Max must exceed min" :
            sections.Count > 0 && finite.Length == 0 ? "No finite levels" : "";
        modelViewport.SetSections(sections, levels, scale);
    }

    private static void AddColumn<T>(GridView grid, string title, Func<T, string> read, int width)
    {
        grid.Columns.Add(new GridColumn
        {
            HeaderText = title, Width = width,
            DataCell = new TextBoxCell { Binding = Binding.Delegate<T, string>(read) }
        });
    }

    internal static IEnumerable<string> ComponentFields(Step step)
    {
        // Match the inputs used by Network.Start, Add, Junction, and Outlet_SoundPower.
        var kind = step.Kind;
        string[] fields = kind switch
        {
            Component.Source or Component.Fan => new[] { nameof(Step.WidthOrDiameterIn), nameof(Step.HeightIn),
                nameof(Step.LiningIn), nameof(Step.FlowCfm), nameof(Step.PressureInWg), nameof(Step.Airflow),
                nameof(Step.OriginM) }.Concat(kind == Component.Fan
                    ? new[] { nameof(Step.FanType), nameof(Step.FanWheelIn) }
                    : new[] { nameof(Step.Spectrum) }).ToArray(),
            Component.PackagedAirHandler => new[] { nameof(Step.OriginM), nameof(Step.FanHorsepower) },
            Component.CoolingTower => new[] { nameof(Step.OriginM), nameof(Step.TowerFan), nameof(Step.FanHorsepower) },
            Component.Boiler => new[] { nameof(Step.OriginM), nameof(Step.BoilerHorsepower), nameof(Step.BoilerKilowatts) },
            Component.Pump => new[] { nameof(Step.OriginM), nameof(Step.PumpHorsepower), nameof(Step.SpeedRpm) },
            Component.Transformer => new[] { nameof(Step.OriginM), nameof(Step.NemaRating), nameof(Step.SidewallArea), nameof(Step.TransformerWorstCase) },
            Component.Generator => new[] { nameof(Step.OriginM), nameof(Step.GeneratorMegawatts), nameof(Step.SpeedRpm) },
            Component.Chiller => new[] { nameof(Step.OriginM), nameof(Step.ChillerType) }.Concat(step.ChillerType switch
            {
                Pachyderm_Noise_Control.ASHRAE.Equipment.ChillerType.Chiller_Compressor => new[] { nameof(Step.ChillerKilowatts) },
                Pachyderm_Noise_Control.ASHRAE.Equipment.ChillerType.Chiller_Screw => Array.Empty<string>(),
                _ => new[] { nameof(Step.CoolingTons) }
            }).ToArray(),
            Component.RoundDuct => new[] { nameof(Step.WidthOrDiameterIn), nameof(Step.LengthFt), nameof(Step.LiningIn), nameof(Step.Spiral) },
            Component.RectangularDuct => new[] { nameof(Step.WidthOrDiameterIn), nameof(Step.HeightIn), nameof(Step.LengthFt), nameof(Step.LiningIn) },
            Component.Plenum => new[] { nameof(Step.WidthOrDiameterIn), nameof(Step.HeightIn), nameof(Step.PressureInWg), nameof(Step.Plenum) },
            Component.Flex => new[] { nameof(Step.WidthOrDiameterIn), nameof(Step.LengthFt), nameof(Step.PressureInWg), nameof(Step.Regenerated) },
            Component.RoundElbow => new[] { nameof(Step.WidthOrDiameterIn), nameof(Step.LiningIn), nameof(Step.YawDegrees),
                nameof(Step.PitchDegrees), nameof(Step.RadiusIn) },
            Component.RectangularElbow => new[] { nameof(Step.WidthOrDiameterIn), nameof(Step.HeightIn), nameof(Step.LiningIn),
                nameof(Step.YawDegrees), nameof(Step.PitchDegrees), nameof(Step.RadiusIn), nameof(Step.VaneChordIn), nameof(Step.Vanes) },
            Component.Junction => new[] { nameof(Step.JunctionType), nameof(Step.Branches), nameof(Step.HubM), nameof(Step.PortsM) },
            Component.InsertionLoss => new[] { nameof(Step.Spectrum), nameof(Step.Regenerated), nameof(Step.PressureInWg) },
            Component.InlineSource => new[] { nameof(Step.Spectrum), nameof(Step.PressureInWg) },
            Component.Vav => new[] { nameof(Step.Manufacturer), nameof(Step.PressureInWg) },
            Component.Outlet => new[] { nameof(Step.Reflection), nameof(Step.DiffuserNc) },
            _ => Array.Empty<string>()
        };
        yield return nameof(Step.Id);
        yield return nameof(Step.Name);
        yield return nameof(Step.Kind);
        if (DuctDiagram.HasInlet(kind)) yield return nameof(Step.Upstream);
        foreach (string field in fields) yield return field;
    }

    private void ShowEditor()
    {
        var previous = editorContents.Content;
        var step = SelectedStep();
        if (step?.Kind == Component.Room)
        {
            editorContents.Content = noiseGraph.RoomEditor;
            if (!ReferenceEquals(previous, editorContents.Content)) previous?.Dispose();
            return;
        }
        if (step == null)
        {
            editorContents.Content = null;
            if (!ReferenceEquals(previous, noiseGraph.RoomEditor)) previous?.Dispose();
            return;
        }

        var fields = new DynamicLayout { Padding = 8, Spacing = new Size(8, 5) };
        var properties = TypeDescriptor.GetProperties(step);
        foreach (var section in ComponentFields(step).GroupBy(field =>
            properties[field].Category == "Misc" ? "Component" : properties[field].Category))
        {
            var group = new DynamicLayout { Padding = 6, Spacing = new Size(8, 5) };
            fields.Add(new GroupBox { Text = section.Key, Content = group });
            foreach (string field in section)
            {
                var property = properties[field];
                string caption = field switch
                {
                    nameof(Step.WidthOrDiameterIn) when step.Kind == Component.Plenum => "Outlet width/diameter (in)",
                    nameof(Step.HeightIn) when step.Kind == Component.Plenum => "Outlet height (in; 0 round)",
                    nameof(Step.WidthOrDiameterIn) when step.Kind is Component.RoundDuct or Component.RoundElbow or Component.Flex => "Diameter (in)",
                    nameof(Step.WidthOrDiameterIn) when step.Kind is Component.RectangularDuct or Component.RectangularElbow => "Width (in)",
                    nameof(Step.WidthOrDiameterIn) => "Width or diameter (in)",
                    nameof(Step.Spectrum) when step.Kind == Component.InsertionLoss => "Insertion loss (dB)",
                    nameof(Step.Spectrum) => "Sound power spectrum",
                    nameof(Step.PressureInWg) when DuctDiagram.HasInlet(step.Kind) => "Pressure drop (in. w.g.)",
                    nameof(Step.PressureInWg) => "Static pressure (in. w.g.)",
                    _ => property.DisplayName
                };
                var label = new Label { Text = caption, ToolTip = property.Description };
                if (property.IsReadOnly)
                {
                    group.Add(InputLayout.Row(label, new Label { Text = property.GetValue(step)?.ToString() ?? "" }));
                    continue;
                }

                void Change(object value)
                {
                    property.SetValue(step, value);
                    int index = steps.IndexOf(step);
                    if (index >= 0 && property.Name is nameof(Step.Name) or nameof(Step.Upstream))
                    {
                        syncingSelection = true;
                        try { components.ReloadData(index); }
                        finally { syncingSelection = false; }
                    }
                    diagram.UpdateNodes(steps, step);
                    ScheduleCalculation();
                    if (property.Name == nameof(Step.ChillerType)) ShowEditor();
                }

                if (field == nameof(Step.Plenum))
                {
                    step.Plenum ??= new Pachyderm_Noise_Control.ASHRAE.PlenumSettings();
                    group.Add(new PlenumEditor(step.Plenum, () => { diagram.UpdateNodes(steps, step); ScheduleCalculation(); }));
                    continue;
                }
                if (field == nameof(Step.PitchDegrees)) continue;
                if (field == nameof(Step.YawDegrees))
                {
                    group.Add(CreateElbowDirection(step, value => Change(value)));
                    continue;
                }

                if (field is nameof(Step.Branches) or nameof(Step.PortsM))
                {
                    group.AddSeparateRow(label);
                    group.AddSeparateRow(CreatePortFields(step, field == nameof(Step.PortsM), value => Change(value)));
                    continue;
                }

                NumberFields numbers = field switch
                {
                    nameof(Step.OriginM) or nameof(Step.HubM) => NumberFields.Coordinates(),
                    nameof(Step.Spectrum) or nameof(Step.Regenerated) => NumberFields.Octaves(),
                    _ => null
                };
                if (numbers != null)
                {
                    numbers.Text = (string)property.GetValue(step);
                    numbers.Changed += () => Change(numbers.Text);
                    group.AddSeparateRow(label);
                    group.AddSeparateRow(numbers);
                    continue;
                }

                Control input;
                if (property.PropertyType == typeof(bool))
                {
                    var check = new CheckBox { Checked = (bool)property.GetValue(step) };
                    check.CheckedChanged += (_, _) => Change(check.Checked == true);
                    input = check;
                }
                else if (property.PropertyType.IsEnum)
                {
                    var options = Enum.GetValues(property.PropertyType);
                    var list = new DropDown { Width = 190 };
                    foreach (var option in options)
                        list.Items.Add(field == nameof(Step.ChillerType) ? option.ToString().Replace("Chiller_", "") : option.ToString());
                    list.SelectedIndex = Array.IndexOf(options, property.GetValue(step));
                    list.SelectedIndexChanged += (_, _) =>
                    {
                        if (list.SelectedIndex >= 0) Change(options.GetValue(list.SelectedIndex));
                    };
                    input = list;
                }
                else
                {
                    var box = new TextBox
                    {
                        Text = Convert.ToString(property.GetValue(step), CultureInfo.InvariantCulture),
                        Width = property.PropertyType == typeof(string) ? 190 : 100
                    };
                    if (property.PropertyType == typeof(string))
                        box.TextChanged += (_, _) => Change(box.Text);
                    else
                    {
                        InputLayout.UseNumericInput(box);
                        box.LostFocus += (_, _) => Guard(() =>
                        {
                            try { Change(Convert.ChangeType(box.Text, property.PropertyType, CultureInfo.InvariantCulture)); }
                            finally { box.Text = Convert.ToString(property.GetValue(step), CultureInfo.InvariantCulture); }
                        });
                    }
                    input = box;
                }
                input.ToolTip = property.Description;
                group.AddSeparateRow(InputLayout.Row(label, input));
            }
        }
        editorContents.Content = fields;
        if (!ReferenceEquals(previous, noiseGraph.RoomEditor)) previous?.Dispose();
    }


    private Control CreateElbowDirection(Step step, Action<double> changeYaw)
    {
        var turns = new (double Yaw, double Pitch)[] { (90, 0), (-90, 0), (0, 90), (0, -90) };
        var direction = new DropDown { Width = 190 };
        foreach (string name in new[] { "Left", "Right", "Up", "Down", "Custom" }) direction.Items.Add(name);
        var yaw = new TextBox { Width = 100, Text = step.YawDegrees.ToString(CultureInfo.InvariantCulture) };
        var pitch = new TextBox { Width = 100, Text = step.PitchDegrees.ToString(CultureInfo.InvariantCulture) };
        InputLayout.UseNumericInput(yaw);
        InputLayout.UseNumericInput(pitch);
        bool syncing = false;
        void SelectDirection()
        {
            syncing = true;
            try
            {
                int index = Array.FindIndex(turns, turn =>
                    Math.Abs(turn.Yaw - step.YawDegrees) < 1e-9 && Math.Abs(turn.Pitch - step.PitchDegrees) < 1e-9);
                direction.SelectedIndex = index < 0 ? 4 : index;
            }
            finally { syncing = false; }
        }
        void Commit()
        {
            double yawValue = Convert.ToDouble(yaw.Text, CultureInfo.InvariantCulture);
            double pitchValue = Convert.ToDouble(pitch.Text, CultureInfo.InvariantCulture);
            step.PitchDegrees = pitchValue;
            changeYaw(yawValue);
            yaw.Text = step.YawDegrees.ToString(CultureInfo.InvariantCulture);
            pitch.Text = step.PitchDegrees.ToString(CultureInfo.InvariantCulture);
            SelectDirection();
        }
        SelectDirection();
        direction.SelectedIndexChanged += (_, _) =>
        {
            if (syncing || direction.SelectedIndex < 0 || direction.SelectedIndex >= turns.Length) return;
            var turn = turns[direction.SelectedIndex];
            yaw.Text = turn.Yaw.ToString(CultureInfo.InvariantCulture);
            pitch.Text = turn.Pitch.ToString(CultureInfo.InvariantCulture);
            Guard(Commit);
        };
        yaw.LostFocus += (_, _) => Guard(Commit);
        pitch.LostFocus += (_, _) => Guard(Commit);
        var layout = new DynamicLayout { Spacing = new Size(8, 5) };
        layout.Add(InputLayout.Row("Direction", direction));
        layout.Add(InputLayout.Row("Yaw (°)", yaw));
        layout.Add(InputLayout.Row("Pitch (°)", pitch));
        return layout;
    }

    private Control CreatePortFields(Step step, bool positions, Action<string> change)
    {
        var layout = new DynamicLayout { Spacing = new Size(4, 4) };
        var saved = (positions ? step.PortsM : step.Branches).Split(';');
        int count = DuctDiagram.PortCount(step);
        var rows = new List<NumberFields>();
        string PortValues() => string.Join(";", rows.Select(row => row.Text));
        for (int i = 0; i < count; i++)
        {
            var row = positions ? NumberFields.Coordinates() :
                new NumberFields("W/D (in)", "H (in)", "CFM", "Yaw (°)", "Pitch (°)", "R (in)");
            row.Text = saved.ElementAtOrDefault(i);
            rows.Add(row);
            row.Changed += () => change(positions && rows.All(r => r.Text.Length == 0) ? "" : PortValues());
            layout.Add(new Label { Text = $"Port {i + 1}" });
            layout.Add(row);
        }
        if (!positions)
        {
            bool positionsSet = !string.IsNullOrWhiteSpace(step.PortsM);
            var add = new Button { Text = "Add port" };
            var remove = new Button { Text = "Remove last port", Enabled = count > 2 &&
                !steps.Any(item => item.Upstream?.Trim() == DuctDiagram.PortId(step, count)) };
            add.Click += (_, _) =>
            {
                if (positionsSet) step.PortsM += ";";
                change(PortValues() + ";12 0 0 0 0 0");
                ShowEditor();
            };
            remove.Click += (_, _) =>
            {
                if (positionsSet) step.PortsM = string.Join(";", step.PortsM.Split(';').Take(count - 1));
                rows.RemoveAt(rows.Count - 1);
                change(PortValues());
                ShowEditor();
            };
            layout.Add(InputLayout.Horizontal(add, remove));
        }
        return layout;
    }

    internal static List<Step> Example() => new()
    {
        new() { Id = 1, Kind = Component.Fan, Name = "Supply fan" },
        new() { Id = 2, Kind = Component.RoundDuct, Name = "Main", Upstream = "1.1", LiningIn = 1 },
        new() { Id = 3, Kind = Component.Junction, Name = "Takeoff", Upstream = "2.1" },
        new() { Id = 4, Kind = Component.RoundDuct, Name = "Straight run", Upstream = "3.1" },
        new() { Id = 5, Kind = Component.Flex, Name = "Side branch", Upstream = "3.2", WidthOrDiameterIn = 12, LengthFt = 5, PressureInWg = 0.05 },
        new() { Id = 6, Kind = Component.Outlet, Name = "Main outlet", Upstream = "4.1" },
        new() { Id = 7, Kind = Component.Outlet, Name = "Side outlet", Upstream = "5.1" }
    };

    private Step selectedComponent;
    private bool syncingSelection;

    private Step SelectedStep() => selectedComponent;

    private void SelectComponent(Step step, bool syncGrid = false)
    {
        selectedComponent = step;
        modelViewport.SetRooms(steps, step);
        diagram.SelectNode(step);
        if (syncGrid && step != null)
        {
            syncingSelection = true;
            try { components.SelectRow(steps.IndexOf(step)); }
            finally { syncingSelection = false; }
        }
        noiseGraph.SelectRoom(step?.Kind == Component.Room ? step : null);
        UpdateSpectrum();
        ShowEditor();
    }

    private void UpdateSpectrum()
    {
        var step = SelectedStep();
        noiseGraph.SetComponentSpectrum(step, currentCalculation,
            DownstreamRunSpectra.Read(step, steps, currentCalculation));
        UpdateComparison();
    }

    private void ZoomDiagram(float factor, PointF? pointer = null)
    {
        var size = diagramScroll.ClientSize;
        var scroll = diagramScroll.ScrollPosition;
        var anchor = pointer ?? new PointF(scroll.X + size.Width / 2f, scroll.Y + size.Height / 2f);
        var world = diagram.DiagramPoint(anchor);
        var offset = new PointF(anchor.X - scroll.X, anchor.Y - scroll.Y);
        diagram.SetZoom(diagram.Zoom * factor);
        diagramZoom.Text = (100 * diagram.Zoom).ToString("0.#", CultureInfo.InvariantCulture) + "%";
        float targetZoom = diagram.Zoom;
        Application.Instance.AsyncInvoke(() =>
        {
            if (diagram.Zoom != targetZoom) return;
            var canvas = diagram.CanvasPoint(world);
            diagramScroll.ScrollPosition = new Point(Math.Max(0, (int)(canvas.X - offset.X)), Math.Max(0, (int)(canvas.Y - offset.Y)));
        });
    }

    private void CenterDiagramOn(Step step)
    {
        if (step == null) return;
        Application.Instance.AsyncInvoke(() =>
        {
            if (!steps.Contains(step)) return;
            var bounds = diagram.NodeBounds(step);
            var center = diagram.CanvasPoint(new PointF(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2));
            var size = diagramScroll.ClientSize;
            diagramScroll.ScrollPosition = new Point(Math.Max(0, (int)(center.X - size.Width / 2f)),
                Math.Max(0, (int)(center.Y - size.Height / 2f)));
        });
    }

    private void FitDiagram()
    {
        var bounds = diagram.ContentBounds();
        var size = diagramScroll.ClientSize;
        if (size.Width <= 40 || size.Height <= 40) return;
        float scale = Math.Min((size.Width - 40) / Math.Max(1, bounds.Width), (size.Height - 40) / Math.Max(1, bounds.Height));
        diagram.SetZoom(scale);
        diagramZoom.Text = (100 * diagram.Zoom).ToString("0.#", CultureInfo.InvariantCulture) + "%";
        Application.Instance.AsyncInvoke(() =>
        {
            var corner = diagram.CanvasPoint(new PointF(bounds.X, bounds.Y));
            diagramScroll.ScrollPosition = new Point(Math.Max(0, (int)corner.X - 20), Math.Max(0, (int)corner.Y - 20));
        });
    }

    private void SetSteps(List<Step> document, bool fit = true, int? select = null)
    {
        noiseGraph.ResetRoomSources();
        ClearCalculation();
        steps = document;
        study.Active.Steps = document;
        alternatives.LoadStudy(study);
        if (fit) modelViewport.Fit();
        diagram.ClearPort();
        RefreshRows(select);
        Calculate();
    }

    private void RefreshRows(int? select = null)
    {
        syncingSelection = true;
        try { components.DataStore = steps.ToArray(); }
        finally { syncingSelection = false; }
        var selection = select.HasValue ? steps.Find(step => step.Id == select) : steps.FirstOrDefault();
        SelectComponent(selection, syncGrid: true);
        diagram.UpdateNodes(steps, SelectedStep());
    }
    private void Add(Component type, string upstream)
    {
        Step downstream = null;
        if (DuctDiagram.HasInlet(type))
        {
            var selected = SelectedStep();
            if (upstream == null && selected != null && DuctDiagram.PortCount(selected) == 1)
                upstream = DuctDiagram.PortId(selected, 1);
            if (FindUpstreamComponent(upstream) == null)
                throw new InvalidOperationException("Select a component with one outlet, or click the junction outlet you want to use.");

            var connections = steps.Where(step => DuctDiagram.HasInlet(step.Kind) &&
                step.Upstream.Trim() == upstream).ToArray();
            if (connections.Length > 1)
                throw new InvalidOperationException("This outlet has multiple connections. Correct them before inserting a component.");
            downstream = connections.SingleOrDefault();
            if (downstream != null && type == Component.Outlet)
                throw new InvalidOperationException("A terminal outlet can only be added at the end of a run.");
        }

        var step = CreateStep(study.AllocateComponentId(), type, upstream);
        ComponentDefaults.Inherit(step, steps, currentCalculation);
        steps.Add(step);
        diagram.PlaceNewNode(step, FindUpstreamComponent(upstream), downstream);
        // A junction inserted into a run continues that run through its first outlet.
        if (downstream != null)
            downstream.Upstream = DuctDiagram.PortId(step, 1);
        diagram.ClearPort();
        RefreshRows(step.Id);
        Calculate();
        CenterDiagramOn(step);
    }

    internal static Step CreateStep(int id, Component type, string upstream) =>
        new Step
        {
            Id = id,
            Name = DuctDiagram.ComponentName(type),
            Kind = type,
            Room = type == Component.Room ? RoomTraceInput.CreateDefaultSettings() : null,
            Plenum = type == Component.Plenum ? new Pachyderm_Noise_Control.ASHRAE.PlenumSettings() : null,
            Upstream = DuctDiagram.HasInlet(type) ? upstream : "",
            HeightIn = type is Component.RectangularDuct or Component.RectangularElbow ? 12 : 0,
            PressureInWg = type is Component.Fan or Component.Source ? 1 : type == Component.Vav ? 0.5 : 0,
            Spectrum = type == Component.InsertionLoss ? "0 0 0 0 0 0 0 0" : "75 75 75 75 75 75 75 75"
        };

    private bool PortIsOpen(string port, Step except = null) =>
        !steps.Any(step => step != except && step.Upstream.Trim() == port);

    private Step FindUpstreamComponent(string outlet) => FindUpstreamComponent(steps, outlet);

    private static Step FindUpstreamComponent(IReadOnlyList<Step> steps, string outlet)
    {
        if (string.IsNullOrWhiteSpace(outlet)) return null;
        return steps.FirstOrDefault(step => Enumerable.Range(1, DuctDiagram.PortCount(step))
            .Any(port => DuctDiagram.PortId(step, port) == outlet.Trim()));
    }

    private void Connect(string outlet, Step target)
    {
        if (!PortIsOpen(outlet, target))
            throw new InvalidOperationException("That outlet already feeds another component. Use a junction to branch.");

        string previous = target.Upstream;
        target.Upstream = outlet;
        try { CalculationOrder(); }
        catch
        {
            target.Upstream = previous;
            throw;
        }
        diagram.ClearPort();
        RefreshRows(target.Id);
        Calculate();
    }

    private IReadOnlyList<Step> CalculationOrder() => CalculationOrder(steps);

    internal static IReadOnlyList<Step> CalculationOrder(IReadOnlyList<Step> steps)
    {
        var ordered = new List<Step>(steps.Count);
        var visiting = new HashSet<Step>();
        var visited = new HashSet<Step>();

        void Visit(Step step)
        {
            if (visited.Contains(step)) return;
            if (!visiting.Add(step))
                throw new InvalidOperationException($"The connection at {step.Name} creates a loop.");
            if (DuctDiagram.HasInlet(step.Kind))
            {
                var parent = FindUpstreamComponent(steps, step.Upstream);
                if (parent != null) Visit(parent);
            }
            visiting.Remove(step);
            visited.Add(step);
            ordered.Add(step);
        }

        foreach (var step in steps) Visit(step);
        return ordered;
    }

    private void Disconnect()
    {
        var step = SelectedStep();
        if (step == null || !DuctDiagram.HasInlet(step.Kind)) return;
        step.Upstream = "";
        diagram.ClearPort();
        RefreshRows(step.Id);
        Calculate();
    }


    private void Remove() => Remove(SelectedStep());

    private void Remove(Step step)
    {
        if (step == null) return;
        if (steps.Any(row => row.Upstream.Trim().StartsWith($"{step.Id}.", StringComparison.Ordinal)))
            throw new InvalidOperationException("Disconnect dependent rows before removing this component.");
        steps.Remove(step);
        RefreshRows();
        Calculate();
    }

    private void Calculate()
    {
        calculationTimer.Stop();
        ClearCalculation();
        if (steps.Count == 0)
        {
            calculationStatus.Text = "Add a fan or source to start.";
            outputPage.Text = "Output";
            return;
        }
        try
        {
            var calculation = Network.Solve(CalculationOrder());
            var output = new List<string[]>();
            foreach (var row in calculation.Rows)
            {
                var cells = new string[Columns.Length];
                cells[0] = row.Item;
                cells[1] = row.Quantity.Replace("Aerodynamic", "Regenerated");
                for (int i = 0; i < row.Levels.Length; i++) cells[2 + i] = Format(row.Levels[i]);
                cells[10] = Format(row.Flow);
                cells[11] = Format(row.Velocity);
                cells[12] = Format(row.Pressure);
                output.Add(cells);
            }
            displayedResults = output;
            diagram.SetCalculation(calculation);
            currentCalculation = calculation;
            noiseGraph.SetRoomSources(calculation);
            UpdateSpectrum();
            sections = calculation.Sections;
            UpdateDuctColors();
            calculationStatus.Text = calculation.Warnings.Count == 0 ? "Spectra up to date." :
                string.Join(Environment.NewLine, calculation.Warnings);
            outputPage.Text = calculation.Warnings.Count == 0 ? "Output" : "Output*";
            calculationStatus.ToolTip = string.Join(Environment.NewLine, calculation.Warnings);
            export.Enabled = true;
        }
        catch (Exception error)
        {
            calculationStatus.Text = error.Message;
            outputPage.Text = "Output*";
            calculationStatus.ToolTip = error.Message;
        }
    }

    private void ScheduleCalculation()
    {
        calculationTimer.Stop();
        ClearCalculation();
        calculationStatus.Text = "Updating spectra…";
        outputPage.Text = "Output";
        calculationTimer.Start();
    }

    private void ClearCalculation()
    {
        displayedResults = Array.Empty<string[]>();
        diagram.SetCalculation(null);
        currentCalculation = null;
        noiseGraph.SetRoomSources(null);
        UpdateSpectrum();
        sections = Array.Empty<DuctSection>();
        UpdateDuctColors();
        calculationStatus.ToolTip = null;
        export.Enabled = false;
    }

    private void Open()
    {
        using var dialog = new OpenFileDialog();
        dialog.Filters.Add(new FileFilter("Duct worksheets", ".json"));
        if (dialog.ShowDialog(this) != DialogResult.Ok) return;
        LoadStudy(DesignStudy.Read(File.ReadAllText(dialog.FileName)));
    }

    private void Save()
    {
        using var dialog = new SaveFileDialog();
        dialog.Filters.Add(new FileFilter("Duct worksheets", ".json"));
        if (dialog.ShowDialog(this) == DialogResult.Ok)
        {
            RememberCurrentRooms();
            File.WriteAllText(dialog.FileName, JsonSerializer.Serialize(study, Json));
        }
    }

    private void ExportWorksheet()
    {
        using var dialog = new SaveFileDialog { FileName = study.Active.Name + ".json" };
        dialog.Filters.Add(new FileFilter("Single duct worksheet", ".json"));
        if (dialog.ShowDialog(this) == DialogResult.Ok)
            File.WriteAllText(dialog.FileName, JsonSerializer.Serialize(steps, Json));
    }

    private void LoadStudy(DesignStudy value)
    {
        study = value;
        baselineCalculation = null; baselineError = null;
        SetSteps(study.Active.Steps);
    }

    private void DuplicateAlternative(DesignAlternative source)
    {
        RememberCurrentRooms();
        study.Duplicate(source);
        SetSteps(study.Active.Steps, select: SelectedStep()?.Id);
    }

    private void SwitchAlternative(Guid id)
    {
        if (id == study.ActiveId) return;
        if (!study.Alternatives.Any(item => item.Id == id)) throw new ArgumentException("Alternative not found.");
        RememberCurrentRooms();
        int? selected = SelectedStep()?.Id;
        study.ActiveId = id;
        SetSteps(study.Active.Steps, select: selected);
    }

    private void RememberCurrentRooms()
    {
        if (currentCalculation != null) study.RememberRooms(noiseGraph.CompletedRoomSpectra());
    }

    private void UpdateComparison()
    {
        RememberCurrentRooms();
        if (study.Baseline != null && baselineCalculation == null && baselineError == null && currentCalculation != null)
        {
            try { baselineCalculation = Network.Solve(CalculationOrder(study.Baseline.Steps)); }
            catch (Exception error) { baselineError = "Baseline: " + error.Message; }
        }
        var result = AlternativeComparison.Build(study, SelectedStep(), baselineCalculation, currentCalculation);
        if (baselineError != null) result.Notes.Add(baselineError);
        alternatives.ShowComparison(result);
    }

    private void ExportSpreadsheet(Step step)
    {
        var ordered = CalculationOrder();
        var path = new HashSet<int>();
        for (var upstream = step; upstream != null && path.Add(upstream.Id); upstream = FindUpstreamComponent(upstream.Upstream)) { }
        var workbook = NodeWorkbook.Calculate(ordered, path, step.Id);
        using var dialog = new SaveFileDialog { FileName = $"Component {step.Id}.xlsx" };
        dialog.Filters.Add(new FileFilter("Excel workbook", ".xlsx"));
        if (dialog.ShowDialog(this) == DialogResult.Ok)
            workbook.Save(dialog.FileName);
    }

    private void ExportGrasshopper()
    {
        var ordered = CalculationOrder();
        Network.Solve(ordered);
        using var dialog = new SaveFileDialog { FileName = "Duct worksheet.ghx" };
        dialog.Filters.Add(new FileFilter("Grasshopper 1 definition", ".ghx"));
        if (dialog.ShowDialog(this) == DialogResult.Ok)
        {
            try { GrasshopperExport.Save(dialog.FileName, ordered); }
            catch (Exception error) { throw new InvalidOperationException($"Could not write the Grasshopper definition. {error.Message}", error); }
        }
    }

    private void Export()
    {
        using var dialog = new SaveFileDialog();
        dialog.Filters.Add(new FileFilter("CSV", ".csv"));
        if (dialog.ShowDialog(this) != DialogResult.Ok) return;
        using var writer = new StreamWriter(dialog.FileName);
        writer.WriteLine(string.Join(",", Columns.Select(Csv)));
        foreach (var row in displayedResults)
            writer.WriteLine(string.Join(",", row.Select(Csv)));
    }

    private static string Csv(string text) => "\"" + (text ?? "").Replace("\"", "\"\"") + "\"";

    private static string Format(double? value)
    {
        if (!value.HasValue) return "";
        if (double.IsNaN(value.Value)) return "unknown";
        if (double.IsNegativeInfinity(value.Value)) return "−∞";
        return value.Value.ToString("0.####", CultureInfo.InvariantCulture);
    }

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception error) { MessageBox.Show(this, error.Message, Title, MessageBoxType.Error); }
    }

}

internal sealed class DuctColorScale : IDisposable
{
    private readonly Colorscale colors;
    internal double Min { get; }
    internal double Max { get; }

    internal DuctColorScale(double min, double max, int palette)
    {
        Min = min;
        Max = max;
        colors = DuctColorPalette.All[palette].Create(1, 1);
    }

    internal Color ForLevel(double level) => double.IsNaN(level) ? Colors.Gray : colors.GetValue(level, Min, Max);
    internal Color At(double fraction) => colors.GetValue(Math.Clamp(fraction, 0, 1), 0, 1);
    public void Dispose() => colors.PIC.Dispose();
}

internal sealed class DuctColorLegend : Drawable
{
    private DuctColorScale scale;
    private bool hasLevels;

    internal DuctColorLegend()
    {
        Width = 144;
        Height = 30;
    }

    internal void SetScale(DuctColorScale value, bool hasLevels)
    {
        scale?.Dispose();
        scale = value;
        this.hasLevels = hasLevels;
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) scale?.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!hasLevels || Width < 2) return;
        for (int x = 0; x < Width; x++)
            e.Graphics.FillRectangle(scale.At((double)x / (Width - 1)), x, 1, 1, 9);
        var font = SystemFonts.Default();
        string low = $"{scale.Min:0} dB", high = $"{scale.Max:0} dB";
        var textColor = SystemColors.ControlText;
        e.Graphics.DrawText(font, textColor, 0, 11, low);
        e.Graphics.DrawText(font, textColor, Width - e.Graphics.MeasureString(font, high).Width, 11, high);
    }
}
