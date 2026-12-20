using Hil.Core.Bus;

namespace Hil.Core;

/// <summary>Immutable comparison baseline for a loaded application. Captures
/// the editor state at build time; the hot comparison path allocates nothing
/// and does not serialize or concatenate the communication matrix.</summary>
public sealed class ApplicationConfigurationSnapshot
{
    readonly SignalChainProject chain;
    readonly VirtualCanBus bus;

    public ApplicationConfigurationSnapshot(SignalChainProject configuration, VirtualCanBus source)
    {
        chain = SignalChainProject.FromJson(configuration.ToJson());
        bus = new VirtualCanBus(source.Database, source.Mappings);
        bus.Load(source.Database, source.Mappings, source.PendingMappings.Select(p =>
            p with { Candidates = p.Candidates.ToArray() }));
        bus.ConfigureAliveCounters(source.ConfiguredAliveCounters());
        bus.ConfigureEcusUnderTest(source.ConfiguredEcusUnderTest());
    }

    public bool Matches(SignalChainProject current, VirtualCanBus currentBus)
    {
        if (chain.ApplicationName != current.ApplicationName || chain.Platform != current.Platform ||
            chain.ModelName != current.ModelName || chain.StrictCanOutputRoutes != current.StrictCanOutputRoutes ||
            chain.PowerSupply != current.PowerSupply ||
            current.InstalledBoards is null || chain.InstalledBoards.Count != current.InstalledBoards.Count ||
            chain.Devices.Count != current.Devices.Count || chain.Functions.Count != current.Functions.Count ||
            chain.Ports.Count != current.Ports.Count || chain.ObserverTasks.Count != current.ObserverTasks.Count)
            return false;
        for (int i = 0; i < chain.InstalledBoards.Count; i++) if (chain.InstalledBoards[i] != current.InstalledBoards[i]) return false;
        for (int i = 0; i < chain.Devices.Count; i++)
        {
            var a = chain.Devices[i]; var b = current.Devices[i];
            if (b is null || a.Name != b.Name || a.Pins.Count != b.Pins.Count) return false;
            for (int j = 0; j < a.Pins.Count; j++) if (a.Pins[j] != b.Pins[j]) return false;
        }
        for (int i = 0; i < chain.Functions.Count; i++)
        {
            var a = chain.Functions[i]; var b = current.Functions[i];
            if (b is null || a.Name != b.Name || a.Type != b.Type || a.Direction != b.Direction ||
                a.Resource != b.Resource || a.DevicePin != b.DevicePin || a.ModelPort != b.ModelPort ||
                a.SimulatedIo != b.SimulatedIo || a.InitialModelValue != b.InitialModelValue) return false;
        }
        for (int i = 0; i < chain.Ports.Count; i++)
        {
            var a = chain.Ports[i]; var b = current.Ports[i];
            if (b is null || a.Name != b.Name || a.Direction != b.Direction || a.DataType != b.DataType ||
                a.Unit != b.Unit || a.Variable != b.Variable) return false;
        }
        for (int i = 0; i < chain.ObserverTasks.Count; i++)
            if (chain.ObserverTasks[i] != current.ObserverTasks[i]) return false;
        return bus.ConfigurationEquals(currentBus);
    }
}
