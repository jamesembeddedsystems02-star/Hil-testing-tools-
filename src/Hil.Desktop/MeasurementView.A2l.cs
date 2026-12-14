using System.Windows;
using Hil.Core;
using Microsoft.Win32;

namespace Hil.Desktop;

public sealed partial class MeasurementView
{
    void ExportVirtualA2l()
    {
        if (vm is null) return;
        var prompt = new SaveFileDialog
        {
            Title = "Export virtual variable descriptions (no ECU addresses)",
            Filter = "ASAM ASAP2 (*.a2l)|*.a2l",
            DefaultExt = ".a2l", AddExtension = true, FileName = "virtual-bench.a2l"
        };
        if (prompt.ShowDialog(Window.GetWindow(this)) != true) return;
        VirtualA2l.Write(prompt.FileName, vm.Bench.Variables);
        vm.Log($"Virtual A2L metadata exported (no ECU addresses): {prompt.FileName}");
    }
}
