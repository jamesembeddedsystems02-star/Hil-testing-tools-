using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Hil.Core;

namespace Hil.Desktop;

/// <summary>Modal edit lock with a background worker, throttled UI progress and cooperative cancellation.</summary>
internal sealed class OfflineBatchDialog : Window
{
    readonly TextBlock status = new() { Text = "Preparing isolated virtual platform…", Margin = new Thickness(12), TextWrapping = TextWrapping.Wrap };
    readonly Button abort = new() { Content = "Abort", Margin = new Thickness(12), Padding = new Thickness(18, 6, 18, 6), HorizontalAlignment = HorizontalAlignment.Right };
    readonly int total;
    public OfflineBatchDialog(Window? owner, int total)
    {
        this.total = total;
        if (owner is not null) Owner = owner;
        Title = "Offline test execution";
        Width = 430; Height = 160; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        var pane = new DockPanel();
        DockPanel.SetDock(abort, Dock.Bottom); pane.Children.Add(abort); pane.Children.Add(status);
        Content = pane;
    }

    internal IReadOnlyList<SequenceResult> Execute(
        Func<CancellationToken, Action<int, string, double>, IReadOnlyList<SequenceResult>> run, bool abortFixture)
    {
        using var cancellation = new CancellationTokenSource();
        string progress = status.Text;
        bool finished = false;
        Exception? failure = null;
        IReadOnlyList<SequenceResult> output = Array.Empty<SequenceResult>();
        void Cancel()
        {
            cancellation.Cancel();
            abort.IsEnabled = false;
            status.Text = "Aborting at next virtual step…";
        }
        abort.Click += (_, _) => Cancel();
        Closing += (_, e) => { if (!finished) { e.Cancel = true; Cancel(); } };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) => { if (!cancellation.IsCancellationRequested) status.Text = Volatile.Read(ref progress); };
        Loaded += async (_, _) =>
        {
            timer.Start();
            try
            {
                // The fixture sends the same click as the real operator after the modal dispatcher starts.
                if (abortFixture)
                    _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => abort.RaiseEvent(new RoutedEventArgs(Button.ClickEvent))));
                output = await Task.Run(() => run(cancellation.Token, (index, name, time) =>
                    Volatile.Write(ref progress, $"Sequence {index + 1}/{total}: {name}\nVirtual time {time:F2} s")));
            }
            catch (Exception ex) { failure = ex; }
            finally { timer.Stop(); finished = true; Close(); }
        };
        ShowDialog();
        if (failure is not null) throw new InvalidOperationException("Offline execution failed.", failure);
        return output;
    }
}
