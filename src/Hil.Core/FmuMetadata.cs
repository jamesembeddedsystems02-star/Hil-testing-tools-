using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace Hil.Core;

public sealed record FmuPort(string Name, string Causality, string Type, uint ValueReference, string Unit);
public sealed record FmuMetadata(string FmiVersion, string ModelName, string Interfaces, IReadOnlyList<FmuPort> Ports);

/// <summary>Reads only root modelDescription.xml from a bounded FMU ZIP. No entry is extracted or executed.</summary>
public static class FmuMetadataReader
{
    public const int MaxArchiveBytes = 64 * 1024 * 1024;
    public const int MaxXmlBytes = 2 * 1024 * 1024;

    public static FmuMetadata Read(Stream stream)
    {
        if (!stream.CanRead || !stream.CanSeek || stream.Position != 0 || stream.Length is <= 0 or > MaxArchiveBytes)
            throw new InvalidDataException("FMU must be a seekable ZIP up to 64 MiB, read from the beginning.");
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count > 2048) throw new InvalidDataException("FMU ZIP has too many entries.");
        var matches = archive.Entries.Where(e => e.FullName.Equals("modelDescription.xml", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length != 1 || matches[0].FullName != "modelDescription.xml")
            throw new InvalidDataException("FMU needs exactly one root modelDescription.xml entry.");
        var entry = matches[0];
        if (entry.Length is <= 0 or > MaxXmlBytes || entry.CompressedLength is <= 0 or > MaxXmlBytes)
            throw new InvalidDataException("FMU modelDescription.xml exceeds the 2 MiB inspection limit or is empty.");

        // Enforce the decompressed limit on actual bytes, not only ZIP central-directory claims.
        using var entryStream = entry.Open();
        using var xmlBytes = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = entryStream.Read(buffer, 0, buffer.Length)) != 0)
        {
            if (xmlBytes.Length + read > MaxXmlBytes) throw new InvalidDataException("FMU metadata expands past the 2 MiB inspection limit.");
            xmlBytes.Write(buffer, 0, read);
        }
        if (xmlBytes.Length != entry.Length) throw new InvalidDataException("FMU metadata length does not match its ZIP entry.");
        xmlBytes.Position = 0;
        using var settingsReader = XmlReader.Create(xmlBytes, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxXmlBytes
        });
        // Limit nesting before materializing the XML document; deeply nested untrusted XML is not useful metadata.
        while (settingsReader.Read())
            if (settingsReader.Depth > 32) throw new InvalidDataException("FMU metadata XML nesting exceeds 32 levels.");
        xmlBytes.Position = 0;
        using var reader = XmlReader.Create(xmlBytes, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxXmlBytes
        });
        var root = XDocument.Load(reader).Root;
        if (root?.Name != "fmiModelDescription") throw new InvalidDataException("Expected fmiModelDescription as the document root.");
        var version = Required(root, "fmiVersion");
        if (version is not ("2.0" or "3.0")) throw new InvalidDataException($"Unsupported FMI version '{version}'; expected 2.0 or 3.0.");
        var model = Required(root, "modelName");
        var declarations = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var declaration in root.Element("TypeDefinitions")?.Elements() ?? [])
        {
            var name = Required(declaration, "name");
            var unitOwner = version == "2.0" ? declaration.Elements().FirstOrDefault() : declaration;
            if (!declarations.TryAdd(name, (string?)unitOwner?.Attribute("unit") ?? ""))
                throw new InvalidDataException("Duplicate FMI type declaration.");
        }
        var interfaces = root.Elements().Select(e => e.Name.ToString())
            .Where(n => n is "ModelExchange" or "CoSimulation" or "ScheduledExecution").Distinct();
        var variables = root.Element("ModelVariables") ?? throw new InvalidDataException("FMU metadata is missing ModelVariables.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        var ports = new List<FmuPort>();
        foreach (var node in variables.Elements())
        {
            var direction = (string?)node.Attribute("causality");
            if (direction is not ("input" or "output")) continue;
            if (ports.Count >= 4096) throw new InvalidDataException("FMU metadata exceeds 4096 I/O ports.");
            var name = Required(node, "name");
            if (!names.Add(name)) throw new InvalidDataException("FMU metadata has duplicate I/O port names.");
            if (!uint.TryParse(Required(node, "valueReference"), NumberStyles.None, CultureInfo.InvariantCulture, out var reference))
                throw new InvalidDataException("FMU I/O valueReference must be a 32-bit unsigned integer.");
            var typeNode = version == "2.0" && node.Name == "ScalarVariable" ? node.Elements().FirstOrDefault() : version == "3.0" ? node : null;
            var type = typeNode?.Name.ToString();
            if (!(version == "2.0" ? type is "Real" or "Integer" or "Boolean" or "String" or "Enumeration" :
                type is "Float32" or "Float64" or "Int8" or "UInt8" or "Int16" or "UInt16" or "Int32" or "UInt32" or "Int64" or "UInt64" or "Boolean" or "String" or "Binary" or "Enumeration" or "Clock"))
                throw new InvalidDataException("FMU I/O port has an unsupported or missing FMI value type.");
            var declaredType = (string?)typeNode!.Attribute("declaredType");
            var unit = (string?)typeNode.Attribute("unit") ?? (declaredType is not null && declarations.TryGetValue(declaredType, out string? inherited) ? inherited : "");
            ports.Add(new(name, direction, type!, reference, unit));
        }
        return new(version, model, string.Join(", ", interfaces), ports.AsReadOnly());
    }

    static string Required(XElement node, XName attribute) => (string?)node.Attribute(attribute) is { } value &&
        !string.IsNullOrWhiteSpace(value) && value.Length <= 1024 ? value :
        throw new InvalidDataException($"Missing or invalid FMI {attribute} attribute.");
}
