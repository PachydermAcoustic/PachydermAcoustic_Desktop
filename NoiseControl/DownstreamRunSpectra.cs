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

namespace Pachyderm.Desktop.Noise;

internal static class DownstreamRunSpectra
{
    internal static IReadOnlyList<PowerTrace> Read(Step selected, IReadOnlyList<Step> steps, Calculation calculation)
    {
        var spectra = new List<PowerTrace>();
        if (selected == null || calculation == null) return spectra;
        var children = steps.Where(step => DuctDiagram.HasInlet(step.Kind)).ToLookup(step => step.Upstream.Trim());
        var visited = new HashSet<string>();

        void AddEnd(Step step, int port)
        {
            if (!calculation.Plots.TryGetValue((step.Id, PowerView.Total), out var traces) || port > traces.Count) return;
            string label = $"End #{step.Id} {step.Name}";
            if (DuctDiagram.PortCount(step) > 1) label += $", outlet {port}";
            spectra.Add(new PowerTrace(label, traces[port - 1].Levels, null));
        }

        void VisitPort(Step step, int port)
        {
            string id = DuctDiagram.PortId(step, port);
            if (!visited.Add(id)) return;
            var downstream = children[id].ToArray();
            if (downstream.Length == 0)
            {
                // An unfinished run ends at its last open port. Do not repeat the selection itself.
                if (!ReferenceEquals(step, selected)) AddEnd(step, port);
                return;
            }
            foreach (var child in downstream)
            {
                // Terminal spectra already include the library's end-reflection calculation.
                if (child.Kind == Component.Outlet) AddEnd(child, 1);
                else
                    for (int outlet = 1; outlet <= DuctDiagram.PortCount(child); outlet++) VisitPort(child, outlet);
            }
        }

        for (int port = 1; port <= DuctDiagram.PortCount(selected); port++) VisitPort(selected, port);
        return spectra;
    }
}
