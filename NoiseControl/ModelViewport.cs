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

using System.Numerics;
using Eto.Drawing;
using Eto.Forms;
using Eto.Veldrid;
using Veldrid;
using HarePoint = Hare.Geometry.Point;

namespace Pachyderm.Desktop.Noise;

internal sealed class ModelViewport : VeldridSurface
{
    private readonly int uiThread = Environment.CurrentManagedThreadId;
    private ViewportVertex[] ducts = Array.Empty<ViewportVertex>();
    private (Step Step, Vector3[][] Faces)[] rooms = Array.Empty<(Step, Vector3[][])>();
    private Step selected;
    private Vector4[] ductColors = Array.Empty<Vector4>();
    private int[] ductOwners = Array.Empty<int>();
    private (int Id, int First, int Count, Vector3 Min, Vector3 Max)[] pickSections = Array.Empty<(int, int, int, Vector3, Vector3)>();
    private PointF pressed;
    private bool moved;
    internal event Action<int> ComponentSelected;
    internal event Action<int?, PointF> ContextRequested;
    private ViewportRenderer renderer;
    private Vector3 ductMin = new(float.PositiveInfinity), ductMax = new(float.NegativeInfinity);
    private Vector3 center;
    private float radius = 1;
    private float yaw = -0.8f, pitch = 0.55f, zoom = 1;
    private PointF pan, last;
    private MouseButtons drag;
    private bool panGesture;
    private int? centeredComponent;
    private bool ductsChanged = true, roomsChanged = true, labelsChanged = true, needsFrame = true;
    private bool disposed, renderFailed;
    private int queuedFrame;
    internal event Action<string> RenderingFailed;
    internal string RenderingError { get; private set; }

    internal ModelViewport() : base(PreferredBackend,
        new GraphicsDeviceOptions(false, Veldrid.PixelFormat.R32_Float, false,
            ResourceBindingModel.Improved, true, true))
    {
        Draw += (_, _) => RequestFrame();
        Resize += (_, _) => Invalidate();
        MouseDoubleClick += (_, e) => CenterClickedComponent(e);
    }

    internal static void RegisterPlatform()
    {
#if WINDOWS
        Eto.Platform.Instance.Add<VeldridSurface.IHandler>(() => new ViewportWpfHandler());
#elif PACH_GPU_MAC
        Eto.Platform.Instance.Add<VeldridSurface.IHandler>(() => new Eto.Veldrid.Mac.MacVeldridSurfaceHandler());
#else
        Eto.Platform.Instance.Add<VeldridSurface.IHandler>(() => new Eto.Veldrid.Gtk.GtkVeldridSurfaceHandler());
#endif
    }

    private static Vector3 ToVector(HarePoint point) => new((float)point.x, (float)point.y, (float)point.z);
    private static Vector4 ToVector(Color color) => new(color.R, color.G, color.B, color.A);
    private static bool IsFinite(Vector3 p) => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);

    internal void SetSections(IReadOnlyList<DuctSection> sections, double[] levels, DuctColorScale scale)
    {
        var vertices = new List<ViewportVertex>();
        var owners = new List<int>();
        var picks = new List<(int, int, int, Vector3, Vector3)>();
        ductMin = new Vector3(float.PositiveInfinity);
        ductMax = new Vector3(float.NegativeInfinity);
        for (int i = 0; i < sections.Count; i++)
        {
            var color = ToVector(scale.ForLevel(levels[i]));
            int first = vertices.Count;
            var min = new Vector3(float.PositiveInfinity);
            var max = new Vector3(float.NegativeInfinity);
            foreach (var line in sections[i].Lines)
            {
                for (int j = 1; j < line.Length; j++)
                {
                    var a = ToVector(line[j - 1]);
                    var b = ToVector(line[j]);
                    if (!IsFinite(a) || !IsFinite(b)) continue;
                    vertices.Add(new ViewportVertex(a, color, Vector3.Zero));
                    vertices.Add(new ViewportVertex(b, color, Vector3.Zero));
                    owners.Add(sections[i].ComponentId);
                    owners.Add(sections[i].ComponentId);
                    min = Vector3.Min(min, Vector3.Min(a, b));
                    max = Vector3.Max(max, Vector3.Max(a, b));
                    ductMin = Vector3.Min(ductMin, Vector3.Min(a, b));
                    ductMax = Vector3.Max(ductMax, Vector3.Max(a, b));
                }
            }
            if (vertices.Count > first)
                picks.Add((sections[i].ComponentId, first, vertices.Count - first, min, max));
        }
        ducts = vertices.ToArray();
        ductColors = ducts.Select(vertex => vertex.Color).ToArray();
        ductOwners = owners.ToArray();
        pickSections = picks.ToArray();
        ApplySelection();
        ductsChanged = labelsChanged = true;
        UpdateBounds();
    }

    internal void SetRooms(IEnumerable<Step> steps, Step selection)
    {
        if (!ReferenceEquals(selected, selection))
        {
            selected = selection;
            ApplySelection();
        }
        var modelRooms = new List<(Step, Vector3[][])>();
        foreach (var step in steps.Where(step => step.Kind == Component.Room && step.Room != null))
        {
            try
            {
                var xyz = Network.Numbers(step.Room.Center, 3);
                var (min, max) = RectangularRoomTrace.RoomBounds(new HarePoint(xyz[0], xyz[1], xyz[2]),
                    Network.Numbers(step.Room.Dimensions, 3));
                if (!IsFinite(ToVector(min)) || !IsFinite(ToVector(max))) continue;
                modelRooms.Add((step, RectangularRoomTrace.RoomFaces(min, max)
                    .Select(face => face.Select(ToVector).ToArray()).ToArray()));
            }
            catch (ArgumentException) { /* The room editor may contain a partially entered value. */ }
        }
        rooms = modelRooms.ToArray();
        roomsChanged = labelsChanged = true;
        UpdateBounds();
    }

    private void ApplySelection()
    {
        for (int i = 0; i < ducts.Length; i++)
            ducts[i] = ducts[i] with { Color = selected != null && ductOwners[i] == selected.Id
                ? new Vector4(1, 1, 0, 1) : ductColors[i] };
        ductsChanged = true;
    }

    // Picking runs only on clicks. Orbiting keeps the existing GPU geometry unchanged.
    private int? PickComponent(PointF point)
    {
        if (GraphicsDevice == null || Width <= 0 || Height <= 0) return null;
        var camera = Camera();
        if (!Matrix4x4.Invert(camera.ViewProjection, out var inverse)) return null;
        float x = 2 * point.X / Width - 1;
        float y = (1 - 2 * point.Y / Height) * camera.Viewport.Z;
        Vector3 Unproject(float z)
        {
            var p = Vector4.Transform(new Vector4(x, y, z, 1), inverse);
            return new Vector3(p.X, p.Y, p.Z) / p.W;
        }
        var origin = Unproject(GraphicsDevice.IsDepthRangeZeroToOne ? 0 : -1);
        var direction = Vector3.Normalize(Unproject(1) - origin);
        float nearest = float.PositiveInfinity;
        int? result = null;
        float tolerance = radius * 8 / (Math.Min(Width, Height) * zoom);
        foreach (var section in pickSections)
        {
            if (section.Id <= 0 || !IntersectBox(origin, direction, section.Min - new Vector3(tolerance),
                section.Max + new Vector3(tolerance), out float distance) || distance >= nearest) continue;
            var points = new List<Vector2>();
            for (int i = section.First; i < section.First + section.Count; i++)
            {
                var clip = Vector4.Transform(new Vector4(ducts[i].Position, 1), camera.ViewProjection);
                if (clip.W <= 0) continue;
                points.Add(new Vector2((clip.X / clip.W + 1) * Width / 2,
                    (1 - clip.Y / clip.W * camera.Viewport.Z) * Height / 2));
            }
            if (!InsideOutline(points, new Vector2(point.X, point.Y))) continue;
            result = section.Id;
            nearest = distance;
        }
        // Room shells are transparent; prefer a duct inside the room over its front wall.
        if (result.HasValue) return result;
        foreach (var room in rooms)
        {
            var corners = room.Faces.SelectMany(face => face).ToArray();
            var min = corners.Aggregate(Vector3.Min);
            var max = corners.Aggregate(Vector3.Max);
            if (IntersectBox(origin, direction, min, max, out float distance) && distance < nearest)
            {
                nearest = distance;
                result = room.Step.Id;
            }
        }
        return result;
    }

    private static bool IntersectBox(Vector3 origin, Vector3 direction, Vector3 min, Vector3 max, out float distance)
    {
        float near = 0, far = float.PositiveInfinity;
        for (int axis = 0; axis < 3; axis++)
        {
            float o = axis == 0 ? origin.X : axis == 1 ? origin.Y : origin.Z;
            float d = axis == 0 ? direction.X : axis == 1 ? direction.Y : direction.Z;
            float low = axis == 0 ? min.X : axis == 1 ? min.Y : min.Z;
            float high = axis == 0 ? max.X : axis == 1 ? max.Y : max.Z;
            if (Math.Abs(d) < 1e-8f)
            {
                if (o < low || o > high) { distance = 0; return false; }
                continue;
            }
            float a = (low - o) / d, b = (high - o) / d;
            near = Math.Max(near, Math.Min(a, b));
            far = Math.Min(far, Math.Max(a, b));
            if (near > far) { distance = 0; return false; }
        }
        distance = near;
        return true;
    }

    private static bool InsideOutline(List<Vector2> points, Vector2 point)
    {
        var sorted = points.Distinct().OrderBy(p => p.X).ThenBy(p => p.Y).ToArray();
        if (sorted.Length < 2) return false;
        static float Cross(Vector2 a, Vector2 b, Vector2 c) =>
            (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        var hull = new List<Vector2>();
        foreach (var p in sorted)
        {
            while (hull.Count >= 2 && Cross(hull[^2], hull[^1], p) <= 0) hull.RemoveAt(hull.Count - 1);
            hull.Add(p);
        }
        int lower = hull.Count;
        for (int i = sorted.Length - 2; i >= 0; i--)
        {
            var p = sorted[i];
            while (hull.Count > lower && Cross(hull[^2], hull[^1], p) <= 0) hull.RemoveAt(hull.Count - 1);
            hull.Add(p);
        }
        hull.RemoveAt(hull.Count - 1);
        for (int i = 0; i < hull.Count; i++)
        {
            var a = hull[i];
            var b = hull[(i + 1) % hull.Count];
            if (Cross(a, b, point) < -4 * Vector2.Distance(a, b)) return false;
        }
        return true;
    }

    internal void Fit()
    {
        centeredComponent = null;
        pan = default;
        zoom = 1;
        UpdateBounds();
    }

    internal bool CenterOnComponent(int id)
    {
        if (!TryComponentCenter(id, out var target)) return false;
        centeredComponent = id;
        center = target;
        pan = default;
        Invalidate();
        return true;
    }

    private bool TryComponentCenter(int id, out Vector3 target)
    {
        var min = new Vector3(float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity);
        foreach (var section in pickSections)
            if (section.Id == id) { min = Vector3.Min(min, section.Min); max = Vector3.Max(max, section.Max); }
        foreach (var room in rooms)
            if (room.Step.Id == id)
                foreach (var corner in room.Faces.SelectMany(face => face))
                { min = Vector3.Min(min, corner); max = Vector3.Max(max, corner); }
        target = min + (max - min) / 2;
        return IsFinite(target);
    }

    private void UpdateBounds()
    {
        var min = ductMin;
        var max = ductMax;
        foreach (var (_, faces) in rooms)
            foreach (var face in faces)
                foreach (var corner in face)
                {
                    min = Vector3.Min(min, corner);
                    max = Vector3.Max(max, corner);
                }
        if (IsFinite(min) && IsFinite(max))
        {
            center = min + (max - min) / 2;
            radius = Math.Max(0.1f, (max - min).Length() / 2);
        }
        if (centeredComponent.HasValue)
        {
            if (TryComponentCenter(centeredComponent.Value, out var target)) center = target;
            else centeredComponent = null;
        }
        Invalidate();
    }

    // Mac's display link can call Draw/Resize from its display thread. Keep scene edits,
    // rendering and teardown on the UI thread. GTK's GL callback renders synchronously
    // while its handler has made the OpenGL context available.
    private void RequestFrame()
    {
        if (disposed || (OperatingSystem.IsMacOS() && !Volatile.Read(ref needsFrame))) return;
        if (Environment.CurrentManagedThreadId == uiThread)
        {
            RenderFrame();
            return;
        }
        if (Interlocked.Exchange(ref queuedFrame, 1) != 0) return;
        Application.Instance.AsyncInvoke(() =>
        {
            Interlocked.Exchange(ref queuedFrame, 0);
            if (!disposed) RenderFrame();
        });
    }

    protected override void OnResize(Eto.Veldrid.ResizeEventArgs e)
    {
        if (disposed || e.Width <= 0 || e.Height <= 0) return;
        if (Environment.CurrentManagedThreadId != uiThread)
        {
            Application.Instance.AsyncInvoke(() => OnResize(e));
            return;
        }
        base.OnResize(e);
        needsFrame = true;
    }

    internal new void Invalidate()
    {
        needsFrame = true;
        base.Invalidate();
    }

    private void RenderFrame()
    {
        if (disposed || renderFailed || GraphicsDevice == null || Swapchain == null ||
            Width <= 0 || Height <= 0 || RenderWidth <= 0 || RenderHeight <= 0) return;
        // WPF/GTK paint events can need a fresh presentation even when the camera is unchanged.
        // The macOS display link also fires while idle, so skip its unchanged frames.
        if (OperatingSystem.IsMacOS() && !needsFrame) return;
        try
        {
            renderer ??= new ViewportRenderer(GraphicsDevice, Swapchain);
            if (ductsChanged)
            {
                renderer.SetDucts(ducts);
                ductsChanged = false;
            }
            if (roomsChanged)
            {
                UploadRooms();
                roomsChanged = false;
            }
            if (labelsChanged)
            {
                UploadLabels();
                labelsChanged = false;
            }
            renderer.Draw(Camera());
            needsFrame = false;
        }
        catch (Exception error)
        {
            renderFailed = true;
            RenderingError = error.ToString();
            RenderingFailed?.Invoke(error.Message);
        }
    }

    private ViewportCamera Camera()
    {
        var towardCamera = new Vector3(MathF.Cos(pitch) * MathF.Cos(yaw), MathF.Cos(pitch) * MathF.Sin(yaw), MathF.Sin(pitch));
        var eye = center + radius * 3 * towardCamera;
        var view = Matrix4x4.CreateLookAt(eye, center, Vector3.UnitZ);
        float focal = Math.Min(Width, Height) * 1.18f * zoom;
        float fieldOfView = 2 * MathF.Atan(Height / (2 * focal));
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(fieldOfView, (float)Width / Height, radius * 0.01f, radius * 10);
        projection *= Matrix4x4.CreateTranslation(2 * pan.X / Width, -2 * pan.Y / Height, 0);
        if (!GraphicsDevice.IsDepthRangeZeroToOne)
        {
            var depth = Matrix4x4.Identity;
            depth.M33 = 2;
            depth.M43 = -1;
            projection *= depth;
        }
        float yDirection = GraphicsDevice.IsClipSpaceYInverted ? -1 : 1;
        projection *= Matrix4x4.CreateScale(1, yDirection, 1);
        return new ViewportCamera(view * projection, new Vector4(eye, ducts.Length == 0 && rooms.Length == 0 ? 0 : 1),
            new Vector4(Width, Height, yDirection, 0));
    }

    private void UploadRooms()
    {
        var faces = new List<ViewportVertex>();
        var lines = new List<ViewportVertex>();
        foreach (var (step, polygons) in rooms)
        {
            bool active = ReferenceEquals(step, selected);
            var fill = ToVector(active ? Color.FromArgb(190, 226, 229) : Color.FromArgb(231, 239, 244));
            var outline = ToVector(active ? Colors.Yellow : Color.FromArgb(118, 145, 159));
            foreach (var face in polygons)
            {
                var normal = Vector3.Cross(face[1] - face[0], face[2] - face[0]);
                foreach (int index in new[] { 0, 1, 2, 0, 2, 3 })
                    faces.Add(new ViewportVertex(face[index], fill, normal));
                for (int i = 0; i < face.Length; i++)
                {
                    lines.Add(new ViewportVertex(face[i], outline, Vector3.Zero));
                    lines.Add(new ViewportVertex(face[(i + 1) % face.Length], outline, Vector3.Zero));
                }
            }
        }
        renderer.SetRooms(faces.ToArray(), lines.ToArray());
    }

    private void UploadLabels()
    {
        const int cellHeight = 24;
        var font = SystemFonts.Default();
        bool empty = ducts.Length == 0 && rooms.Length == 0;
        int count = empty ? 1 : rooms.Length;
        int cellWidth = Math.Max(320, (int)MathF.Ceiling(rooms
            .Select(room => font.MeasureString(room.Step.Name).Width).DefaultIfEmpty(0).Max()) + 1);
        float pixelScale = ParentWindow?.LogicalPixelSize ?? 1;
        int columns = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(count)));
        int rows = Math.Max(1, (count + columns - 1) / columns);
        int width = (int)MathF.Ceiling(cellWidth * columns * pixelScale);
        int height = (int)MathF.Ceiling(cellHeight * rows * pixelScale);
        var vertices = new List<ViewportLabelVertex>();
        using var bitmap = new Bitmap(width, height, Eto.Drawing.PixelFormat.Format32bppRgba);
        using (var graphics = new Graphics(bitmap))
        {
            graphics.Clear(Colors.Transparent);
            graphics.ScaleTransform(pixelScale);
            for (int i = 0; i < count; i++)
            {
                int x = (i % columns) * cellWidth, y = (i / columns) * cellHeight;
                string text = empty ? "Add ductwork or a room to see the model." : rooms[i].Step.Name;
                graphics.SetClip(new Rectangle(x, y, cellWidth, cellHeight));
                graphics.DrawText(font, empty ? Colors.DimGray : Colors.DarkSlateGray, x, y, text);
                graphics.ResetClip();
                float textWidth = Math.Min(cellWidth, MathF.Ceiling(font.MeasureString(text).Width) + 1);
                var anchor = empty ? center : rooms[i].Faces[1][0];
                var offset = empty ? new Vector2(16, 16) : new Vector2(5, -15);
                var a = new ViewportLabelVertex(anchor, offset, new Vector2(x * pixelScale / width, y * pixelScale / height));
                var b = new ViewportLabelVertex(anchor, offset + new Vector2(textWidth, 0), new Vector2((x + textWidth) * pixelScale / width, y * pixelScale / height));
                var c = new ViewportLabelVertex(anchor, offset + new Vector2(textWidth, cellHeight), new Vector2((x + textWidth) * pixelScale / width, (y + cellHeight) * pixelScale / height));
                var d = new ViewportLabelVertex(anchor, offset + new Vector2(0, cellHeight), new Vector2(x * pixelScale / width, (y + cellHeight) * pixelScale / height));
                vertices.AddRange(new[] { a, b, c, a, c, d });
            }
        }
        var pixels = new byte[width * height * 4];
        using (var data = bitmap.Lock())
        {
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    var color = data.GetPixel(x, y);
                    int index = (y * width + x) * 4;
                    pixels[index] = (byte)color.Rb;
                    pixels[index + 1] = (byte)color.Gb;
                    pixels[index + 2] = (byte)color.Bb;
                    pixels[index + 3] = (byte)color.Ab;
                }
        }
        renderer.SetLabels(vertices.ToArray(), pixels, (uint)width, (uint)height);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if ((e.Buttons & (MouseButtons.Primary | MouseButtons.Alternate | MouseButtons.Middle)) == 0) return;
        drag = e.Buttons;
        panGesture = (e.Modifiers & Keys.Shift) != 0;
        last = pressed = e.Location;
        moved = false;
        Focus();
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (drag == MouseButtons.None) return;
        if (!moved && Math.Abs(e.Location.X - pressed.X) + Math.Abs(e.Location.Y - pressed.Y) < 4) return;
        moved = true;
        float x = e.Location.X - last.X, y = e.Location.Y - last.Y;
        last = e.Location;
        if ((drag & MouseButtons.Primary) != 0 && !panGesture)
        {
            yaw -= x * 0.008f;
            pitch = Math.Clamp(pitch + y * 0.008f, -1.55f, 1.55f);
        }
        else pan = new PointF(pan.X + x, pan.Y + y);
        Invalidate();
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        var button = drag;
        drag = MouseButtons.None;
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (!moved && !panGesture && button != MouseButtons.None)
        {
            int? component = PickComponent(e.Location);
            if ((button & MouseButtons.Alternate) != 0) ContextRequested?.Invoke(component, e.Location);
            else if ((button & MouseButtons.Primary) != 0 && component.HasValue)
                ComponentSelected?.Invoke(component.Value);
        }
    }

    private void CenterClickedComponent(MouseEventArgs e)
    {
        if ((e.Buttons & MouseButtons.Primary) == 0 || (e.Modifiers & Keys.Shift) != 0) return;
        int? component = PickComponent(e.Location);
        if (!component.HasValue) return;
        drag = MouseButtons.None;
        if (IsMouseCaptured) ReleaseMouseCapture();
        ComponentSelected?.Invoke(component.Value);
        CenterOnComponent(component.Value);
        e.Handled = true;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        zoom = Math.Clamp(zoom * MathF.Pow(1.15f, e.Delta.Height), 0.15f, 20f);
        Invalidate();
        e.Handled = true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;
            renderer?.Dispose();
            Swapchain?.Dispose();
            GraphicsDevice?.Dispose();
        }
        base.Dispose(disposing);
    }
}
