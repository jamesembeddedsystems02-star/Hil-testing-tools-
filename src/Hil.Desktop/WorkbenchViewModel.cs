using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using System.Windows.Threading;
using Hil.Core;
namespace Hil.Desktop;
public sealed class WorkbenchViewModel : INotifyPropertyChanged, IDisposable
{
    readonly Simulation sim=new(); readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(100)};
    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<string> Samples {get;}=new();
    public double EgoKph=>sim.Current.EgoSpeed*3.6; public double Gap=>sim.Current.Gap; public double Accel=>sim.Current.Accel; public string Mode=>sim.Current.Mode;
    public double LeadKph {get=>sim.LeadSpeed*3.6;set{sim.LeadSpeed=value/3.6;Notify(nameof(LeadKph));}}
    public bool RadarValid {get=>sim.RadarValid;set{sim.RadarValid=value;Notify(nameof(RadarValid));}}
    public string TestResult {get;private set;}="Not run";
    public ObservableCollection<TestResult> Results {get;}=new();
    public ICommand Start {get;} public ICommand Stop {get;} public ICommand Reset {get;} public ICommand Test {get;}
    public WorkbenchViewModel(){Start=new ActionCommand(()=>timer.Start());Stop=new ActionCommand(()=>timer.Stop());Reset=new ActionCommand(()=>{timer.Stop();sim.Reset();Samples.Clear();Refresh();Notify(nameof(LeadKph));Notify(nameof(RadarValid));});Test=new ActionCommand(()=>{Results.Clear();foreach(var result in VirtualTestSuite.Run())Results.Add(result);TestResult=$"{Results.Count(r=>r.Passed)}/{Results.Count} passed (virtual model only)";Notify(nameof(TestResult));});timer.Tick+=(_,_)=>{for(int i=0;i<5;i++)sim.Step();var s=sim.Current;Samples.Insert(0,$"{s.Time,7:F2}s | {s.EgoSpeed*3.6,6:F1} km/h | {s.Gap,6:F1} m | {s.Mode}");if(Samples.Count>100)Samples.RemoveAt(100);Refresh();};}
    void Notify(string name)=>PropertyChanged?.Invoke(this,new(name)); void Refresh(){foreach(var n in new[]{nameof(EgoKph),nameof(Gap),nameof(Accel),nameof(Mode)})Notify(n);}
    public void Dispose()=>timer.Stop();
    sealed class ActionCommand(Action action):ICommand {public event EventHandler? CanExecuteChanged {add{} remove{}} public bool CanExecute(object? p)=>true; public void Execute(object? p)=>action();}
}
