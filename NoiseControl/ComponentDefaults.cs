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

namespace Pachyderm.Desktop.Noise;

internal static class ComponentDefaults
{
    internal static void Inherit(Step step, IReadOnlyList<Step> document, Calculation calculation = null)
    {
        if (!DuctDiagram.HasInlet(step.Kind)) return;
        double? width = null, height = null, lining = null;
        string upstream = step.Upstream.Trim();
        if (calculation != null && calculation.Ports.TryGetValue(upstream, out var state))
        {
            width = state.WidthIn;
            height = state.HeightIn;
            lining = state.LiningIn;
        }
        var visited = new HashSet<int>();
        while ((width == null || lining == null) && upstream.Length > 0)
        {
            int separator = upstream.LastIndexOf('.');
            if (separator < 1 || !int.TryParse(upstream[..separator], out int id)) break;
            var parent = document.FirstOrDefault(item => item.Id == id);
            if (parent == null || !visited.Add(id)) break;
            if (width == null && parent.Kind == Component.Junction)
            {
                int port = int.Parse(upstream[(separator + 1)..], CultureInfo.InvariantCulture);
                var branch = parent.Branches.Split(';', StringSplitOptions.RemoveEmptyEntries)[port - 1];
                var values = Network.Numbers(branch, 6);
                width = values[0];
                height = values[1];
            }
            if (SetsSection(parent.Kind))
            {
                if (width == null)
                {
                    width = parent.WidthOrDiameterIn;
                    height = IsRound(parent.Kind) ? 0 : parent.HeightIn;
                }
                if (lining == null && parent.Kind is not (Component.Flex or Component.Plenum)) lining = parent.LiningIn;
            }
            upstream = parent.Upstream.Trim();
        }
        if (width.HasValue)
        {
            step.WidthOrDiameterIn = width.Value;
            if (IsRound(step.Kind)) step.HeightIn = 0;
            else if (height > 0 || step.Kind is not (Component.RectangularDuct or Component.RectangularElbow))
                step.HeightIn = height ?? 0;
        }
        if (lining.HasValue) step.LiningIn = lining.Value;
        if (step.Kind == Component.Junction && width.HasValue)
        {
            step.Branches = string.Join(";", step.Branches.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(branch =>
            {
                var values = Network.Numbers(branch, 6);
                values[0] = width.Value;
                values[1] = height ?? 0;
                return string.Join(" ", values.Select(value => value.ToString(CultureInfo.InvariantCulture)));
            }));
        }
    }

    private static bool IsRound(Component kind) =>
        kind is Component.RoundDuct or Component.RoundElbow or Component.Flex;

    private static bool SetsSection(Component kind) =>
        kind is Component.Source or Component.Fan or Component.RoundDuct or Component.RectangularDuct or
            Component.Flex or Component.RoundElbow or Component.RectangularElbow or Component.Plenum;
}
