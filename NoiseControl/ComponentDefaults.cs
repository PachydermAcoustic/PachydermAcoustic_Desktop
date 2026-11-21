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
