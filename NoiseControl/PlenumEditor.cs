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
using Eto.Drawing;
using Eto.Forms;
using Pachyderm_Noise_Control.ASHRAE;

namespace Pachyderm.Desktop.Noise;

internal sealed class PlenumEditor : Panel
{
    internal PlenumEditor(PlenumSettings settings, Action changed)
    {
        var status = new Label { Wrap = WrapMode.Word };
        var layout = new DynamicLayout { Spacing = new Size(6, 6) };
        NumberFields Numbers(string caption, double[] values, string[] labels, Action<double[]> save)
        {
            var fields = new NumberFields(labels) { Text = string.Join(" ", values.Select(v => v.ToString(CultureInfo.InvariantCulture))) };
            fields.Changed += () =>
            {
                try { save(Network.Numbers(fields.Text, values.Length)); status.Text = ""; changed(); }
                catch (ArgumentException error) { status.Text = error.Message; }
                catch (FormatException) { status.Text = "Finish entering the numeric values."; }
            };
            layout.Add(new Label { Text = caption });
            layout.Add(fields);
            return fields;
        }
        void Choice(string caption, string[] names, int selected, Action<int> save)
        {
            var list = new DropDown { Width = 240 };
            foreach (var name in names) list.Items.Add(name);
            list.SelectedIndex = selected;
            list.SelectedIndexChanged += (_, _) => { if (list.SelectedIndex >= 0) { save(list.SelectedIndex); changed(); } };
            layout.Add(InputLayout.Row(caption, list));
        }
        Numbers("Clear chamber dimensions (ft)", new[] { settings.LengthFt, settings.WidthFt, settings.HeightFt },
            new[] { "Length", "Width", "Height" }, v => { settings.LengthFt = v[0]; settings.WidthFt = v[1]; settings.HeightFt = v[2]; });
        Choice("Outlet face", new[] { "End", "Left", "Right", "Up", "Down" }, (int)settings.Outlet, i => settings.Outlet = (PlenumOutlet)i);
        Numbers("Outlet offsets (ft)", new[] { settings.HorizontalOffsetFt, settings.VerticalOffsetFt }, new[] { "Horizontal / along-wall", "Vertical / cross-wall" },
            v => { settings.HorizontalOffsetFt = v[0]; settings.VerticalOffsetFt = v[1]; });
        layout.Add(new Label { Text = "End outlet: offsets from inlet axis. Side outlet: along-wall offset from chamber midpoint, then cross-wall offset.", Wrap = WrapMode.Word });
        Choice("Low-frequency wall", new[] { "Unspecified (no low-frequency credit)", "1 in fabric-faced fiberglass", "2 in fabric-faced fiberglass", "4 in perforated-faced fiberglass", "8 in perforated-faced fiberglass", "4 in tuned (no media)", "4 in double-solid-metal fiberglass" },
            (int)settings.Wall, i => settings.Wall = (PlenumWall)i);
        var materials = new[] { "Concrete", "Bare sheet metal", "1 in fiberglass, 3 lb/ft3", "2 in fiberglass, 3 lb/ft3", "3 in fiberglass, 3 lb/ft3", "4 in fiberglass, 3 lb/ft3" };
        layout.Add(new Label { Text = "Wall construction controls the low-frequency correction. Surface material and coverage control higher-frequency absorption.", Wrap = WrapMode.Word });
        Choice("Absorbing surface", materials, (int)settings.Lining, i => settings.Lining = (PlenumLining)i);
        Numbers("Lining coverage (fraction of net wall area)", new[] { settings.LinedFraction }, new[] { "0 to 1" }, v => settings.LinedFraction = v[0]);
        Choice("Other surface", materials, (int)settings.BareSurface, i => settings.BareSurface = (PlenumLining)i);
        Choice("Inlet location / Q", new[] { "Wall center (Q = 2)", "Near corner (Q = 4)" }, settings.Directivity == 4 ? 1 : 0, i => settings.Directivity = i == 0 ? 2 : 4);
        layout.Add(new Label { Text = "Custom average absorption, 63 Hz to 4 kHz (optional; blank uses materials/coverage)" });
        var absorption = new NumberFields("63", "125", "250", "500", "1k", "2k", "4k");
        absorption.Text = settings.Absorption == null ? "" : string.Join(" ", settings.Absorption.Take(7).Select(v => v.ToString(CultureInfo.InvariantCulture)));
        absorption.Changed += () =>
        {
            try { settings.Absorption = string.IsNullOrWhiteSpace(absorption.Text) ? null : Network.Numbers(absorption.Text, 7); status.Text = ""; changed(); }
            catch (ArgumentException error) { status.Text = error.Message; }
            catch (FormatException) { status.Text = "Finish entering the absorption coefficients."; }
        };
        layout.Add(absorption);
        Numbers("Sound speed (ft/s)", new[] { settings.SoundSpeedFps }, new[] { "c" }, v => settings.SoundSpeedFps = v[0]);
        layout.Add(new Label { Text = "ASHRAE method: 63 Hz-4 kHz octave centers; 8 kHz TL is conservatively extrapolated from 2/4 kHz. Plenum shell breakout and regenerated noise are not predicted.", Wrap = WrapMode.Word });
        layout.Add(status);
        Content = layout;
    }
}
