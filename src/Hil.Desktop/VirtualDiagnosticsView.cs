using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Hil.Core;

namespace Hil.Desktop;

/// <summary>Reads the current offline bench snapshot and displays only fixed illustrative diagnostic PDUs.</summary>
public sealed class VirtualDiagnosticsView : UserControl, ISelfCheck
{
    readonly TextBlock state = Ui.Label("", 14, true);
    readonly TextBox identity = ReadOnlyBox(), dtcs = ReadOnlyBox();
    readonly TextBox request = new() { Text = "19 02 09", FontFamily = Ui.Mono }, response = ReadOnlyBox();
    readonly CheckBox activeOnly = new() { Content = "Filter active faults only (status mask 01)", Margin = new Thickness(4) };

    static TextBox ReadOnlyBox() => new()
    {
        IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
        FontFamily = new FontFamily("Consolas"), Padding = new Thickness(12)
    };

    public VirtualDiagnosticsView()
    {
        var page = new StackPanel { Margin = new Thickness(22), MaxWidth = 1050, HorizontalAlignment = HorizontalAlignment.Left };
        page.Children.Add(Ui.Label("Virtual ECU diagnostic inspector", 22, true));
        page.Children.Add(Ui.Label("Synthetic ECU monitor and local UDS PDU subset. No CAN/ISO-TP connection or real ECU.", 12));
        page.Children.Add(Ui.Small("Read snapshot", ReadSnapshot));
        page.Children.Add(state);
        page.Children.Add(Ui.Label("ECU software identity · DID F189", 14, true));
        page.Children.Add(identity);
        page.Children.Add(Ui.Label("Radar input diagnostic · training DTC 123456", 14, true));
        page.Children.Add(activeOnly);
        page.Children.Add(dtcs);
        page.Children.Add(Ui.Label("One invalid evaluated ACC radar input sets active (01) and stored (08). A valid sample clears active; stored remains until the virtual bench is reset or a scenario is downloaded. This is a training rule, not an OEM debounce or diagnostic stack.", 12));
        page.Children.Add(Ui.Label("Local diagnostic request console", 16, true));
        page.Children.Add(new TextBlock { Text = "22 F1 89: software identity; 22 F2 00: supply voltage (0.01 V/bit); 19 02 09: stored/active DTCs; 14 FF FF FF: clear virtual DTC memory. Voltage monitor: <9 V / >16 V for five 20 ms samples; synthetic identifiers 123457/123458. Faults requalify if still present.", TextWrapping = TextWrapping.Wrap });
        page.Children.Add(Ui.Form(("Request hex bytes", request)));
        page.Children.Add(Ui.Small("Send local request", SendRequest));
        page.Children.Add(response);
        activeOnly.Checked += (_, _) => ReadSnapshot();
        activeOnly.Unchecked += (_, _) => ReadSnapshot();
        Loaded += (_, _) => ReadSnapshot();
        Content = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    void SendRequest()
    {
        if (DataContext is not WorkbenchViewModel vm) return;
        vm.RequireNoLiveAutomation();
        var parts = request.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 1 or > 64 || parts.Any(p => p.Length != 2)) throw new ArgumentException("Enter 1–64 two-digit hexadecimal bytes separated by spaces.");
        byte[] pdu = parts.Select(p => byte.Parse(p, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        response.Text = string.Join(" ", vm.Bench.Diagnostics.Request(pdu).Select(b => b.ToString("X2")));
        ReadSnapshot();
    }

    void ReadSnapshot()
    {
        if (DataContext is WorkbenchViewModel vm) Render(vm.Bench.Diagnostics.Read());
    }

    void Render(VirtualDiagnosticSnapshot snapshot)
    {
        static string Bytes(byte[] bytes) => string.Join(" ", bytes.Select(b => b.ToString("X2")));
        byte mask = activeOnly.IsChecked == true ? VirtualDiagnosticInspector.TestFailed : VirtualDiagnosticInspector.StatusAvailability;
        state.Text = FormattableString.Invariant($"Snapshot at {snapshot.Time:F2} s · {(!snapshot.Stored && snapshot.Time == 0 ? "Monitor not yet sampled" : snapshot.Active ? "Radar input invalid" : "Radar input valid")}");
        identity.Text = $"{snapshot.Identity}\nRequest:  {Bytes(snapshot.IdentityRequest())}\nResponse: {Bytes(snapshot.IdentityResponse())}";
        var first = snapshot.FirstFailure is { } t ? FormattableString.Invariant($"{t:F2} s") : "not observed";
        dtcs.Text = $"Stored since reset: {(snapshot.Stored ? "yes" : "no")} · First failure: {first}\n"
            + $"Request:  {Bytes(VirtualDiagnosticSnapshot.RadarRequest(mask))}\nResponse: {Bytes(snapshot.RadarResponse(mask))}";
    }

    public IEnumerable<string> RunSelfCheck()
    {
        var fixture = new Bench { RadarSensorOk = false };
        fixture.Step();
        Render(fixture.Diagnostics.Read());
        if (!identity.Text.Contains("62 F1 89 47 53", StringComparison.Ordinal) ||
            !dtcs.Text.Contains("59 02 09 12 34 56 09", StringComparison.Ordinal)
            || !state.Text.Contains("Radar input invalid", StringComparison.Ordinal))
            throw new InvalidOperationException("Diagnostic workspace failed to render a genuine virtual radar fault.");
        fixture.RadarSensorOk = true;
        fixture.Step();
        activeOnly.IsChecked = true;
        Render(fixture.Diagnostics.Read());
        if (!dtcs.Text.EndsWith("Response: 59 02 09", StringComparison.Ordinal)
            || !dtcs.Text.Contains("Stored since reset: yes", StringComparison.Ordinal))
            throw new InvalidOperationException("Diagnostic workspace did not filter the recovered fault correctly.");
        activeOnly.IsChecked = false;
        fixture.Variables.Write("Vehicle/Input/SupplyVoltage", 7);
        fixture.Run(.1);
        if (!fixture.Diagnostics.Request([0x19,2,1]).SequenceEqual(new byte[] {0x59,2,9,0x12,0x34,0x57,9}))
            throw new InvalidOperationException("Local voltage DTC request failed.");
        ReadSnapshot();
        yield return "Virtual diagnostics returned fixed identity and radar status; recovered fault retained but excluded by active-only filter.";
    }
}
