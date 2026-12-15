using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Hil.Core;

namespace Hil.Desktop;

/// <summary>Displays the synthetic diagnostic monitor and local PDU dispatcher on the virtual bench.</summary>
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
        page.Children.Add(Ui.Label("Virtual fault memory · radar and supply monitors", 14, true));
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
        ExecuteRequest(vm.Bench.Diagnostics, pdu);
    }

    void ReadSnapshot()
    {
        if (DataContext is WorkbenchViewModel vm) Render(vm.Bench.Diagnostics);
    }

    static string Bytes(byte[] bytes) => string.Join(" ", bytes.Select(b => b.ToString("X2")));
    void ExecuteRequest(VirtualDiagnosticInspector inspector, byte[] pdu)
    {
        response.Text = Bytes(inspector.Request(pdu));
        Render(inspector);
    }

    void Render(VirtualDiagnosticInspector inspector)
    {
        var snapshot = inspector.Read();

        byte mask = activeOnly.IsChecked == true ? VirtualDiagnosticInspector.TestFailed : VirtualDiagnosticInspector.StatusAvailability;
        state.Text = FormattableString.Invariant($"Snapshot at {snapshot.Time:F2} s · {(!snapshot.Stored && snapshot.Time == 0 ? "Monitor not yet sampled" : snapshot.Active ? "Radar input invalid" : "Radar input valid")}");
        identity.Text = $"{snapshot.Identity}\nRequest:  {Bytes(snapshot.IdentityRequest())}\nResponse: {Bytes(snapshot.IdentityResponse())}";
        var states = inspector.ReadDtcStates();
        state.Text += $" · {states.Count(s => s.Active)} active / {states.Count(s => s.Stored)} confirmed";
        string[] details = states.Select(d =>
            $"{d.Code:X6} {d.Name} · Active: {(d.Active ? "yes" : "no")} · Confirmed: {(d.Stored ? "yes" : "no")} · First failure: {(d.FirstFailure is double t ? FormattableString.Invariant($"{t:F2} s") : "not observed")}").ToArray();
        byte[] pdu = VirtualDiagnosticSnapshot.RadarRequest(mask);
        dtcs.Text = $"Stored since reset: {(states.Any(s=>s.Stored) ? "yes" : "no")}\n"
            + string.Join("\n", details)
            + $"\nRequest:  {Bytes(pdu)}\nResponse: {Bytes(inspector.Request(pdu))}";
    }

    public IEnumerable<string> RunSelfCheck()
    {
        var fixture = new Bench { RadarSensorOk = false };
        fixture.Step();
        Render(fixture.Diagnostics);
        if (!identity.Text.Contains("62 F1 89 47 53", StringComparison.Ordinal) ||
            !dtcs.Text.Contains("59 02 09 12 34 56 09", StringComparison.Ordinal)
            || !state.Text.Contains("Radar input invalid", StringComparison.Ordinal))
            throw new InvalidOperationException("Diagnostic workspace failed to render a genuine virtual radar fault.");
        fixture.RadarSensorOk = true;
        fixture.Step();
        activeOnly.IsChecked = true;
        Render(fixture.Diagnostics);
        if (!dtcs.Text.EndsWith("Response: 59 02 09", StringComparison.Ordinal)
            || !dtcs.Text.Contains("Stored since reset: yes", StringComparison.Ordinal))
            throw new InvalidOperationException("Diagnostic workspace did not filter the recovered fault correctly.");
        activeOnly.IsChecked = false;
        fixture.Variables.Write("Vehicle/Input/SupplyVoltage", 7);
        fixture.Run(.1);
        if (!fixture.Diagnostics.Request([0x19,2,1]).SequenceEqual(new byte[] {0x59,2,9,0x12,0x34,0x57,9}))
            throw new InvalidOperationException("Local voltage DTC request failed.");
        foreach (byte mask in new byte[] {9,1})
        {
            activeOnly.IsChecked = mask == 1;
            ExecuteRequest(fixture.Diagnostics,[0x19,2,mask]);
            if (!dtcs.Text.EndsWith("Response: " + response.Text, StringComparison.Ordinal) ||
                !dtcs.Text.Contains("123457 Supply undervoltage · Active: yes · Confirmed: yes", StringComparison.Ordinal) ||
                !dtcs.Text.Contains("123458 Supply overvoltage", StringComparison.Ordinal))
                throw new InvalidOperationException("DIA-PANE-004: DTC pane and request console disagree.");
        }
        ExecuteRequest(fixture.Diagnostics,[0x14,0xFF,0xFF,0xFF]);
        if (response.Text != "54" || !dtcs.Text.EndsWith("Response: 59 02 09", StringComparison.Ordinal) ||
            !dtcs.Text.Contains("Stored since reset: no", StringComparison.Ordinal))
            throw new InvalidOperationException("DIA-PANE-004: clear did not refresh the fault memory.");
        activeOnly.IsChecked = false;
        ReadSnapshot();
        yield return "DIA-PANE-004: radar/supply DTC pane matches console for masks 09 and 01; clear refresh verified.";
    }
}
