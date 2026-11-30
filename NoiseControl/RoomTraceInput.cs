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
using Point = Hare.Geometry.Point;

namespace Pachyderm.Desktop.Noise;

internal sealed class RoomTraceInput : Panel
{
    private const string ActName = "Acoustic ceiling tile (ACT)";
    private const string ActCeilingLoss = "12 16 20 24 27 30 32 32";
    private readonly NumberFields center = NumberFields.Coordinates();
    private readonly NumberFields dimensions = new("Length", "Width", "Height");
    private readonly NumberFields receiver = NumberFields.Coordinates();
    private readonly SurfaceInput[] surfaces =
    {
        new("Floor"), new("Ceiling"), new("Wall −Y"), new("Wall +X"), new("Wall +Y"), new("Wall −X")
    };
    private readonly NumericStepper earHeight = new() { MinValue = 0.01, MaxValue = 100, Value = 1.2, MaximumDecimalPlaces = 2 };
    private readonly NumericStepper rays = new() { MinValue = 1000, MaxValue = 2000000, Value = 20000, Increment = 1000 };
    private readonly NumericStepper duration = new() { MinValue = 100, MaxValue = 4000, Value = 750, Increment = 50 };
    private readonly CheckBox aboveCeiling = new() { Text = "Include breakout above ceiling" };
    private readonly NumericStepper depth = new() { MinValue = 0.1, MaxValue = 100, Value = 5, MaximumDecimalPlaces = 2 };
    private readonly NumberFields ceilingLoss = NumberFields.Octaves();
    private readonly Button run = new() { Text = "Run simulation" };
    private readonly DynamicLayout simulationFields = new() { Spacing = new Size(6, 4) };
    internal event Action Changed;
    internal event Action RunRequested;

    internal RoomTraceInput()
    {
        var layout = new DynamicLayout { Spacing = new Size(6, 4) };
        center.Text = "0, 0, 1.5";
        dimensions.Text = "8, 6, 3";
        var geometry = new DynamicLayout { Padding = 6, Spacing = new Size(6, 4) };
        geometry.Add(new Label { Text = "Center (m)" });
        geometry.Add(center);
        geometry.Add(new Label { Text = "Dimensions (m)" });
        geometry.Add(dimensions);
        layout.Add(new GroupBox { Text = "Room geometry", Content = geometry });
        var receiverSettings = new DynamicLayout { Padding = 6, Spacing = new Size(6, 4) };
        receiverSettings.Add(new Label { Text = "Receiver (m), blank uses room center" });
        receiverSettings.Add(receiver);
        receiverSettings.Add(InputLayout.Row("Map height above floor (m)", earHeight));
        simulationFields.Add(new GroupBox { Text = "Receiver and map", Content = receiverSettings });
        var face = new DropDown();
        var faceEditor = new Panel();
        foreach (var surface in surfaces)
        {
            face.Items.Add(surface.Name);
            surface.Changed += () => Changed?.Invoke();
        }
        face.SelectedIndexChanged += (_, _) => faceEditor.Content = surfaces[face.SelectedIndex].Editor;
        face.SelectedIndex = 0;
        face.Width = 160;
        var materials = new DynamicLayout { Padding = 6, Spacing = new Size(6, 4) };
        materials.Add(InputLayout.Row("Surface", face));
        materials.Add(faceEditor);
        simulationFields.Add(new GroupBox { Text = "Surface materials", Content = materials });
        var plenum = new DynamicLayout { Spacing = new Size(6, 4) };
        plenum.Add(InputLayout.Row("Depth above ceiling (ft)", depth));
        plenum.Add(new Label { Text = "Transmission loss by octave band (dB)" });
        plenum.Add(ceilingLoss);
        plenum.Visible = false;
        var ceiling = new DynamicLayout { Padding = 6, Spacing = new Size(6, 4) };
        ceiling.Add(aboveCeiling);
        ceiling.Add(plenum);
        simulationFields.Add(new GroupBox { Text = "Ceiling transmission", Content = ceiling });
        aboveCeiling.CheckedChanged += (_, _) =>
        {
            plenum.Visible = aboveCeiling.Checked == true;
            Changed?.Invoke();
        };
        surfaces[1].Preset.SelectedIndexChanged += (_, _) =>
        {
            switch (surfaces[1].Preset.SelectedValue?.ToString())
            {
                case ActName: ceilingLoss.Text = ActCeilingLoss; break;
                case "Gypsum board on studs": ceilingLoss.Text = "15 20 25 30 35 40 42 42"; break;
            }
        };
        var tracing = new DynamicLayout { Padding = 6, Spacing = new Size(6, 4) };
        tracing.Add(InputLayout.Row("Rays per source", rays));
        tracing.Add(InputLayout.Row("Cutoff (ms)", duration));
        tracing.AddSeparateRow(run, null);
        simulationFields.Add(new GroupBox { Text = "Ray tracing", Content = tracing });
        layout.Add(simulationFields);
        Content = layout;
        foreach (var field in new[] { center, dimensions, receiver, ceilingLoss })
            field.Changed += () => Changed?.Invoke();
        foreach (var field in new[] { earHeight, rays, duration, depth })
            field.ValueChanged += (_, _) => Changed?.Invoke();
        run.Click += (_, _) => RunRequested?.Invoke();
    }

    internal static IReadOnlyList<(string Name, string Absorption, string Scattering)> MaterialPresets => SurfaceInput.Presets;

    internal static RoomSettings CreateDefaultSettings()
    {
        var room = new RoomSettings { CeilingLoss = ActCeilingLoss };
        int index = Array.FindIndex(SurfaceInput.Presets, preset => preset.Name == ActName);
        var act = SurfaceInput.Presets[index];
        room.Presets[1] = index;
        room.Absorption[1] = act.Absorption;
        room.Scattering[1] = act.Scattering;
        return room;
    }

    internal void Load(RoomSettings room)
    {
        center.Text = room.Center;
        dimensions.Text = room.Dimensions;
        receiver.Text = room.Receiver;
        for (int i = 0; i < surfaces.Length; i++)
            surfaces[i].Load(room.Presets.ElementAtOrDefault(i), room.Absorption.ElementAtOrDefault(i) ?? "0.2",
                room.Scattering.ElementAtOrDefault(i) ?? "0.1");
        earHeight.Value = room.EarHeight;
        rays.Value = room.Rays;
        duration.Value = room.Duration;
        aboveCeiling.Checked = room.AboveCeiling;
        depth.Value = room.Depth;
        ceilingLoss.Text = room.CeilingLoss;
    }

    internal void Store(RoomSettings room)
    {
        room.Center = center.Text;
        room.Dimensions = dimensions.Text;
        room.Receiver = receiver.Text;
        room.Presets = surfaces.Select(surface => surface.Preset.SelectedIndex).ToArray();
        room.Absorption = surfaces.Select(surface => surface.Absorption.Text).ToArray();
        room.Scattering = surfaces.Select(surface => surface.Scattering.Text).ToArray();
        room.EarHeight = earHeight.Value;
        room.Rays = rays.Value;
        room.Duration = duration.Value;
        room.AboveCeiling = aboveCeiling.Checked == true;
        room.Depth = depth.Value;
        room.CeilingLoss = ceilingLoss.Text;
    }

    internal void ShowSimulationFields(bool visible) => simulationFields.Visible = visible;

    internal (Point Min, Point Max) BoundsForSources() =>
        RectangularRoomTrace.RoomBounds(Coordinates(center.Text), Network.Numbers(dimensions.Text, 3));

    internal void SetRunning(bool running) => run.Enabled = !running;

    internal RoomTraceRequest Read(RoomOutlet[] points, Pachyderm_Noise_Control.DuctBreakoutSegment[] segments)
    {
        var origin = Coordinates(center.Text);
        var size = Network.Numbers(dimensions.Text, 3);
        return new RoomTraceRequest(origin, size, string.IsNullOrWhiteSpace(receiver.Text) ? origin : Coordinates(receiver.Text),
            earHeight.Value, surfaces.Select(surface => Coefficients(surface.Absorption)).ToArray(),
            surfaces.Select(surface => Coefficients(surface.Scattering)).ToArray(),
            (int)rays.Value, duration.Value, points, segments,
            aboveCeiling.Checked == true ? new CeilingBreakout(depth.Value * 0.3048, ReadCeilingLoss()) : null);
    }

    private double[] ReadCeilingLoss()
    {
        var parts = (ceilingLoss.Text ?? "").Split(new[] { ' ', ',', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) throw new ArgumentException("Enter the ceiling transmission loss or select an ACT or gypsum ceiling preset.");
        var values = Network.Numbers(ceilingLoss.Text, parts.Length == 1 ? 1 : 8);
        if (values.Any(value => value < 0))
            throw new ArgumentException("Ceiling transmission loss must be nonnegative.");
        return values.Length == 1 ? Enumerable.Repeat(values[0], 8).ToArray() : values;
    }

    private static Point Coordinates(string value)
    {
        var xyz = Network.Numbers(value, 3);
        return new Point(xyz[0], xyz[1], xyz[2]);
    }

    private sealed class SurfaceInput
    {
        // Generic modeling presets. The occupied-audience spectrum is from Pachyderm's
        // Occupied material (3945506070706560). Scattering values are modeling assumptions.
        internal static readonly (string Name, string Absorption, string Scattering)[] Presets =
        {
            ("Custom", "", ""),
            ("Gypsum board on studs", "0.20 0.29 0.10 0.05 0.04 0.07 0.09 0.09", "0.20"),
            ("Smooth concrete", "0.01 0.01 0.01 0.02 0.02 0.02 0.03 0.03", "0.05"),
            ("1-inch fabric-wrapped panel", "0.04 0.10 0.25 0.65 0.90 0.95 0.95 0.95", "0.10"),
            ("2-inch fabric-wrapped panel", "0.08 0.20 0.65 0.95 0.99 0.99 0.99 0.99", "0.10"),
            ("Carpet on concrete", "0.01 0.02 0.06 0.14 0.37 0.60 0.65 0.65", "0.10"),
            ("Occupied audience", "0.39 0.45 0.50 0.60 0.70 0.70 0.65 0.60", "0.50"),
            (ActName, "0.20 0.35 0.55 0.70 0.75 0.75 0.75 0.75", "0.15"),
            ("Spray-fireproofed structure", "0.05 0.10 0.15 0.25 0.40 0.55 0.65 0.65", "0.30")
        };

        internal string Name { get; }
        internal DropDown Preset { get; } = new()
        {
            ToolTip = "Generic modeling estimates. Edit either coefficient field for a specific assembly. Occupied audience represents full coverage of the selected surface."
        };
        internal NumberFields Absorption { get; } = NumberFields.Octaves();
        internal NumberFields Scattering { get; } = NumberFields.Octaves();
        internal Control Editor { get; }
        internal event Action Changed;
        private bool applying;

        internal SurfaceInput(string name)
        {
            Name = name;
            Absorption.Text = "0.2";
            Scattering.Text = "0.1";
            var layout = new DynamicLayout { Spacing = new Size(6, 3) };
            layout.Add(Preset);
            layout.Add(new Label { Text = "Absorption by octave band (Hz)" });
            layout.Add(Absorption);
            layout.Add(new Label { Text = "Scattering by octave band (Hz)" });
            layout.Add(Scattering);
            Editor = layout;
            foreach (var preset in Presets) Preset.Items.Add(preset.Name);
            Preset.SelectedIndex = 0;
            Preset.SelectedIndexChanged += (_, _) =>
            {
                if (applying || Preset.SelectedIndex <= 0) return;
                var preset = Presets[Preset.SelectedIndex];
                applying = true;
                try
                {
                    Absorption.Text = preset.Absorption;
                    Scattering.Text = preset.Scattering;
                }
                finally { applying = false; }
                Changed?.Invoke();
            };
            Absorption.Changed += () => CoefficientChanged();
            Scattering.Changed += () => CoefficientChanged();
        }

        internal void Load(int preset, string absorption, string scattering)
        {
            applying = true;
            try
            {
                Preset.SelectedIndex = Math.Clamp(preset, 0, Presets.Length - 1);
                Absorption.Text = absorption;
                Scattering.Text = scattering;
            }
            finally { applying = false; }
        }

        private void CoefficientChanged()
        {
            if (applying) return;
            Preset.SelectedIndex = 0;
            Changed?.Invoke();
        }

    }

    private static double[] Coefficients(NumberFields field)
    {
        var tokens = (field.Text ?? "").Split(new[] { ' ', ',', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        var values = Network.Numbers(field.Text, tokens.Length == 1 ? 1 : 8);
        if (values.Any(value => value < 0 || value > 1))
            throw new ArgumentException("Surface coefficients must be between zero and one.");
        return values.Length == 1 ? Enumerable.Repeat(values[0], 8).ToArray() : values;
    }
}


