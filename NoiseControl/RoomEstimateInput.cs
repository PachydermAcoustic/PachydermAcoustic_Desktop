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
using Hare.Geometry;
using Pachyderm_Noise_Control;
using Point = Hare.Geometry.Point;

namespace Pachyderm.Desktop.Noise;

internal sealed class RoomEstimateInput : Panel
{
    private readonly DropDown roomData = new() { Width = 135 };
    private readonly Label dimensionLabel = new();
    private readonly NumericStepper dimension = new() { MinValue = 0, MaxValue = 1000000, Width = 100 };
    private readonly NumberFields bands = NumberFields.Octaves();
    private readonly NumberFields receiver = NumberFields.Coordinates();
    private readonly Label bandCaption = new();
    private readonly NumericStepper directivity = new()
    {
        MinValue = 0.01, MaxValue = 100, Value = 1, MaximumDecimalPlaces = 2, Width = 75,
        ToolTip = "Directivity factor toward the receiver, applied to the selected outlets."
    };
    private readonly DynamicLayout receiverInputs = new() { Spacing = new Size(6, 4) };
    private readonly DynamicLayout estimateInputs = new() { Spacing = new Size(6, 4) };
    private readonly GroupBox estimateGroup = new() { Text = "Room estimate" };
    private Calculation calculation;


    internal event Action Changed;

    internal RoomEstimateInput()
    {
        roomData.Items.Add("Absorption");
        roomData.Items.Add("Measured RT60");
        roomData.SelectedIndex = 0;
        receiverInputs.Add(new Label { Text = "Receiver position (m)" });
        receiverInputs.Add(receiver);
        receiverInputs.Add(InputLayout.Row("Outlet Q", directivity));
        var layout = new DynamicLayout { Spacing = new Size(6, 4) };
        estimateInputs.Add(roomData);
        estimateInputs.Add(InputLayout.Row(dimensionLabel, dimension));
        estimateInputs.Add(bandCaption);
        estimateInputs.Add(bands);
        estimateInputs.Add(receiverInputs);
        estimateGroup.Content = estimateInputs;
        layout.Add(estimateGroup);
        estimateInputs.Padding = 6;
        Content = layout;
        UpdateRoomLabels();
        roomData.SelectedIndexChanged += (_, _) =>
        {
            dimension.Value = 0;
            bands.Text = "";
            UpdateRoomLabels();
            Changed?.Invoke();
        };
        dimension.ValueChanged += (_, _) => Changed?.Invoke();
        bands.Changed += () => Changed?.Invoke();
        receiver.Changed += () => Changed?.Invoke();
        directivity.ValueChanged += (_, _) => Changed?.Invoke();
    }

    internal void ShowEstimate(bool visible, bool receiver)
    {
        estimateGroup.Visible = visible;
        receiverInputs.Visible = receiver;
    }

    internal Calculation Model => calculation ??
        throw new ArgumentException("Calculate a duct network to find sources for this room.");

    internal void Load(RoomSettings room)
    {
        roomData.SelectedIndex = Math.Clamp(room.EstimateBasis, 0, 1);
        dimension.Value = room.EstimateDimension;
        bands.Text = room.EstimateBands;
        receiver.Text = room.EstimateReceiver;
        directivity.Value = room.OutletDirectivity;
    }

    internal void Store(RoomSettings room)
    {
        room.EstimateBasis = roomData.SelectedIndex;
        room.EstimateDimension = dimension.Value;
        room.EstimateBands = bands.Text;
        room.EstimateReceiver = receiver.Text;
        room.OutletDirectivity = directivity.Value;
    }

    internal void SetSources(Calculation value) => calculation = value;

    internal RoomSoundLevels Calculate(bool atReceiver, Point min, Point max)
    {
        var settings = new RoomSettings();
        Store(settings);
        return Calculate(Model, settings, atReceiver, min, max);
    }

    internal static RoomSoundLevels Calculate(Calculation model, RoomSettings settings)
    {
        var center = Network.Numbers(settings.Center, 3);
        var (min, max) = RectangularRoomTrace.RoomBounds(new Point(center[0], center[1], center[2]), Network.Numbers(settings.Dimensions, 3));
        return Calculate(model, settings, settings.PredictionMode == 2, min, max);
    }

    private static RoomSoundLevels Calculate(Calculation model, RoomSettings settings, bool atReceiver, Point min, Point max)
    {
        var spectrum = Network.Numbers(settings.EstimateBands, 8);
        var roomConstants = settings.EstimateBasis == 0
            ? RoomSound.RoomConstants(settings.EstimateDimension, spectrum)
            : RoomSound.EffectiveAreasFromRt60(settings.EstimateDimension, spectrum);
        var outlets = model.RoomOutlets.Where(outlet => RectangularRoomTrace.IsInside(outlet, min, max))
            .Select(outlet => new RoomSound.PointSource(outlet.Position, outlet.Power, settings.OutletDirectivity))
            .Concat(model.RadiatingEquipment.Where(equipment => RectangularRoomTrace.IsInside(equipment, min, max))
                .Select(equipment => new RoomSound.PointSource(equipment.Position, equipment.Power))).ToArray();
        var breakout = new List<DuctBreakoutSegment>();
        foreach (var segment in model.Breakout)
            if (segment.BreakoutLevels.Any(double.IsFinite) &&
                RectangularRoomTrace.Clip(segment, min, max, 0, out var first, out var last))
                breakout.Add(segment.Slice(first, last));
        if (outlets.Length == 0 && breakout.Count == 0)
            throw new ArgumentException("No model sources radiate into this room.");
        if (!atReceiver) return RoomSound.Diffuse(roomConstants, outlets, breakout);
        var xyz = Network.Numbers(settings.EstimateReceiver, 3);
        return RoomSound.AtReceiver(roomConstants, new Point(xyz[0], xyz[1], xyz[2]), outlets, breakout);
    }

    private void UpdateRoomLabels()
    {
        bool absorption = roomData.SelectedIndex == 0;
        dimensionLabel.Text = absorption ? "Surface area (m²)" : "Volume (m³)";
        bandCaption.Text = absorption ? "Mean absorption by octave band (Hz)" : "RT60 by octave band (s)";
        bands.ToolTip = "Octave order: 63 Hz to 8 kHz, separated by spaces or commas.";
    }

    private static string EquipmentKey(RoomOutlet equipment) => $"equipment:{equipment.Id}";
    private static string OutletKey(RoomOutlet outlet) => $"outlet:{outlet.Id}";
    private static string BreakoutKey(DuctBreakoutSegment segment) => $"breakout:{segment.PathId}:{segment.NodeId}";
}

