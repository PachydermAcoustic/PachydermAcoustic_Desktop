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
