using Hil.Core.Bus;

namespace Hil.Core;

public static partial class VirtualTestSuite
{
    static void AddLdfPreviewTests(Action<string, string, Func<(bool, string)>> test)
    {
        test("LIN-001", "Parse LIN frames, signal defaults and ordered schedule", () =>
        {
            var f = LdfPreview.Parse("/* example */\n" + LdfPreview.Example);
            var slots = f.Schedules.Single().Slots;
            return (f.SpeedKbps == 19.2m && f.Master == "Tester" && f.Slaves.SequenceEqual(["DemoLamp"]) &&
                f.Signals.Last().Initial == 16 && f.Frames.First().Id == 18 &&
                slots.SequenceEqual([new("LampRequest", 10), new("LampReply", 15)]), "Two 1-byte frames; 25 ms nominal cycle");
        });

        test("LIN-002", "Reject invalid LIN references, timing and payloads", () =>
        {
            foreach (var mutation in new (string From, string To)[]
            {
                ("0x13", "0x12"), ("0x13", "0x3C"), ("LampStatus, 0;", "LampStatus, 1;"),
                ("LampCommand, 0;", "LampStatus, 0;"), ("LampStatus, 0;", "LampStatus, 0; LampStatus, 0;"),
                ("8, 0x10", "3, 0x10"), ("Tester, DemoLamp;", "Tester, Unknown;"),
                ("LampReply delay", "Missing delay"), ("delay 15", "delay 14"), ("delay 15", "delay 0"),
                ("\"2.1\"", "\"3.0\""), ("Schedule_tables", "Event_triggered_frames")
            })
            {
                try { LdfPreview.Parse(LdfPreview.Example.Replace(mutation.From, mutation.To)); }
                catch (FormatException e) when (e.Message.Contains("line")) { continue; }
                return (false, $"Accepted: {mutation.To}");
            }
            return (true, "12 rejected invalid/unsupported variants with line diagnostics");
        });
    }
}
