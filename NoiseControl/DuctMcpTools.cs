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

using System.ComponentModel;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Pachyderm_Noise_Control;

namespace Pachyderm.Desktop.Noise;

internal static class DuctMcpTools
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    internal sealed record Tool(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("description")] string Description,
        [property: JsonPropertyName("inputSchema")] JsonElement Schema,
        [property: JsonPropertyName("annotations")] object Annotations);

    private const string Catalog = "noise_control_components";
    private const string Read = "noise_control_worksheet";
    private const string Apply = "noise_control_apply";
    private const string Calculate = "noise_control_calculate";

    internal static readonly Tool[] Definitions =
    {
        Define(Catalog, "List every available Noise Control component and its editable parameters, defaults, units and outlet counts. Optionally request one Kind.",
            """{"type":"object","additionalProperties":false,"properties":{"kind":{"type":"string","description":"Exact worksheet Kind name, e.g. RoundDuct, Junction or Room."}}}"""),
        Define(Read, "Read the active duct worksheet, port connections, and revision required to edit it.", """{"type":"object","additionalProperties":false}"""),
        Define(Calculate, "Calculate the active duct network with Pachyderm and return octave-band power, attenuation, flow and warnings. Does not run room ray tracing.",
            """{"type":"object","additionalProperties":false}"""),
        Define(Apply, "Validate and apply a complete batch to the open worksheet. Upsert by positive Id, remove by Id, or use replace to build a new worksheet. Use the exact PascalCase fields from the component catalog. To insert in an existing run, also update the downstream Upstream in this batch. Use dryRun to calculate and preview without applying.",
            """
            {"type":"object","additionalProperties":false,"properties":{
              "revision":{"type":"string"},"replace":{"type":"boolean"},"dryRun":{"type":"boolean"},
              "upserts":{"type":"array","items":{"type":"object","required":["Id"],"properties":{
                "Id":{"type":"integer","minimum":1},"Kind":{"type":"string"},"Upstream":{"type":"string","description":"Parent Id and one-based outlet, e.g. 3.2."}},
                "additionalProperties":true}},
              "removeIds":{"type":"array","uniqueItems":true,"items":{"type":"integer","minimum":1}}},
              "required":["revision"]}
            """, false)
    };

    private static Tool Define(string name, string description, string schema, bool readOnly = true)
    {
        using var document = JsonDocument.Parse(schema);
        return new Tool(name, description, document.RootElement.Clone(),
            new { readOnlyHint = readOnly, destructiveHint = !readOnly, idempotentHint = readOnly, openWorldHint = false });
    }

    internal static object Call(string name, JsonElement arguments, List<Step> current, Action<List<Step>, bool> commit)
    {
        var args = arguments.ValueKind == JsonValueKind.Undefined ? new JsonObject() :
            JsonNode.Parse(arguments.GetRawText()) as JsonObject ?? throw new ArgumentException("Tool arguments must be an object.");
        return name switch
        {
            Catalog => Describe(args["kind"]?.GetValue<string>()),
            Read => Snapshot(current),
            Apply => Edit(args, current, commit),
            Calculate => Results(current),
            _ => throw new ArgumentException("Unknown tool.")
        };
    }

    private static object Describe(string filter)
    {
        var kinds = filter == null ? Enum.GetValues<Component>() : new[] { ParseKind(filter) };
        return new
        {
            Units = "Duct sizes, lining, bend radius and fan wheel: inches. Straight lengths: feet. Flow: CFM. Pressure: inches water gauge. Explicit XYZ coordinates and room dimensions: metres. Angles: degrees relative to the inlet. A source faces world +X.",
            BandsHz = new[] { 63, 125, 250, 500, 1000, 2000, 4000, 8000 },
            RoomSurfaceOrder = new[] { "Floor", "Ceiling", "Wall -Y", "Wall +X", "Wall +Y", "Wall -X" },
            RoomMaterialPresets = RoomTraceInput.MaterialPresets.Select((preset, index) => new { Index = index, preset.Name, preset.Absorption, preset.Scattering }),
            Components = kinds.Where(kind => kind != Component.Vav || VavCatalog.HasBundledCatalog).Select(kind =>
            {
                var defaults = Worksheet.CreateStep(1, kind, "");
                var properties = TypeDescriptor.GetProperties(defaults);
                return new
                {
                    Kind = kind, defaults.Name, HasInlet = DuctDiagram.HasInlet(kind),
                    DefaultOutletCount = DuctDiagram.PortCount(defaults), Defaults = defaults,
                    Fields = Worksheet.ComponentFields(defaults).Where(field => field != nameof(Step.Id) && field != nameof(Step.Kind))
                        .Concat(kind == Component.Chiller ? new[] { nameof(Step.ChillerKilowatts), nameof(Step.CoolingTons) } : Array.Empty<string>())
                        .Concat(kind == Component.Room ? new[] { nameof(Step.Room) } : Array.Empty<string>()).Distinct()
                        .Select(field => new
                        {
                            Name = field, Label = properties[field].DisplayName, properties[field].Description,
                            Choices = EnumChoices(properties[field].PropertyType)
                        })
                };
            }).ToArray()
        };
    }

    private static string[] EnumChoices(Type type) => type.IsEnum ? Enum.GetNames(type) : null;

    private static Component ParseKind(string value) =>
        Enum.TryParse<Component>(value, ignoreCase: true, out var kind) &&
        (Enum.GetName(kind)?.Equals(value, StringComparison.OrdinalIgnoreCase) ?? false)
            ? kind : throw new ArgumentException($"Unknown component kind '{value}'. Use noise_control_components.");

    private static string Revision(List<Step> steps) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(steps, Json)));

    private static object Snapshot(List<Step> steps) => new
    {
        Revision = Revision(steps), Components = steps,
        Connections = steps.Select(step => new
        {
            step.Id, step.Upstream, Outlets = Enumerable.Range(1, DuctDiagram.PortCount(step)).Select(port => DuctDiagram.PortId(step, port))
        })
    };

    private static object Edit(JsonObject args, List<Step> current, Action<List<Step>, bool> commit)
    {
        if (args["revision"]?.GetValue<string>() != Revision(current))
            throw new ArgumentException("The worksheet changed. Read it again before applying edits.");

        bool replace = args["replace"]?.GetValue<bool>() ?? false;
        bool dryRun = args["dryRun"]?.GetValue<bool>() ?? false;
        var upserts = args["upserts"]?.AsArray() ?? new JsonArray();
        var removeIds = (args["removeIds"]?.AsArray() ?? new JsonArray()).Select(value => value.GetValue<int>()).ToArray();
        if (replace && removeIds.Length != 0)
            throw new ArgumentException("Use upserts alone when replacing the worksheet.");
        if (upserts.Count == 0 && removeIds.Length == 0)
            throw new ArgumentException("Supply components to add or edit, or IDs to remove.");

        var staged = replace ? new List<Step>() :
            JsonSerializer.Deserialize<List<Step>>(JsonSerializer.SerializeToUtf8Bytes(current, Json), Json);
        var touched = new HashSet<int>();
        var added = new Dictionary<int, JsonObject>();
        foreach (int id in removeIds)
        {
            if (!touched.Add(id) || staged.RemoveAll(step => step.Id == id) != 1)
                throw new ArgumentException($"Cannot remove component {id}. Each removed ID must exist and appear once.");
        }

        foreach (var entry in upserts)
        {
            var patch = entry?.AsObject() ?? throw new ArgumentException("Each upsert must be an object.");
            int id = patch["Id"]?.GetValue<int>() ?? 0;
            if (id <= 0 || !touched.Add(id))
                throw new ArgumentException("Use a unique positive Id for each component edited in a batch.");

            int index = staged.FindIndex(step => step.Id == id);
            var prior = index >= 0 ? staged[index] : null;
            var kind = patch.TryGetPropertyValue("Kind", out var kindValue)
                ? ParseKind(kindValue?.GetValue<string>()) : prior?.Kind ?? throw new ArgumentException($"Component {id} needs a Kind.");
            if (prior != null && kind != prior.Kind)
                throw new ArgumentException($"Component {id} already has kind {prior.Kind}. Use a new Id to change its kind.");

            var step = prior ?? Worksheet.CreateStep(id, kind, "");
            var merged = JsonSerializer.SerializeToNode(step, Json).AsObject();
            Merge(merged, patch, $"Component {id}");
            merged["Kind"] = kind.ToString();
            var updated = merged.Deserialize<Step>(Json);
            updated.Upstream = updated.Upstream.Trim();
            if (index < 0)
            {
                staged.Add(updated);
                added.Add(id, patch);
            }
            else staged[index] = updated;
        }

        foreach (var step in Worksheet.CalculationOrder(staged))
        {
            if (!added.TryGetValue(step.Id, out var patch)) continue;
            ComponentDefaults.Inherit(step, staged);
            var merged = JsonSerializer.SerializeToNode(step, Json).AsObject();
            Merge(merged, patch, $"Component {step.Id}");
            staged[staged.FindIndex(item => item.Id == step.Id)] = merged.Deserialize<Step>(Json);
        }
        var prediction = Results(staged);
        if (!dryRun) commit(staged, replace);
        return new { Applied = !dryRun, Worksheet = Snapshot(staged), Calculation = prediction };
    }

    private static void Merge(JsonObject target, JsonObject patch, string path)
    {
        foreach (var (key, value) in patch)
        {
            if (!target.TryGetPropertyValue(key, out var previous))
                throw new ArgumentException($"{path}: unknown field '{key}'. Use the catalog's property names.");
            if (previous is JsonObject nested && value is JsonObject changes)
                Merge(nested, changes, $"{path}.{key}");
            else if (value != null || key is nameof(Step.DiagramX) or nameof(Step.DiagramY))
                target[key] = value == null ? null : JsonNode.Parse(value.ToJsonString());
            else
                throw new ArgumentException($"{path}.{key} cannot be null.");
        }
    }

    private static object Results(List<Step> steps)
    {
        if (steps.Count == 0) return new { Rows = Array.Empty<object>(), ComponentPower = Array.Empty<object>(), Warnings = Array.Empty<string>() };

        var ports = new HashSet<string>(steps.SelectMany(step =>
            Enumerable.Range(1, DuctDiagram.PortCount(step)).Select(port => DuctDiagram.PortId(step, port))));
        var connected = new HashSet<string>();
        foreach (var step in steps)
        {
            string upstream = step.Upstream.Trim();
            if (DuctDiagram.HasInlet(step.Kind))
            {
                if (!ports.Contains(upstream)) throw new ArgumentException($"Component {step.Id} needs an existing upstream outlet (Id.port).");
                if (!connected.Add(upstream)) throw new ArgumentException($"Outlet {upstream} is connected twice. Use a junction to split the run.");
            }
            else if (upstream.Length != 0)
                throw new ArgumentException($"Component {step.Id} has no duct inlet. Leave Upstream empty.");

            if (step.Kind == Component.Room)
            {
                var room = step.Room ?? RoomTraceInput.CreateDefaultSettings();
                var center = Network.Numbers(room.Center, 3);
                RectangularRoomTrace.RoomBounds(new Hare.Geometry.Point(center[0], center[1], center[2]), Network.Numbers(room.Dimensions, 3));
                if (room.Presets.Any(index => index < -1 || index >= RoomTraceInput.MaterialPresets.Count))
                    throw new ArgumentException($"Room {step.Id} contains an unknown material preset index.");
            }
        }

        var calculation = Network.Solve(Worksheet.CalculationOrder(steps));
        return new
        {
            BandsHz = new[] { 63, 125, 250, 500, 1000, 2000, 4000, 8000 },
            Rows = calculation.Rows.Select(row => new
            {
                row.Item, row.Quantity, LevelsDb = row.Levels.Select(Finite),
                FlowCfm = row.Flow.HasValue ? Finite(row.Flow.Value) : null,
                VelocityFpm = row.Velocity.HasValue ? Finite(row.Velocity.Value) : null,
                PressureInWg = row.Pressure.HasValue ? Finite(row.Pressure.Value) : null
            }).ToArray(),
            ComponentPower = calculation.Plots.Select(pair => new
            {
                Id = pair.Key.Item1, Power = pair.Key.Item2,
                Traces = pair.Value.Select(trace => new
                { trace.Label, LevelsDb = trace.Levels.Select(Finite), AttenuationDb = trace.Attenuation?.Select(Finite) })
            }).ToArray(),
            calculation.Warnings
        };
    }

    private static double? Finite(double value) => double.IsFinite(value) ? value : null;
}
