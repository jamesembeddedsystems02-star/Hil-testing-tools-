using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
namespace Hil.Desktop;
public partial class MainWindow : Window
{
    readonly Dictionary<TabItem, Window> undocked = new();

    public MainWindow()
    {
        InitializeComponent();
        var vm = new WorkbenchViewModel();
        DataContext = vm;
        // A single CollectionView supplies live filtering without mutating the shared message log.
        CollectionViewSource.GetDefaultView(vm.Messages).Filter = item =>
            item is string message && (string.IsNullOrWhiteSpace(MessageSearch.Text)
            || message.Contains(MessageSearch.Text, StringComparison.OrdinalIgnoreCase));
        foreach (var tab in Workspaces.Items.OfType<TabItem>().Skip(1))
        {
            var menu = new ContextMenu();
            var open = new MenuItem { Header = "Open in separate window" };
            var item = tab;
            open.Click += (_, _) => Undock(Workspaces.Items.IndexOf(item));
            menu.Items.Add(open);
            tab.ContextMenu = menu;
        }
        Closing += (_, e) =>
        {
            e.Cancel = true; // An unsuccessful save must keep the active workbench open.
            Ui.Safe(() => e.Cancel = !vm.ConfirmProjectChange(closing: true));
            if (!e.Cancel) foreach (var w in undocked.Values.ToList()) w.Close();
        };
        Closed += (_, _) => vm.Dispose();
    }

    private void NavigateTool(object sender, ExecutedRoutedEventArgs e)
    {
        if (int.TryParse(e.Parameter?.ToString(), out int index) && Workspaces != null && index >= 0 && index < Workspaces.Items.Count)
        {
            var tab = (TabItem)Workspaces.Items[index];
            if (undocked.TryGetValue(tab, out var w)) w.Activate(); else Workspaces.SelectedIndex = index;
            e.Handled = true;
        }
    }

    private void UndockClick(object sender, RoutedEventArgs e) => Undock(Workspaces.SelectedIndex);

    /// <summary>
    /// Moves a tool into its own top-level window, as the dSPACE tools are separate applications.
    /// Closing that window docks the tool back into its tab. Returns null for Home or an already open tool.
    /// </summary>
    public Window? Undock(int index)
    {
        if (index <= 0 || index >= Workspaces.Items.Count) return null;
        var tab = (TabItem)Workspaces.Items[index];
        if (undocked.TryGetValue(tab, out var existing)) { existing.Activate(); return existing; }
        var content = (UIElement)tab.Content;
        string title = tab.Header?.ToString() ?? "Tool";
        var placeholder = new StackPanel { Margin = new Thickness(28) };
        placeholder.Children.Add(new TextBlock { Text = $"{title} is open in its own window.", FontSize = 16 });
        var back = new Button { Content = "Dock back into the workbench", Margin = new Thickness(0, 14, 0, 0), Padding = new Thickness(12, 6, 12, 6), HorizontalAlignment = HorizontalAlignment.Left };
        var show = new Button { Content = "Bring window to front", Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(12, 6, 12, 6), HorizontalAlignment = HorizontalAlignment.Left };
        placeholder.Children.Add(back);
        placeholder.Children.Add(show);
        tab.Content = placeholder;
        var window = new Window
        {
            Title = $"{title} — Global Scalar HIL Testing Setup", Width = 1300, Height = 840, MinWidth = 900, MinHeight = 600,
            DataContext = DataContext, Background = Background, Content = content, WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        back.Click += (_, _) => window.Close();
        show.Click += (_, _) => window.Activate();
        window.Closed += (_, _) => { window.Content = null; tab.Content = content; undocked.Remove(tab); };
        undocked[tab] = window;
        window.Show();
        (DataContext as WorkbenchViewModel)?.Log($"{title} opened in its own window.");
        return window;
    }

    private void FilterMessages(object sender, TextChangedEventArgs e)
    {
        if (DataContext is WorkbenchViewModel vm)
            CollectionViewSource.GetDefaultView(vm.Messages).Refresh();
    }

    private void ClearMessageFilter(object sender, RoutedEventArgs e) =>
        MessageSearch.Clear();

    private void CopySelectedMessage(object sender, RoutedEventArgs e)
    {
        if (MessageList.SelectedItem is string selected && !string.IsNullOrEmpty(selected))
            Ui.Safe(() => Clipboard.SetText(selected));
    }

    private void ExitClick(object sender, RoutedEventArgs e) => Close();
}
