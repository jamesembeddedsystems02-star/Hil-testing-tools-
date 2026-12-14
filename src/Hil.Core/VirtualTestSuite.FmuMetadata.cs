using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Hil.Core;

public static partial class VirtualTestSuite
{
    static void AddFmuMetadataTests(Action<string, string, Func<(bool, string)>> test)
    {
        test("FMI-META-001", "Inspect typed FMI 2/3 I/O metadata without loading binaries", () =>
        {
            using var fmi2 = Zip(("modelDescription.xml", """
                <fmiModelDescription fmiVersion="2.0" modelName="Lead">
                <CoSimulation modelIdentifier="Fixture"/>
                <TypeDefinitions><SimpleType name="Velocity"><Real unit="m/s"/></SimpleType></TypeDefinitions>
                <ModelVariables>
                <ScalarVariable name="speed" valueReference="7" causality="input"><Real declaredType="Velocity"/></ScalarVariable>
                <ScalarVariable name="enabled" valueReference="8" causality="output"><Boolean/></ScalarVariable>
                </ModelVariables></fmiModelDescription>
                """), ("binaries/win64/Fixture.dll", "this is not a binary and must never be loaded"));
            using var fmi3 = Zip(("modelDescription.xml", """
                <fmiModelDescription fmiVersion="3.0" modelName="Lead3"><ModelExchange modelIdentifier="Fixture"/>
                <ModelVariables><Float64 name="gap" causality="output" valueReference="4294967295" unit="m"/>
                <UInt8 name="private" causality="local" valueReference="4"/></ModelVariables></fmiModelDescription>
                """));
            var a = FmuMetadataReader.Read(fmi2);
            var b = FmuMetadataReader.Read(fmi3);
            return (a.Ports.SequenceEqual(new FmuPort[] { new("speed", "input", "Real", 7, "m/s"), new("enabled", "output", "Boolean", 8, "") })
                && b.Ports.SequenceEqual(new FmuPort[] { new("gap", "output", "Float64", uint.MaxValue, "m") })
                && a.Interfaces == "CoSimulation" && b.Interfaces == "ModelExchange", "Named I/O, type, unit inheritance and UInt32 references verified.");
        });
        test("FMI-META-002", "Reject unsafe or ambiguous FMU metadata", () =>
        {
            bool Reject(params (string Name, string Body)[] entries)
            {
                using var archive = Zip(entries);
                try { _ = FmuMetadataReader.Read(archive); return false; }
                catch (Exception ex) when (ex is InvalidDataException or XmlException) { return true; }
            }
            return (Reject(("modelDescription.xml", "<!DOCTYPE x [<!ENTITY ext SYSTEM 'file:///missing'>]><x>&ext;</x>"))
                && Reject(("nested/modelDescription.xml", "<x/>"))
                && Reject(("modelDescription.xml", "<x/>"), ("MODELDESCRIPTION.XML", "<x/>"))
                && Reject(("modelDescription.xml", new string(' ', FmuMetadataReader.MaxXmlBytes + 1)))
                && Reject(("modelDescription.xml", "<fmiModelDescription fmiVersion='4.0' modelName='Unknown'/>")),
                "DTD, nested-only path, duplicate metadata, inflation limit and unsupported version rejected.");
        });
    }

    static MemoryStream Zip(params (string Name, string Body)[] entries)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, body) in entries)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false));
                writer.Write(body);
            }
        stream.Position = 0;
        return stream;
    }
}
