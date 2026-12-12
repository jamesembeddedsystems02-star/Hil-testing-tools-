using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Hil.Core;
namespace Hil.Desktop;
public sealed class WorkbenchViewModel : INotifyPropertyChanged, IDisposable
{
    readonly Simulation sim=new();
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(100)};
    readonly Queue<Sample> history=new();
    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<string> Samples {get;}=new();
    public ObservableCollection<TestResult> Results {get;}=new();
    public double EgoKph=>sim.Current.EgoSpeed*3.6;
    public double Gap=>sim.Current.Gap;
    public double Accel=>sim.Current.Accel;
    public double EgoTravel=>sim.EgoTravel;
    public double VirtualTime=>sim.Current.Time;
    public string Mode=>sim.Current.Mode;
    public string RunState=>timer.IsEnabled?"RUNNING":"STOPPED";
    public string TimeWindow=>history.Count==0?"No samples":$"{history.Peek().Time:F1} – {history.Last().Time:F1} s";
    public double LeadKph {get=>sim.LeadSpeed*3.6;set{sim.LeadSpeed=value/3.6;Notify(nameof(LeadKph));}}
    public bool RadarValid {get=>sim.RadarValid;set{sim.RadarValid=value;Notify(nameof(RadarValid));}}
    public string TestResult {get;private set;}="Not run";
    public PointCollection EgoTrace=>Trace(s=>s.EgoSpeed*3.6,160);
    public PointCollection LeadTrace=>Trace(s=>s.LeadSpeed*3.6,160);
    public PointCollection GapTrace=>Trace(s=>s.Gap,100);
    public ICommand Start {get;}
    public ICommand Stop {get;}
    public ICommand Reset {get;}
    public ICommand Test {get;}
    public ICommand Export {get;}
    public WorkbenchViewModel()
    {
        Start=new ActionCommand(()=>{timer.Start();Notify(nameof(RunState));});
        Stop=new ActionCommand(()=>{timer.Stop();Notify(nameof(RunState));});
        Reset=new ActionCommand(()=>{timer.Stop();sim.Reset();Samples.Clear();history.Clear();Refresh();Notify(nameof(LeadKph));Notify(nameof(RadarValid));Notify(nameof(RunState));});
        Test=new ActionCommand(()=>{Results.Clear();foreach(var result in VirtualTestSuite.Run())Results.Add(result);TestResult=$"{Results.Count(r=>r.Passed)}/{Results.Count} passed (virtual model only)";Notify(nameof(TestResult));});
        Export=new ActionCommand(()=>{
            if(Results.Count==0){MessageBox.Show("Run the virtual tests before exporting.");return;}
            var dialog=new Microsoft.Win32.SaveFileDialog{Filter="CSV report (*.csv)|*.csv",FileName="virtual-results.csv"};
            if(dialog.ShowDialog()!=true)return;
            try{System.IO.File.WriteAllText(dialog.FileName,VirtualTestSuite.ToCsv(Results));}
            catch(Exception ex){MessageBox.Show(ex.Message,"Export failed");}
        });
        timer.Tick+=(_,_)=>{
            for(int i=0;i<5;i++)sim.Step();
            var s=sim.Current; history.Enqueue(s);if(history.Count>101)history.Dequeue();
            Samples.Insert(0,$"{s.Time,7:F2}s | {s.EgoSpeed*3.6,6:F1} km/h | {s.Gap,6:F1} m | {s.Mode}");
            if(Samples.Count>100)Samples.RemoveAt(100);Refresh();
        };
    }
    PointCollection Trace(Func<Sample,double> value,double max)
    {
        var points=new PointCollection(); if(history.Count==0)return points;
        var first=history.Peek().Time;
        foreach(var s in history)
            points.Add(new Point(10+480*Math.Clamp((s.Time-first)/10,0,1), 110-100*Math.Clamp(value(s)/max,0,1)));
        return points;
    }
    void Notify(string name)=>PropertyChanged?.Invoke(this,new(name));
    void Refresh(){foreach(var n in new[]{nameof(EgoKph),nameof(Gap),nameof(Accel),nameof(Mode),nameof(VirtualTime),nameof(EgoTravel),nameof(TimeWindow),nameof(EgoTrace),nameof(LeadTrace),nameof(GapTrace)})Notify(n);}
    public void Dispose()=>timer.Stop();
    sealed class ActionCommand(Action action):ICommand
    {
        public event EventHandler? CanExecuteChanged {add{} remove{}}
        public bool CanExecute(object? p)=>true;
        public void Execute(object? p)=>action();
    }
}
