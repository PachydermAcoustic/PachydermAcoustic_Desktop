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

namespace Pachyderm.Desktop.Noise;

internal sealed class RoomProgressWindow : Form
{
    private readonly Label stage = new() { Text = "Preparing room simulation", Wrap = WrapMode.Word };
    private readonly Label detail = new();
    private readonly ProgressBar bar = new() { Indeterminate = true, MaxValue = 1000 };
    private bool closed;

    internal RoomProgressWindow(string roomName, Window owner)
    {
        Title = "Room simulation";
        Owner = owner;
        Topmost = true;
        Resizable = false;
        ShowInTaskbar = false;
        ClientSize = new Size(380, 120);

        var layout = new DynamicLayout { Padding = 12, Spacing = new Size(6, 8) };
        if (!string.IsNullOrWhiteSpace(roomName))
            layout.Add(new Label { Text = roomName, Wrap = WrapMode.Word });
        layout.Add(stage);
        layout.Add(bar);
        layout.Add(detail);
        Content = layout;
        Closed += (_, _) => closed = true;
    }

    internal void Update(RoomTraceProgress progress)
    {
        if (closed || IsDisposed) return;
        stage.Text = progress.Stage;
        bar.Indeterminate = !progress.Fraction.HasValue;
        if (progress.Fraction is double fraction)
        {
            bar.Value = (int)Math.Round(1000 * Math.Clamp(fraction, 0, 1));
            detail.Text = $"Source {progress.Source} of {progress.Sources} · {progress.RaysDone:N0} / {progress.RaysPerSource:N0} rays";
        }
    }

    internal void Finish()
    {
        if (!closed && !IsDisposed) Close();
    }
}

