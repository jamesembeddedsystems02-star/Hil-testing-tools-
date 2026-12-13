using System.Windows;
using System.Windows.Input;
namespace Hil.Desktop;
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        var vm = new WorkbenchViewModel();
        DataContext = vm;
        Closed += (_, _) => vm.Dispose();
    }

    private void NavigateTool(object sender, ExecutedRoutedEventArgs e)
    {
        if (int.TryParse(e.Parameter?.ToString(), out int index) && Workspaces != null && index >= 0 && index < Workspaces.Items.Count)
        { Workspaces.SelectedIndex = index; e.Handled = true; }
    }

    private void ExitClick(object sender, RoutedEventArgs e) => Close();
}
