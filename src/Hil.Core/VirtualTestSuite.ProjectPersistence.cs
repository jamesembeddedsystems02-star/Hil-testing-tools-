namespace Hil.Core;

public static partial class VirtualTestSuite
{
    static void AddProjectPersistenceTests(Action<string, string, Func<(bool, string)>> test)
    {
        test("PRJ-005", "Only native project JSON opens as a HIL project", () =>
        {
            const string scenarioJson = """{"Name":"Scenario only","LeadProfile":[]}""";
            bool unrelated = Throws<InvalidDataException>(() => HilProject.FromJson(scenarioJson));
            bool tooLittle = Throws<InvalidDataException>(() => HilProject.FromJson("""{"Version":1}"""));
            bool wrongVersion = Throws<InvalidDataException>(() => HilProject.FromJson(new HilProject { Version = 2 }.ToJson()));
            var native = new HilProject { Name = "Native project" };
            bool roundTrip = HilProject.FromJson(native.ToJson()).Name == native.Name;
            return (unrelated && tooLittle && wrongVersion && roundTrip,
                "Scenario, incomplete, and unsupported files rejected; native JSON retained.");
        });
        test("PRJ-006", "Snapshot detects live bus edits without mutating project", () =>
        {
            var project = new HilProject();
            var bench = new Bench();
            project.ApplyTo(bench);
            var baseline = project.CaptureLiveState(bench).ToJson();
            bench.Bus.Enabled = false;
            var changed = project.CaptureLiveState(bench);
            bench.Bus.Enabled = true;
            var restored = project.CaptureLiveState(bench).ToJson();
            return (!changed.RestbusEnabled && project.RestbusEnabled && baseline != changed.ToJson()
                && baseline == restored, "Live edit changes snapshot; restoring edit clears difference.");
        });
        test("PRJ-003", "Project save creates, replaces and reopens a project", () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), $"gshil-test-{Guid.NewGuid():N}");
            try
            {
                var path = Path.Combine(directory, "project.gshil");
                var project = new HilProject { Name = "Initial project" };
                project.SaveAtomic(path);
                var initial = HilProject.FromJson(File.ReadAllText(path));

                project.Name = "Updated project";
                project.RestbusEnabled = false;
                project.SaveAtomic(path);
                var reopened = HilProject.FromJson(File.ReadAllText(path));
                var untouched = reopened.DbcText == initial.DbcText && reopened.Sequences.Count == initial.Sequences.Count;

                bool noTemporaryFiles = !Directory.EnumerateFiles(directory, "*.tmp").Any();
                bool passed = initial.Name == "Initial project" && reopened.Name == "Updated project"
                    && !reopened.RestbusEnabled && untouched && noTemporaryFiles;
                return (passed, "First write and replacement reopen, with no temporary file remaining.");
            }
            finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
        });
        test("PRJ-004", "Failed project publish cleans up its temporary file", () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), $"gshil-test-{Guid.NewGuid():N}");
            try
            {
                var blockedPath = Path.Combine(directory, "project.gshil");
                Directory.CreateDirectory(blockedPath);
                var sentinel = Path.Combine(blockedPath, "unchanged");
                File.WriteAllText(sentinel, "preserve me");
                bool rejected = false;
                try { new HilProject().SaveAtomic(blockedPath); }
                catch (IOException) { rejected = true; }
                catch (UnauthorizedAccessException) { rejected = true; }

                bool noTemporaryFiles = !Directory.EnumerateFiles(directory, "*.tmp").Any();
                bool preserved = File.ReadAllText(sentinel) == "preserve me";
                return (rejected && preserved && noTemporaryFiles, "Blocked publish preserves destination and removes its temporary file.");
            }
            finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
        });
    }
}
