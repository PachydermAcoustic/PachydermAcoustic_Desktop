using System.Text.Json;
using System.Xml.Linq;

namespace Pachyderm.Desktop.Noise;

internal static class GrasshopperExport
{
    internal static void Save(string path, IReadOnlyList<Step> ordered)
    {
        // Preserve the document and parameter structure written by Grasshopper 1.
        using var resource = typeof(GrasshopperExport).Assembly.GetManifestResourceStream("GrasshopperWorksheet.ghx")
            ?? throw new InvalidOperationException("The Grasshopper worksheet template is missing.");
        var archive = XDocument.Load(resource);
        var definition = Chunk(archive.Root, "Definition");
        var header = Chunk(definition, "DocumentHeader");
        var properties = Chunk(definition, "DefinitionProperties");
        var container = Chunk(Chunk(Chunk(definition, "DefinitionObjects"), "Object"), "Container");
        var itemList = container.Element("items");

        SetItem(header, "DocumentID", Guid.NewGuid());
        SetItem(properties, "Date", DateTime.UtcNow.Ticks);
        SetItem(properties, "Name", System.IO.Path.GetFileName(path));
        SetItem(properties, "Description", "Pachyderm Noise Control worksheet for Grasshopper 1.");
        foreach (var item in container.Descendants("item").Where(item => (string)item.Attribute("name") == "InstanceGuid"))
            item.Value = Guid.NewGuid().ToString();

        itemList.Add(new XElement("item", new XAttribute("name", "Worksheet"),
            new XAttribute("type_name", "gh_string"), new XAttribute("type_code", "10"),
            JsonSerializer.Serialize(ordered)));
        itemList.SetAttributeValue("count", itemList.Elements("item").Count());
        archive.Save(path);
    }

    private static XElement Chunk(XElement parent, string name) =>
        parent.Element("chunks").Elements("chunk").Single(chunk => (string)chunk.Attribute("name") == name);

    private static void SetItem(XElement parent, string name, object value) =>
        parent.Element("items").Elements("item").Single(item => (string)item.Attribute("name") == name).SetValue(value);
}
