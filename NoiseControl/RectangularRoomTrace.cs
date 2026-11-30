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

using Hare.Geometry;
using Pachyderm_Acoustic;
using Pachyderm_Acoustic.Environment;
using Pachyderm_Acoustic.Utilities;
using Pachyderm_Noise_Control;

namespace Pachyderm.Desktop.Noise;

internal sealed record RoomTraceRequest(Point Center, double[] Size, Point Receiver, double EarHeight,
    double[][] Absorption, double[][] Scattering, int Rays, double DurationMs,
    RoomOutlet[] Points, DuctBreakoutSegment[] Segments, CeilingBreakout Plenum = null);

internal sealed record CeilingBreakout(double DepthMetres, double[] Loss);

internal sealed record RoomTraceResult(double[][] Levels, Point Min, Point Max, int Columns, int Rows, int SourceCount, int CeilingSourceCount = 0);

internal sealed record RoomTraceProgress(string Stage, int Source = 0, int Sources = 0, int RaysDone = 0, int RaysPerSource = 0)
{
    internal double? Fraction => Sources == 0 ? null : ((Source - 1) + (double)RaysDone / RaysPerSource) / Sources;
}

internal static class RectangularRoomTrace
{
    internal static async Task<RoomTraceResult> Run(RoomTraceRequest request, IProgress<RoomTraceProgress> progress = null)
    {
        progress?.Report(new RoomTraceProgress("Preparing room geometry and sources"));
        const double inset = 0.001;
        var d = request.Size;
        var (min, max) = RoomBounds(request.Center, d);
        if (request.EarHeight <= inset || request.EarHeight >= d[2] - inset)
            throw new ArgumentException("Map height must be inside the room, above the floor.");
        bool Inside(Point p) => p.x > min.x && p.x < max.x && p.y > min.y && p.y < max.y && p.z > min.z && p.z < max.z;
        if (!Inside(request.Receiver)) throw new ArgumentException("The point receiver must be inside the room.");
        var sources = new List<Source>();
        foreach (var point in request.Points)
        {
            var p = point.Position;
            if (!IsInside(point, min, max)) continue;
            // Keep flush outlets just inside the polygon scene.
            var origin = new Point(Math.Clamp(p.x, min.x + inset, max.x - inset),
                Math.Clamp(p.y, min.y + inset, max.y - inset), Math.Clamp(p.z, min.z + inset, max.z - inset));
            sources.Add(new GeodesicSource(point.Power, origin, sources.Count, false));
        }
        int ceilingSources = 0;
        foreach (var segment in request.Segments)
        {
            if (!segment.BreakoutLevels.Any(double.IsFinite)) continue;
            if (Clip(segment, min, max, inset, out var first, out var last))
                sources.Add(segment.CreateSource(first, last, sources.Count, out _));
            if (request.Plenum != null && !(segment.Az == max.z && segment.Bz == max.z) &&
                ClipFootprint(segment, min, max, inset, out first, out last) &&
                ClipAxis(segment.Az, segment.Bz, max.z, max.z + request.Plenum.DepthMetres, ref first, ref last))
            {
                sources.Add(CeilingSource(segment, first, last, max.z - inset, request.Plenum.Loss, sources.Count));
                ceilingSources++;
            }
        }
        if (sources.Count == 0) throw new ArgumentException("No model sources radiate into this room.");

        int columns = Math.Clamp((int)Math.Ceiling(Math.Min(d[0], 12)), 2, 12);
        int rows = Math.Clamp((int)Math.Ceiling(Math.Min(d[1], 12)), 2, 12);
        var receivers = new List<Point> { request.Receiver };
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < columns; x++)
                receivers.Add(new Point(min.x + (x + 0.5) * d[0] / columns,
                    min.y + (y + 0.5) * d[1] / rows, min.z + request.EarHeight));

        var sums = receivers.Select(_ => new double[8]).ToArray();
        var masked = new bool[receivers.Count];
        var scene = Scene(min, max, request);
        int[] bands = { 0, 7 };
        for (int index = 0; index < sources.Count; index++)
        {
            var source = sources[index];
            void Report(string stage, int raysDone = 0) =>
                progress?.Report(new RoomTraceProgress(stage, index + 1, sources.Count, raysDone, request.Rays));

            Report("Calculating direct sound");
            var elements = source is LineSource line ? line.Samples.SelectMany(run => run).ToArray() : new[] { source.Origin };
            var valid = Enumerable.Range(0, receivers.Count).Where(i => !masked[i]).Where(i =>
            {
                bool coincident = elements.Any(p => (p - receivers[i]).Length() < inset);
                if (coincident && i == 0) throw new ArgumentException("Move the point receiver away from the sound source.");
                if (coincident) masked[i] = true;
                return !coincident;
            }).ToArray();
            var bank = new Receiver_Bank(valid.Select(i => receivers[i]).ToArray(), source, scene, 1000,
                request.DurationMs, Receiver_Bank.Type.Stationary, false);
            var direct = new Direct_Sound(source, bank, scene, Enumerable.Range(0, 8).ToArray(), SPL_Only: true);
            direct.Calculate();
            var rays = SplitRayTracer.Create(source, bank, scene, request.DurationMs * scene.Sound_speed(0) / 1000,
                bands, 0, request.Rays, null);
            rays.Begin();
            var completion = rays.WaitForFixedRayCompletionAsync();
            if (progress != null)
            {
                while (!completion.IsCompleted)
                {
                    Report("Tracing reflections", Math.Clamp(Volatile.Read(ref rays._currentRay[0]), 0, request.Rays));
                    await Task.WhenAny(completion, Task.Delay(250)).ConfigureAwait(false);
                }
            }
            await completion.ConfigureAwait(false);
            Report("Combining receiver results", request.Rays);
            rays.Combine_ThreadLocal_Results();

            for (int i = 0; i < valid.Length; i++)
                for (int band = 0; band < 8; band++)
                    sums[valid[i]][band] += direct.EnergyValue(band, i).Sum() + bank.GetEnergyHistogram(band, 0, i).Sum();
        }
        for (int i = 0; i < sums.Length; i++)
            for (int band = 0; band < 8; band++)
            {
                double energy = sums[i][band];
                if (!double.IsFinite(energy) || energy < 0)
                    throw new InvalidOperationException("Pachyderm returned invalid receiver energy.");
                sums[i][band] = masked[i] ? double.NaN :
                    AcousticalMath.SPL_Pressure(Math.Sqrt(energy * scene.Rho_C(receivers[i])));
            }
        progress?.Report(new RoomTraceProgress("Preparing the SPL map and spectrum", sources.Count, sources.Count, request.Rays, request.Rays));
        return new RoomTraceResult(sums, min, max, columns, rows, sources.Count, ceilingSources);
    }

    internal static Point[][] RoomFaces(Point min, Point max)
    {
        var a = new Point(min.x, min.y, min.z);
        var b = new Point(max.x, min.y, min.z);
        var c = new Point(max.x, max.y, min.z);
        var d = new Point(min.x, max.y, min.z);
        var e = new Point(min.x, min.y, max.z);
        var f = new Point(max.x, min.y, max.z);
        var g = new Point(max.x, max.y, max.z);
        var h = new Point(min.x, max.y, max.z);
        return new[] { new[] { a, b, c, d }, new[] { e, h, g, f },
            new[] { a, e, f, b }, new[] { b, f, g, c }, new[] { c, g, h, d }, new[] { d, h, e, a } };
    }

    private static Polygon_Scene Scene(Point min, Point max, RoomTraceRequest request)
    {
        var faces = RoomFaces(min, max);
        var scene = new Polygon_Scene(20, 50, 1013.25, 0, false, true);
        scene.Construct(faces.Select(face => new[] { face }).ToArray(),
            request.Absorption.Select(values => (Pachyderm_Acoustic.Environment.Material)new Basic_Material(values)).ToList(),
            request.Scattering.Select(values => (Scattering)new Lambert_Scattering(values)).ToList(),
            faces.Select(_ => new double[8]).ToList());
        scene.partition();
        return scene;
    }

    private static Source CeilingSource(DuctBreakoutSegment segment, double first, double last,
        double height, double[] loss, int id)
    {
        var start = new Point(segment.Ax, segment.Ay, segment.Az);
        var delta = new Point(segment.Bx, segment.By, segment.Bz) - start;
        double length = delta.Length();
        double retained = length * (last - first);
        if (!(retained > 0)) throw new ArgumentException("The selected above-ceiling duct interval has no length.");
        segment.SourceLevels(length, retained, first, out _, out var power);
        var levels = power.Select((value, band) => value - loss[band]).ToArray();
        var a = start + delta * first;
        var b = start + delta * last;
        var projected = new Vector(b.x - a.x, b.y - a.y, 0);
        double span = projected.Length();
        var origin = new Point(a.x, a.y, height);
        if (span < 0.001)
            return new GeodesicSource(levels, origin + projected * 0.5, id, false);

        int count = Math.Max(2, checked((int)Math.Ceiling(span * 16)) + 1);
        var samples = Enumerable.Range(0, count).Select(i => origin + projected * ((double)i / (count - 1))).ToArray();
        double correction = 10 * Math.Log10(span);
        return new LineSource(samples, span, PachTools.EncodeSourcePower(levels.Select(value => value - correction).ToArray()),
            (count - 1) / span, id, false);
    }

    internal static (Point Min, Point Max) RoomBounds(Point center, double[] size)
    {
        if (size.Any(v => v <= 0.002)) throw new ArgumentException("Room dimensions must be positive.");
        return (new Point(center.x - size[0] / 2, center.y - size[1] / 2, center.z - size[2] / 2),
            new Point(center.x + size[0] / 2, center.y + size[1] / 2, center.z + size[2] / 2));
    }

    internal static bool IsInside(RoomOutlet point, Point min, Point max)
    {
        var p = point.Position;
        return point.Power.Any(double.IsFinite) && p.x >= min.x && p.x <= max.x &&
            p.y >= min.y && p.y <= max.y && p.z >= min.z && p.z <= max.z;
    }

    internal static bool Clip(DuctBreakoutSegment segment, Point min, Point max, double inset, out double first, out double last)
    {
        bool overlaps = ClipFootprint(segment, min, max, inset, out first, out last) &&
            ClipAxis(segment.Az, segment.Bz, min.z + inset, max.z - inset, ref first, ref last);
        return overlaps && (segment.Ax != segment.Bx || segment.Ay != segment.By || segment.Az != segment.Bz);
    }

    private static bool ClipFootprint(DuctBreakoutSegment segment, Point min, Point max, double inset, out double first, out double last)
    {
        first = 0;
        last = 1;
        return ClipAxis(segment.Ax, segment.Bx, min.x + inset, max.x - inset, ref first, ref last) &&
            ClipAxis(segment.Ay, segment.By, min.y + inset, max.y - inset, ref first, ref last);
    }

    private static bool ClipAxis(double a, double b, double min, double max, ref double first, ref double last)
    {
        if (a == b) return a >= min && a <= max;
        double low = (min - a) / (b - a), high = (max - a) / (b - a);
        first = Math.Max(first, Math.Min(low, high));
        last = Math.Min(last, Math.Max(low, high));
        return last > first;
    }
}


