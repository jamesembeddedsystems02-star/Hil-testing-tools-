using System.Windows;
namespace Hil.Desktop;
public partial class MainWindow : Window
{
    public MainWindow() { InitializeComponent(); var vm=new WorkbenchViewModel(); DataContext=vm; Closed+=(_,_)=>vm.Dispose(); }
}
