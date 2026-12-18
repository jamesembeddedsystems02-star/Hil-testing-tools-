using System.IO;
using System.Text.Json;
using System.Windows.Controls;
using Hil.Core;

namespace Hil.Desktop;

/// <summary>Runs only when the packaged executable is explicitly asked for deployment evidence.</summary>
internal static class PortableStartupCheck
{
    internal static async Task RunAsync(App app, string root)
    {
        var evidence = new List<string>();
        string? error = null;
        try
        {
            Require(app.MainWindow is MainWindow { IsLoaded: true, IsVisible: true }, "StartupUri loaded the visible workbench");
            var window = (MainWindow)app.MainWindow!;
            var vm = (WorkbenchViewModel)window.DataContext;
            var tabs = (TabControl)window.FindName("Workspaces");
            Require(tabs.Items.Count == 8, "Eight workspaces present");
            for (int i = 0; i < tabs.Items.Count; i++)
            {
                tabs.SelectedIndex = i;
                await Task.Delay(150);
                var tab = (TabItem)tabs.Items[i];
                Require(tab.IsSelected && tab.Content is System.Windows.FrameworkElement { IsLoaded: true, IsVisible: true },
                    $"Workspace loaded: {tab.Header}");
            }
            // Create a new exercise in an isolated directory, using the same project APIs as the UI dialog.
            vm.ApplyProject(new HilProject { Name = "Portable learner exercise" }, null);
            vm.Start.Execute(null);
            Require(!vm.IsRunning && !vm.IsApplicationCurrent, "Unbuilt execution rejected");
            var build = vm.BuildAndLoadApplication(vm.Project.Configuration);
            Require(build.Success && vm.IsApplicationCurrent, "Default configuration built and loaded");
            vm.Start.Execute(null);
            await Task.Delay(1000);
            vm.Stop.Execute(null);
            Require(!vm.IsRunning && vm.VirtualTime > 0 && !vm.RequiresUiRecovery, "Virtual time advanced and platform stopped");
            var path = Path.Combine(root, "Learner exercise.gshil");
            vm.SaveProjectTo(path);
            var saved = HilProject.FromJson(File.ReadAllText(path));
            vm.ApplyProject(saved, path);
            Require(vm.Project.Name == "Portable learner exercise" && vm.ProjectPath == path &&
                vm.Project.Sequences.Count > 0 && !vm.IsApplicationCurrent, "Project reopened with sequences and build invalidated");
            vm.SaveProjectTo(path);
            Require(!vm.HasUnsavedProjectChanges, "Roundtrip saved; no unsaved changes");
            window.Close();
            await Task.Delay(100);
            Require(!window.IsVisible && !app.Windows.OfType<MainWindow>().Any(), "Workbench closed normally");
        }
        catch (Exception ex)
        {
            error = ex.ToString();
        }
        try
        {
            File.WriteAllText(Path.Combine(root, "startup-evidence.json"), JsonSerializer.Serialize(new
            {
                verdict = error is null ? "PASS" : "FAIL",
                executable = Environment.ProcessPath,
                checks = evidence,
                error
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            app.Shutdown(2);
            return;
        }
        app.Shutdown(error is null ? 0 : 1);

        void Require(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
            evidence.Add(description);
        }
    }
}
