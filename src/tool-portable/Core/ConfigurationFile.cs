using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Serialization;
using BBSFW.Model;

namespace BBSFW.Portable;

// Retains the Windows XML schema, with an optional display-unit element. The
// Windows serializer ignores this extra element; its own files omit it.
public static class ConfigurationFile
{
    private const string Namespace = "https://github.com/danielnilsson9/bbs-fw";
    private static readonly XmlSerializer Serializer = CreateSerializer();

    private static XmlSerializer CreateSerializer()
    {
        var overrides = new XmlAttributeOverrides();
        overrides.Add(typeof(Configuration), nameof(Configuration.UseFreedomUnits), new XmlAttributes { XmlIgnore = false });
        return new XmlSerializer(typeof(Configuration), overrides);
    }

    public static Configuration Load(string path, bool currentDisplayUnits)
    {
        using var reader = XmlReader.Create(path, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1024 * 1024
        });
        var document = XDocument.Load(reader);
        using var content = document.CreateReader();
        var result = (Configuration)Serializer.Deserialize(content);
        // Old Windows files do not specify units. Do not silently switch a
        // connected imperial controller (or the editor's current selection).
        if (document.Root?.Element(XName.Get(nameof(Configuration.UseFreedomUnits), Namespace)) == null)
            result.UseFreedomUnits = currentDisplayUnits;
        ConfigurationRules.ValidateStructure(result);
        return result;
    }

    public static void Save(string path, Configuration config)
    {
        ConfigurationRules.ValidateStructure(config);
        using var writer = XmlWriter.Create(path, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true });
        Serializer.Serialize(writer, config);
    }
}
