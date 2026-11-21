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

