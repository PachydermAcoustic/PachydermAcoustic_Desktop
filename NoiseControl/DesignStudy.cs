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

using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pachyderm.Desktop.Noise;

internal sealed class SavedRoomSpectrum
{
    public string ModelSignature { get; set; }
    public double[] Levels { get; set; }
}

internal sealed class DesignAlternative
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Working model";
    public List<Step> Steps { get; set; } = new();
    public Dictionary<int, SavedRoomSpectrum> RoomResults { get; set; } = new();
}

internal sealed class ComparisonLimits
{
    public double? MaxVelocityFpm { get; set; }
    public double? MaxPathPressureInWg { get; set; }
    public double? MaxNc { get; set; }
    public double? MaxRc { get; set; }
}

internal sealed class DesignStudy
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new JsonStringEnumConverter() }
    };
    public string Format { get; set; } = "Pachyderm.NoiseControl.Alternatives";
    public int Version { get; set; } = 1;
    public List<DesignAlternative> Alternatives { get; set; } = new();
    public Guid ActiveId { get; set; }
    public DesignAlternative Baseline { get; set; }
    public ComparisonLimits Limits { get; set; } = new();
    public int NextComponentId { get; set; } = 1;
    [JsonIgnore] public DesignAlternative Active => Alternatives.Single(item => item.Id == ActiveId);

    internal static DesignStudy Create(List<Step> steps)
    {
        var alternative = new DesignAlternative { Steps = steps };
        return new DesignStudy { Alternatives = new() { alternative }, ActiveId = alternative.Id };
    }
    internal static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Json), Json);

    internal void CaptureBaseline(string name)
    {
        var baseline = Clone(Active);
        baseline.Id = Guid.NewGuid();
        baseline.Name = string.IsNullOrWhiteSpace(name) ? "Baseline" : name.Trim();
        Baseline = baseline;
    }
    internal DesignAlternative Duplicate(DesignAlternative source = null)
    {
        source ??= Active;
        var copy = Clone(source);
        copy.Id = Guid.NewGuid();
        string name = source.Name + " copy";
        for (int suffix = 2; Alternatives.Any(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); suffix++)
            name = source.Name + " copy " + suffix;
        copy.Name = name;
        Alternatives.Add(copy);
        ActiveId = copy.Id;
        return copy;
    }
    internal void Rename(string name)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name)) throw new ArgumentException("Enter an alternative name.");
        if (Alternatives.Any(item => item.Id != ActiveId && item.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("An alternative already has that name.");
        Active.Name = name;
    }
    internal void RemoveActive()
    {
        if (Alternatives.Count == 1) throw new InvalidOperationException("Keep at least one working alternative.");
        Alternatives.Remove(Active);
        ActiveId = Alternatives[0].Id;
    }
    internal int AllocateComponentId()
    {
        int maximum = Alternatives.SelectMany(item => item.Steps).Concat(Baseline?.Steps ?? new()).Select(step => step.Id).DefaultIfEmpty().Max();
        int id = Math.Max(NextComponentId, checked(maximum + 1));
        NextComponentId = checked(id + 1);
        return id;
    }
    internal static string Signature(IReadOnlyList<Step> steps)
    {
        // Diagram layout does not change a physical prediction. Everything else remains part of the fingerprint.
        var nodes = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(steps, Json)).AsArray();
        foreach (var node in nodes) { node.AsObject().Remove(nameof(Step.DiagramX)); node.AsObject().Remove(nameof(Step.DiagramY)); }
        var engines = new[] { typeof(DesignStudy).Assembly, typeof(Pachyderm_Noise_Control.Duct_Model).Assembly,
            typeof(Pachyderm_Acoustic.Utilities.AcousticalMath).Assembly, typeof(Hare.Geometry.Point).Assembly };
        string build = string.Join(":", engines.Select(assembly => assembly.ManifestModule.ModuleVersionId));
        return Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(build + nodes.ToJsonString())));
    }
    internal void RememberRooms(IReadOnlyDictionary<int, double[]> spectra)
    {
        if (spectra.Count == 0) return;
        string signature = Signature(Active.Steps);
        foreach (var pair in spectra)
            Active.RoomResults[pair.Key] = new SavedRoomSpectrum { ModelSignature = signature, Levels = (double[])pair.Value.Clone() };
    }
    internal static void ValidateSteps(List<Step> steps)
    {
        if (steps == null || steps.Any(step => step == null || step.Upstream == null || !Enum.IsDefined(step.Kind) || step.Id <= 0) ||
            steps.Select(step => step.Id).Distinct().Count() != steps.Count)
            throw new InvalidDataException("The file does not contain a valid component list.");
    }
    internal static DesignStudy Read(string text)
    {
        using var document = JsonDocument.Parse(text);
        if (document.RootElement.ValueKind == JsonValueKind.Array)
        {
            var steps = JsonSerializer.Deserialize<List<Step>>(text, Json);
            ValidateSteps(steps);
            return Create(steps);
        }
        var study = JsonSerializer.Deserialize<DesignStudy>(text, Json);
        if (study == null || study.Format != "Pachyderm.NoiseControl.Alternatives" || study.Version != 1 || study.Alternatives == null ||
            study.Alternatives.Count == 0 || study.Alternatives.Any(item => item == null || item.Id == Guid.Empty || string.IsNullOrWhiteSpace(item.Name)) ||
            study.Alternatives.Select(item => item.Id).Distinct().Count() != study.Alternatives.Count ||
            study.Alternatives.Count(item => item.Id == study.ActiveId) != 1 || study.Limits == null)
            throw new InvalidDataException("The file is not a supported alternatives project.");
        foreach (var item in study.Alternatives.Concat(study.Baseline == null ? Array.Empty<DesignAlternative>() : new[] { study.Baseline }))
        {
            ValidateSteps(item.Steps);
            item.RoomResults ??= new();
        }
        foreach (var limit in new[] { study.Limits.MaxVelocityFpm, study.Limits.MaxPathPressureInWg, study.Limits.MaxNc, study.Limits.MaxRc })
            if (limit.HasValue && (!double.IsFinite(limit.Value) || limit < 0)) throw new InvalidDataException("Comparison limits must be finite and nonnegative.");
        return study;
    }
}