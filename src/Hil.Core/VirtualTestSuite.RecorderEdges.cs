namespace Hil.Core;

public static partial class VirtualTestSuite
{
    static void AddRecorderEdgeTests(Action<string, string, Func<(bool, string)>> Test)
    {
        Test("REC-019A", "A true initial stop condition waits for a new rising edge", () =>
        {
            var bench = new Bench();
            var recorder = bench.Recorder;
            recorder.StopTrigger = new RecorderTrigger("ACC/AebActive", "==", 0);
            recorder.Start();
            bench.Run(2);
            bool stillRunning = recorder.IsRecording && recorder.StopTriggerTime is null && recorder.SampleCount == 101;
            recorder.Stop();
            return (stillRunning, "Initially true stop condition did not stop the default recording at t = 0.");
        });

        Test("REC-019B", "Rising triggers arm on the first sample and retain pre-trigger history", () =>
        {
            var (rec, _) = RecorderFixture(1, out var sample);
            rec.Trigger = new RecorderTrigger("Test/Signal", ">", 0);
            rec.PreTrigger = 0.04;
            rec.Start();
            sample(0.02, 1);
            bool initiallyArmed = rec.IsArmed && rec.TriggerTime is null;
            sample(0.04, 0);
            sample(0.06, 0);
            sample(0.08, 1);
            var captured = rec.Stop();
            return (initiallyArmed && rec.TriggerTime == 0.08 && captured.Time.SequenceEqual(new[] { 0.04, 0.06, 0.08 }),
                "Initial true baseline ignored; new rising edge at 0.08 s retains 0.04 s of history.");
        });

        Test("REC-019C", "Stop edge before start is not repeated and later falling edge stops", () =>
        {
            var (rec, setStart) = RecorderFixture(1, out var sample);
            setStart(0);
            rec.Trigger = new RecorderTrigger("Test/Start", "==", 1);
            rec.StopTrigger = new RecorderTrigger("Test/Signal", ">", 0) { Mode = RecorderTriggerMode.Falling };
            rec.Start();
            sample(0.02, 0);
            bool stopIgnoredWhileArmed = rec.IsArmed && rec.StopTriggerTime is null;
            setStart(1);
            sample(0.04, 0);
            bool startKeptRunning = rec.IsRecording && !rec.IsArmed;
            sample(0.06, 1);
            sample(0.08, 0);
            return (stopIgnoredWhileArmed && startKeptRunning && !rec.IsRecording &&
                rec.TriggerTime == 0.04 && rec.StopTriggerTime == 0.08 &&
                rec.Last?.Time.SequenceEqual(new[] { 0.04, 0.06, 0.08 }) == true,
                "A pre-start falling edge is ignored, and only a new post-start falling edge ends capture.");
        });

        Test("REC-019D", "Legacy level opt-in may fire at time zero and rearming resets baseline", () =>
        {
            var (rec, _) = RecorderFixture(1, out var sample);
            var condition = new RecorderTrigger("Test/Signal", ">", 0) { Mode = RecorderTriggerMode.Level };
            rec.Trigger = condition;
            rec.StopTrigger = condition;
            rec.Start();
            bool legacy = !rec.IsRecording && rec.TriggerTime == 0 && rec.StopTriggerTime == 0 && rec.Last?.SampleCount == 1;
            rec.Trigger = condition with { Mode = RecorderTriggerMode.Falling };
            rec.StopTrigger = null;
            rec.Start();
            bool secondArmed = rec.IsArmed;
            sample(0.02, 0);
            bool secondFired = !rec.IsArmed && rec.TriggerTime == 0.02;
            rec.Stop();
            rec.Start();
            bool thirdArmed = rec.IsArmed;
            sample(0.04, 0);
            bool didNotReuseOldState = rec.IsArmed && rec.TriggerTime is null;
            rec.Stop();
            rec.StopTrigger = condition with { Mode = (RecorderTriggerMode)99 };
            bool invalidMode = Throws<ArgumentOutOfRangeException>(() => rec.Start()) && !rec.IsRecording;
            return (legacy && secondArmed && secondFired && thirdArmed && didNotReuseOldState && invalidMode,
                "Level compatibility, falling start, fresh baseline per start, and invalid mode validation verified.");
        });

        Test("REC-019E", "Trigger edges use every 20 ms model step; raster only downsamples ordinary data", () =>
        {
            var (rec, _) = RecorderFixture(0, out var sample);
            rec.Downsample = 2;
            rec.Trigger = new RecorderTrigger("Test/Signal", ">", 0);
            rec.Start();
            sample(0.02, 1); // Short event between regular 40 ms recording samples.
            bool firedBetweenRasters = !rec.IsArmed && rec.TriggerTime == 0.02;
            sample(0.04, 0);
            sample(0.06, 1); // Rising again must not replace the original trigger.
            sample(0.08, 1);
            var completed = rec.Stop();
            return (firedBetweenRasters && rec.TriggerTime == 0.02 &&
                completed.Time.SequenceEqual(new[] { 0.02, 0.04, 0.08 }) &&
                completed.Values[0].SequenceEqual(new[] { 1.0, 0.0, 1.0 }),
                "First rising edge at t=0.02 preserved; later ordinary samples follow the 40 ms raster.");
        });
    }

    static (Recorder Recorder, Action<double> SetStart) RecorderFixture(double initialSignal, out Action<double, double> sample)
    {
        double time = 0, signal = initialSignal, start = 0;
        var vars = new VariableRegistry();
        vars.Add(new Variable("Test/Signal", "", VariableKind.Measurement, 0, 1, "", () => signal));
        vars.Add(new Variable("Test/Start", "", VariableKind.Measurement, 0, 1, "", () => start));
        var recorder = new Recorder(vars, () => time);
        recorder.Channels.Clear();
        recorder.Channels.Add("Test/Signal");
        sample = (t, state) => { time = t; signal = state; recorder.Capture(); };
        return (recorder, value => start = value);
    }
}
