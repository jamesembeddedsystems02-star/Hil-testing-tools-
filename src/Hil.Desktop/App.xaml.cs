using System.Diagnostics;
using System.IO;
using System.Windows.Threading;

namespace Hil.Desktop;

public partial class App : System.Windows.Application
{
    bool recovering;

    public App() => DispatcherUnhandledException += RecoverDispatcherException;

    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        // Opt-in deployment check. Normal startup still uses the original StartupUri.
        if (e.Args is ["--portable-startup-check", var directory])
        {
            var root = Path.GetFullPath(directory);
            Directory.CreateDirectory(root);
            Environment.SetEnvironmentVariable("GLOBALSCALAR_UI_LAYOUT_PATH", Path.Combine(root, "layout.json"));
            Environment.SetEnvironmentVariable("GLOBALSCALAR_RECORDINGS_DIRECTORY", Path.Combine(root, "recordings"));
            ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
            base.OnStartup(e);
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
                new Action(async () => await PortableStartupCheck.RunAsync(this, root)));
            return;
        }
        base.OnStartup(e);
    }

    // Explicit allowlist. Unknown exception types and wrapped exceptions are not presumed recoverable.
    public static bool CanOfferRecovery(Exception exception) =>
        exception.InnerException is null && exception.GetType() is { } t &&
        (t == typeof(ArgumentException) || t == typeof(ArgumentOutOfRangeException) ||
         t == typeof(FormatException) || t == typeof(NotSupportedException) ||
         t == typeof(IOException) || t == typeof(FileNotFoundException) ||
         t == typeof(DirectoryNotFoundException) || t == typeof(UnauthorizedAccessException) ||
         t == typeof(InvalidDataException));

    void RecoverDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (e.Handled || recovering || !CanOfferRecovery(e.Exception) || MainWindow is not MainWindow window
            || !window.IsLoaded || window.DataContext is not WorkbenchViewModel vm)
            return;
        recovering = true;
        try
        {
            Trace.TraceError("Unhandled workbench UI exception: {0}", e.Exception);
            vm.ContainUiFailure(e.Exception);
            // Mark handled only if the platform stop, evidence finalization and recovery state succeeded.
            e.Handled = true;
        }
        catch (Exception recoveryError) when (CanOfferRecovery(recoveryError))
        {
            Trace.TraceError("Unable to enter workbench recovery mode: {0}", recoveryError);
            // Leave the original exception unhandled when recovery itself cannot finish.
        }
        finally { recovering = false; }
    }
}
