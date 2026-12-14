using System.ComponentModel;
using Hil.Core;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Hil.Desktop;

// Original procedural geometry; visualization only, not a sensor or vehicle dynamics engine.
public sealed class MotionView : UserControl, ISelfCheck
{
    readonly Viewport3D viewport = new();
    readonly PerspectiveCamera camera = new() { FieldOfView=65, NearPlaneDistance=0.1, FarPlaneDistance=500 };
    readonly TranslateTransform3D roadPose = new();
    readonly TranslateTransform3D roadsidePose = new();
    readonly ComboBox scenarioPicker = new() { MinWidth=172, Margin=new Thickness(4,14,4,0) };
    static readonly string[] CameraNames = { "Chase", "Driver", "Ego overhead", "Road-fixed overhead" };
    readonly Model3DGroup objects = new();
    // Scenario traffic from the simulation model (detected by the radar, can be hit) — not editable here.
    readonly Model3DGroup traffic = new();
    readonly List<(TrafficObject Obj, TranslateTransform3D Pose)> trafficPoses = new();
    readonly List<SceneEntry> entries = new();
    readonly ListBox explorer = new() { MinHeight=180 };
    readonly TextBox nameBox = new(), xBox = new(), zBox = new(), headingBox = new(), gainBox = new();
    readonly TextBox vxBox=new(), vzBox=new(), startBox=new(), durationBox=new();
    readonly ComboBox bindingBox = new() { ItemsSource=new[]{"Road-fixed","Fixed","Following gap","Ego travel"} };
    readonly TextBlock objectStatus = new() { TextWrapping=TextWrapping.Wrap, Margin=new Thickness(4) };
    public sealed record SceneSpec(string Name, string Kind, double X, double Z, double Heading, string Binding, double Gain, double Vx=0, double Vz=0, double Start=0, double Duration=0);
    sealed record SceneEntry(SceneSpec Spec, Model3DGroup Model, TranslateTransform3D Pose);
    readonly Model3DGroup radar = new();
    readonly ModelVisual3D radarVisual = new();
    readonly TextBlock telemetry = new() { Margin=new Thickness(8), TextWrapping=TextWrapping.Wrap };
    /// <summary>Everything the scene needs for one instant; recorded online for offline playback (MotionDesk-style).</summary>
    public readonly record struct MotionFrame(double Time, double Travel, double Gap, double EgoKph, string Mode, bool RadarOk,
        double TargetDistance, string Target, bool Collided, string CollisionWith, double ImpactKph);
    readonly List<MotionFrame> frames = new();
    List<TrafficObject> recordedTraffic = new();
    string recordedScenarioName = "";
    bool recordingMotion;
    int playbackIndex = -1;
    readonly Slider timeline = new() { Minimum=0, Maximum=0, Width=240, Margin=new Thickness(4,16,4,0), IsEnabled=false, IsSnapToTickEnabled=true, TickFrequency=1 };
    readonly TextBlock timelineLabel = new() { Width=150, Margin=new Thickness(4,16,4,0), Text="No animation recorded" };
    readonly System.Windows.Threading.DispatcherTimer playTimer = new() { Interval=TimeSpan.FromMilliseconds(100) };
    WorkbenchViewModel? vm;
    int cameraMode;
    bool showRadar=true;

    public MotionView()
    {
        var root=new DockPanel();
        // MotionDesk-style ribbon: animation control, observers (cameras), scene objects, scenario.
        var ribbon=Ui.RibbonTabs(()=>vm,
            ("Home",new[]
            {
                Ui.Group("Animation",
                    Ui.Command("Play (run)",Glyph.Play,()=>vm?.Start.Execute(null)),
                    Ui.Command("Pause",Glyph.Pause,()=>vm?.Stop.Execute(null)),
                    Ui.Command("Reset",Glyph.Reset,()=>vm?.Reset.Execute(null))),
                Ui.Group("Observer",
                    Ui.Command("Chase",Glyph.Car,()=>SetCamera(0)),
                    Ui.Command("Driver",Glyph.Car,()=>SetCamera(1)),
                    Ui.Command("Ego overhead",Glyph.Car,()=>SetCamera(2)),
                    Ui.Command("Road overhead",Glyph.Car,()=>SetCamera(3)),
                    Ui.Command("Radar overlay",Glyph.Network,()=>{showRadar=!showRadar; Refresh();})),
                Ui.Group("Scenario (model traffic)",
                    scenarioPicker,
                    Ui.Command("Load scenario",Glyph.Download,LoadSelectedScenario,"Reset the virtual bench and load the selected scenario"),
                    Ui.Command("Load & run",Glyph.Play,()=>{if(LoadSelected()) vm?.Start.Execute(null);}))
            }),
            ("Playback",new[]
            {
                Ui.Group("Animation recording",
                    Ui.Command("Record",Glyph.Record,StartMotionRecording,"Record the online animation for later playback"),
                    Ui.Command("Stop recording",Glyph.Stop,StopMotionRecording)),
                Ui.Group("Offline playback",
                    Ui.Command("Play",Glyph.Play,()=>{ if(frames.Count==0) return; if(playbackIndex<0||playbackIndex>=frames.Count-1) ShowFrame(0); playTimer.Start(); }),
                    Ui.Command("Pause",Glyph.Pause,()=>playTimer.Stop()),
                    timeline,timelineLabel,
                    Ui.Command("Back to online",Glyph.Reset,BackToLive))
            }),
            ("Scene",new[]
            {
                Ui.Group("Decorations",
                    Ui.Command("Add car",Glyph.Add,()=>Insert("Car")),
                    Ui.Command("Add pedestrian",Glyph.Add,()=>Insert("Pedestrian")),
                    Ui.Command("Add cone",Glyph.Add,()=>Insert("Cone")),
                    Ui.Command("Add traffic light",Glyph.Add,()=>Insert("Traffic light"))),
                Ui.Group("Model traffic",
                    Ui.Command("Use selected as actor",Glyph.Add,PromoteSelectedActor,"Copy a placed road-fixed car or pedestrian into a new runnable scenario variant")),
                Ui.Group("Scene file",
                    Ui.Command("Save scene",Glyph.Save,SaveScene),
                    Ui.Command("Open scene",Glyph.Open,OpenScene))
            }));
        DockPanel.SetDock(ribbon,Dock.Top);root.Children.Add(ribbon);
        telemetry.Background=Ui.RibbonBackground;
        DockPanel.SetDock(telemetry,Dock.Bottom);root.Children.Add(telemetry);
        viewport.Camera=camera;
        var sky=new Border { Background=new SolidColorBrush(Color.FromRgb(155,194,218)), Child=viewport, MinHeight=230 };
        var left=new DockPanel { Width=175, Margin=new Thickness(5) };
        var leftTitle=new TextBlock {Text="Scene Explorer",FontWeight=FontWeights.SemiBold,Padding=new Thickness(6,3,6,3),Background=Ui.PaneHeader};
        DockPanel.SetDock(leftTitle,Dock.Top);left.Children.Add(leftTitle);
        left.Children.Add(explorer); DockPanel.SetDock(left,Dock.Left);root.Children.Add(left);
        var props=new StackPanel {Margin=new Thickness(5)};
        var right=new ScrollViewer {Width=220,Content=props,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        props.Children.Add(new TextBlock{Text="Properties",FontWeight=FontWeights.SemiBold,Padding=new Thickness(6,3,6,3),Background=Ui.PaneHeader});
        void Field(string title,Control control){props.Children.Add(new TextBlock{Text=title,Margin=new Thickness(3,6,3,1)});control.Margin=new Thickness(3);props.Children.Add(control);}
        Field("Name",nameBox); Field("Lateral offset X (m)",xBox);Field("Forward offset Z (m, negative ahead)",zBox);
        Field("Heading (deg, visual only)",headingBox);Field("Reference: Fixed = ego-relative (legacy)",bindingBox);Field("Signal gain",gainBox);
        Field("Lateral velocity (m/s)",vxBox);Field("Z velocity (m/s; negative = forward)",vzBox);
        Field("Motion start (s)",startBox);Field("Motion duration (s)",durationBox);
        var apply=new Button{Content="Apply properties",Margin=new Thickness(3)};apply.Click+=(_,_)=>ApplyProperties();props.Children.Add(apply);
        var remove=new Button{Content="Remove object",Margin=new Thickness(3)};remove.Click+=(_,_)=>RemoveSelected();props.Children.Add(remove);
        props.Children.Add(objectStatus);DockPanel.SetDock(right,Dock.Right);root.Children.Add(right);
        explorer.SelectionChanged+=(_,_)=>ShowProperties();
        timeline.ValueChanged+=(_,e)=>{ if(!updatingTimeline&&frames.Count>0) ShowFrame((int)e.NewValue); };
        playTimer.Tick+=(_,_)=>{ if(playbackIndex>=frames.Count-1) playTimer.Stop(); else ShowFrame(playbackIndex+1); };
        var objectMenu=new ContextMenu();
        void ObjectItem(string label,Action action){var item=new MenuItem{Header=label};item.Click+=(_,_)=>action();objectMenu.Items.Add(item);}
        ObjectItem("Add car",()=>Insert("Car"));ObjectItem("Add pedestrian",()=>Insert("Pedestrian"));
        ObjectItem("Add cone",()=>Insert("Cone"));ObjectItem("Add traffic light",()=>Insert("Traffic light"));
        ObjectItem("Load crossing scenario",()=>LoadScenario("Pedestrian crossing"));ObjectItem("Load cut-in scenario",()=>LoadScenario("Cut-in"));
        ObjectItem("Apply selected properties",ApplyProperties);ObjectItem("Use selected as actor",()=>Ui.Safe(PromoteSelectedActor));ObjectItem("Remove selected object",RemoveSelected);
        explorer.ContextMenu=objectMenu;
        root.Children.Add(sky); Content=root;
        var world=new Model3DGroup();
        world.Children.Add(new AmbientLight(Color.FromRgb(175,175,175)));
        world.Children.Add(new DirectionalLight(Colors.White,new Vector3D(-0.5,-1,-0.4)));
        var roadway=new Model3DGroup { Transform=roadsidePose };
        roadway.Children.Add(Box(-30,-0.2,-230,60,0.1,280,Colors.DarkSeaGreen));
        roadway.Children.Add(Box(-3.6,-0.1,-230,10.8,0.1,280,Color.FromRgb(58,63,72)));
        roadway.Children.Add(Box(-3.6,0,-230,0.12,0.02,280,Colors.White));
        roadway.Children.Add(Box(7.08,0,-230,0.12,0.02,280,Colors.White));
        for(int i=-20;i<=0;i+=2)
            roadway.Children.Add(Box(8.0,0,i*10,0.4,0.8,0.4,Colors.Khaki));
        world.Children.Add(roadway);
        var markings=new Model3DGroup { Transform=roadPose };
        for(int i=-23;i<6;i++)
            foreach(double x in new[]{-0.06,3.54})
                markings.Children.Add(Box(x,0.01,i*10,0.12,0.02,4,Colors.White));
        world.Children.Add(markings);
        world.Children.Add(Car(Colors.RoyalBlue));
        world.Children.Add(objects);
        world.Children.Add(traffic);
        AddEntry(new SceneSpec("Lead vehicle","Car",0,-4.4,0,"Following gap",-1));
        viewport.Children.Add(new ModelVisual3D { Content=world });
        // Visual cone is illustrative, not a calibrated radar model.
        var mesh=new MeshGeometry3D();
        mesh.Positions.Add(new Point3D(1.8,0.04,-2.4));
        mesh.Positions.Add(new Point3D(-6,0.04,-55));
        mesh.Positions.Add(new Point3D(9.6,0.04,-55));
        mesh.TriangleIndices.Add(0);mesh.TriangleIndices.Add(1);mesh.TriangleIndices.Add(2);
        var mat=new DiffuseMaterial(new SolidColorBrush(Color.FromArgb(75,35,240,130)));
        radar.Children.Add(new GeometryModel3D(mesh,mat){BackMaterial=mat});
        viewport.Children.Add(radarVisual);
        var menu=new ContextMenu();
        void Item(string name,Action a){var m=new MenuItem{Header=name};m.Click+=(_,_)=>a();menu.Items.Add(m);}
        Item("Chase camera",()=>SetCamera(0));Item("Driver camera",()=>SetCamera(1));Item("Ego overhead",()=>SetCamera(2));Item("Road-fixed overhead",()=>SetCamera(3));
        Item("Toggle radar overlay",()=>{showRadar=!showRadar;Refresh();});
        Item("Insert car",()=>Insert("Car"));Item("Insert pedestrian",()=>Insert("Pedestrian"));Item("Insert cone",()=>Insert("Cone"));Item("Insert traffic light",()=>Insert("Traffic light"));
        Item("Run simulation",()=>vm?.Start.Execute(null));Item("Pause simulation",()=>vm?.Stop.Execute(null));
        sky.ContextMenu=menu;
        Loaded+=(_,_)=>Attach(); Unloaded+=(_,_)=>Detach(); DataContextChanged+=(_,_)=>{if(IsLoaded) Attach();};
        SetCamera(0);
    }

    void Attach(){Detach();vm=DataContext as WorkbenchViewModel;if(vm!=null){vm.PropertyChanged+=Changed;vm.PlatformReset+=OnPlatformReset;RefreshScenarioPicker();}RebuildTraffic();}
    void Detach(){if(vm!=null){vm.PropertyChanged-=Changed;vm.PlatformReset-=OnPlatformReset;}vm=null;playTimer.Stop();}
    void OnPlatformReset()
    {
        if(vm is null) return;
        RefreshScenarioPicker();
        if(playbackIndex<0) RebuildTraffic();
    }

    void RefreshScenarioPicker()
    {
        if(vm is null) return;
        var names=vm.Project.Scenarios.Select(s=>s.Name)
            .Concat(ScenarioLibrary.BuiltIn().Select(s=>s.Name)).Distinct(StringComparer.Ordinal).ToArray();
        scenarioPicker.ItemsSource=names;
        scenarioPicker.SelectedItem=vm.Bench.Scenario.Name;
    }

    void LoadSelectedScenario()=>LoadSelected();
    bool LoadSelected()
    {
        if(scenarioPicker.SelectedItem is not string name) return false;
        LoadScenario(name);
        return true;
    }
    bool updatingTimeline;

    void StartMotionRecording()
    {
        if(vm==null) return;
        BackToLive();
        frames.Clear(); recordedTraffic=vm.Bench.Model.Traffic.ToList(); recordedScenarioName=vm.ScenarioName; recordingMotion=true;
        frames.Add(Live());
        UpdateTimeline();
        vm.Log("Motion: animation recording started — run the platform.");
    }

    void StopMotionRecording()
    {
        if(!recordingMotion) return;
        recordingMotion=false;
        UpdateTimeline();
        vm?.Log($"Motion: animation recorded ({frames.Count} frames, {(frames.Count>0?frames[^1].Time-frames[0].Time:0):F1} s). Use Play or the timeline.");
    }

    void UpdateTimeline()
    {
        updatingTimeline=true;
        timeline.Maximum=Math.Max(0,frames.Count-1);
        timeline.IsEnabled=!recordingMotion&&frames.Count>1;
        if(playbackIndex>=0) timeline.Value=playbackIndex;
        updatingTimeline=false;
        timelineLabel.Text=recordingMotion?$"● REC {frames.Count} frames":frames.Count==0?"No animation recorded":playbackIndex>=0?$"{frames[playbackIndex].Time:F2} s ({playbackIndex+1}/{frames.Count})":$"{frames.Count} frames recorded";
    }

    /// <summary>Shows a recorded frame (offline playback). The platform keeps its own state.</summary>
    public void ShowFrame(int index)
    {
        if(frames.Count==0||recordingMotion) return;
        if(playbackIndex<0) RebuildTraffic(recordedTraffic);
        playbackIndex=Math.Clamp(index,0,frames.Count-1);
        UpdateTimeline();
        Render(frames[playbackIndex]);
    }

    void BackToLive()
    {
        playTimer.Stop();
        if(playbackIndex<0) return;
        playbackIndex=-1;
        RebuildTraffic();
        UpdateTimeline();
    }

    MotionFrame Live()
    {
        var m=vm!.Bench.Model; var c=m.Current;
        return new(c.Time,m.EgoTravel,c.Gap,c.EgoSpeed*3.6,c.Mode,m.RadarValid,c.TargetDistance<=m.Parameters.SensorRange?c.TargetDistance:double.NaN,c.Target,m.Collided,m.CollisionWith,m.ImpactSpeed*3.6);
    }

    void LoadScenario(string name)
    {
        if(vm==null)return;
        var saved=vm.Project.Scenarios.FirstOrDefault(s=>s.Name==name);
        var scenario=saved??ScenarioLibrary.BuiltIn().First(s=>s.Name==name);
        StopMotionRecording();
        BackToLive();
        vm.LoadScenario(scenario);
        if(saved is null) vm.RegisterScenario(scenario);
        scenarioPicker.SelectedItem=name;
        objectStatus.Text=$"Loaded '{name}'. {scenario.Description} Use Play (run) or Road overhead.";
    }

    /// <summary>Creates 3D bodies for the traffic objects of the scenario running on the platform.</summary>
    void RebuildTraffic()=>RebuildTraffic(vm?.Bench.Model.Traffic);
    void RebuildTraffic(IEnumerable<TrafficObject>? source)
    {
        traffic.Children.Clear();trafficPoses.Clear();
        if(source!=null)
            foreach(var obj in source)
            {
                var model=obj.Kind=="Pedestrian"?CreateObject("Pedestrian"):Car(Colors.Goldenrod);
                var pose=new TranslateTransform3D();model.Transform=pose;
                traffic.Children.Add(model);trafficPoses.Add((obj,pose));
            }
        Refresh();
    }
    void Changed(object? sender,PropertyChangedEventArgs e)
    { if(e.PropertyName is nameof(WorkbenchViewModel.EgoTravel) or nameof(WorkbenchViewModel.RadarValid) or nameof(WorkbenchViewModel.RunState)) Refresh(); }
    void SetCamera(int mode)
    {
        cameraMode=mode;
        if(mode==1){camera.Position=new Point3D(1.8,1.62,-1.4);camera.LookDirection=new Vector3D(0,-0.04,-1);camera.UpDirection=new Vector3D(0,1,0);}
        else if(mode is 2 or 3){camera.Position=new Point3D(1.8,65,-18);camera.LookDirection=new Vector3D(0,-1,0);camera.UpDirection=new Vector3D(0,0,-1);}
        else{camera.Position=new Point3D(8,6,12);camera.LookDirection=new Vector3D(-6,-4,-30);camera.UpDirection=new Vector3D(0,1,0);}
        Refresh();
    }
    void Refresh()
    {
        if(vm==null) return;
        if(playbackIndex>=0&&playbackIndex<frames.Count){ Render(frames[playbackIndex]); return; }
        var f=Live();
        if(recordingMotion&&(frames.Count==0||f.Time>frames[^1].Time)){ frames.Add(f); if(frames.Count%10==0) UpdateTimeline(); }
        Render(f);
    }

    void Render(MotionFrame f)
    {
        if(vm==null) return;
        // Gap is bumper-to-bumper in this schematic: cars are 4.4 m long.
        foreach(var entry in entries) UpdatePose(entry,f);
        foreach(var (obj,pose) in trafficPoses)
        {
            var (distance,lateral)=obj.StateAt(f.Time,f.Travel);
            // Ego front bumper is at z = -2.2; bodies are modelled around their own origin.
            pose.OffsetX=lateral;pose.OffsetZ=obj.Kind=="Pedestrian"?-2.2-distance-0.16:-4.4-distance;
        }
        // The model is rendered in ego coordinates. The road observer moves by the
        // same offset as the fixed roadway, so fixed landmarks stay fixed on screen.
        bool roadObserver=cameraMode==3;
        if(roadObserver) camera.Position=new Point3D(1.8,95,MotionCoordinates.RoadToEgoZ(-42,f.Travel));
        roadsidePose.OffsetZ=roadObserver?f.Travel:0;
        roadPose.OffsetZ=roadObserver?f.Travel:f.Travel%10;
        radarVisual.Content=showRadar&&f.RadarOk?radar:null;
        string target=double.IsNaN(f.TargetDistance)?"no target":$"target {f.Target} at {f.TargetDistance:F1} m";
        string crash=f.Collided?$" | COLLISION with {f.CollisionWith} at {f.ImpactKph:F1} km/h":"";
        string state=playbackIndex>=0?$"PLAYBACK {playbackIndex+1}/{frames.Count}":recordingMotion?$"{vm.RunState} · ● REC":vm.RunState;
        telemetry.Text=$"{state} | t={f.Time:F2} s | Ego {f.EgoKph:F1} km/h | Gap {f.Gap:F1} m | {f.Mode} | {target}{crash}\nScenario: {(playbackIndex>=0?recordedScenarioName:vm.ScenarioName)} ({trafficPoses.Count} traffic object(s) in the model) | Camera: {CameraNames[cameraMode]} | pose updates at 10 Hz; radar cone illustrative";
        telemetry.Foreground=f.Collided?Brushes.DarkRed:playbackIndex>=0?Ui.Accent:Brushes.Black;
    }

    public IEnumerable<string> RunSelfCheck()
    {
        if(vm==null) throw new InvalidOperationException("View not attached.");
        LoadScenario("Pedestrian crossing");
        SetCamera(3);
        double startRoad=roadsidePose.OffsetZ-camera.Position.Z;
        double startPedestrianX=trafficPoses.Single().Pose.OffsetX;
        double startPedestrianZ=trafficPoses.Single().Pose.OffsetZ-camera.Position.Z;
        vm.Bench.Run(4);
        vm.RefreshAll();
        Refresh();
        yield return $"crossing scenario: {trafficPoses.Count} model object(s); mode={vm.Mode}; {telemetry.Text.Split('\n')[0]}";
        if(trafficPoses.Count!=1) throw new InvalidOperationException("Scenario traffic was not rendered.");
        if(Math.Abs(startRoad-(roadsidePose.OffsetZ-camera.Position.Z))>1e-7
            || Math.Abs(startPedestrianZ-(trafficPoses[0].Pose.OffsetZ-camera.Position.Z))>1e-7
            || Math.Abs(trafficPoses[0].Pose.OffsetX-startPedestrianX-5.6)>1e-6
            || vm.Bench.Model.EgoTravel<5)
            throw new InvalidOperationException("Road view, stationary longitudinal pedestrian position, or lateral walk was inconsistent.");
        yield return "road view: roadside landmark stayed fixed; pedestrian moved 5.6 m laterally";
        SetCamera(2); Refresh();
        yield return "overhead camera";
        SetCamera(0);
        // Record 3 s of animation, then play back offline.
        vm.Reset.Execute(null);
        StartMotionRecording();
        for(int i=0;i<30;i++){ vm.Bench.Run(0.1); vm.RefreshAll(); }
        StopMotionRecording();
        if(frames.Count<30) throw new InvalidOperationException($"Only {frames.Count} animation frames recorded.");
        ShowFrame(frames.Count/2);
        string mid=telemetry.Text.Split('\n')[0];
        if(!mid.StartsWith("PLAYBACK",StringComparison.Ordinal)) throw new InvalidOperationException("Playback frame not shown.");
        yield return $"recorded {frames.Count} frames; playback: {mid}";
        ShowFrame(frames.Count-1);
        LoadScenario("Manual follow (default)");
        SetCamera(3);
        Insert("Car");
        var parkedCar=entries[^1];
        Insert("Pedestrian");
        var parkedPedestrian=entries[^1];
        double roadCarZ=parkedCar.Pose.OffsetZ-camera.Position.Z;
        double roadPedestrianZ=parkedPedestrian.Pose.OffsetZ-camera.Position.Z;
        double parkedCarX=parkedCar.Pose.OffsetX;
        double parkedPedestrianX=parkedPedestrian.Pose.OffsetX;
        double initialObserverZ=camera.Position.Z;
        vm.Bench.Run(1);
        Refresh();
        if (Math.Abs(camera.Position.Z-initialObserverZ)<5
            || Math.Abs(roadCarZ-(parkedCar.Pose.OffsetZ-camera.Position.Z))>1e-7
            || Math.Abs(roadPedestrianZ-(parkedPedestrian.Pose.OffsetZ-camera.Position.Z))>1e-7
            || Math.Abs(parkedCarX-parkedCar.Pose.OffsetX)>1e-7
            || Math.Abs(parkedPedestrianX-parkedPedestrian.Pose.OffsetX)>1e-7)
            throw new InvalidOperationException("Parked car or pedestrian drifted in the road view, or the ego did not move.");
        yield return "placed car and pedestrian stayed road-fixed in both axes while the ego moved";
        RemoveSelected(); // Remove the inspected pedestrian prop. Restore the car selection for conversion.
        explorer.SelectedIndex=entries.IndexOf(parkedCar);
        int actorBefore=vm.Bench.Scenario.Traffic.Count;
        PromoteSelectedActor();
        if(vm.Bench.Scenario.Traffic.Count!=actorBefore+1 || !vm.Project.Scenarios.Any(v=>v.Name==vm.Bench.Scenario.Name))
            throw new InvalidOperationException("Placed road-fixed car was not registered as simulation traffic.");
        yield return "placement: road-fixed car converted into a runnable scenario actor";
        LoadScenario("Pedestrian crossing");
    }

    static string Number(double value)=>value.ToString("G",CultureInfo.InvariantCulture);
    static bool Parse(string text,out double value)=>double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out value)&&double.IsFinite(value);
    static bool Valid(SceneSpec? s)=>s!=null&&!string.IsNullOrWhiteSpace(s.Name)&&s.Name.Length<=80
        &&s.Kind is ("Car" or "Pedestrian" or "Cone" or "Traffic light")
        &&s.Binding is ("Road-fixed" or "Fixed" or "Following gap" or "Ego travel")
        &&double.IsFinite(s.X)&&Math.Abs(s.X)<=1000&&double.IsFinite(s.Z)&&Math.Abs(s.Z)<=10000
        &&double.IsFinite(s.Heading)&&Math.Abs(s.Heading)<=3600&&double.IsFinite(s.Gain)&&Math.Abs(s.Gain)<=100
        &&double.IsFinite(s.Vx)&&Math.Abs(s.Vx)<=100&&double.IsFinite(s.Vz)&&Math.Abs(s.Vz)<=100
        &&double.IsFinite(s.Start)&&s.Start>=0&&s.Start<=3600
        &&double.IsFinite(s.Duration)&&s.Duration>=0&&s.Duration<=3600;
    void Insert(string kind)
    {
        if(entries.Count>=100){objectStatus.Text="Maximum 100 scene objects.";return;}
        AddEntry(new SceneSpec($"{kind} {entries.Count+1}",kind,kind=="Pedestrian"?-5.5:0,-20-entries.Count*6,0,"Road-fixed",0));
        explorer.SelectedIndex=entries.Count-1;Refresh();
    }
    void AddEntry(SceneSpec spec)
    {
        var model=CreateObject(spec.Kind);
        var pose=new TranslateTransform3D();
        var transforms=new Transform3DGroup();
        transforms.Children.Add(new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0,1,0),spec.Heading),new Point3D(1.8,0,0)));
        transforms.Children.Add(pose);model.Transform=transforms;
        var entry=new SceneEntry(spec,model,pose);entries.Add(entry);objects.Children.Add(model);explorer.Items.Add(spec.Name);
        UpdatePose(entry);explorer.SelectedIndex=entries.Count-1;
    }
    void UpdatePose(SceneEntry entry)=>UpdatePose(entry,playbackIndex>=0&&playbackIndex<frames.Count?frames[playbackIndex]:vm!=null?Live():default);
    void UpdatePose(SceneEntry entry,MotionFrame f)
    {
        var spec=entry.Spec;
        double signal=spec.Binding switch {"Following gap"=>f.Gap,"Ego travel"=>f.Travel,_=>0};
        var position=SceneMotion.Position(spec.X,spec.Z,signal,spec.Gain,f.Time,spec.Start,spec.Duration,spec.Vx,spec.Vz);
        entry.Pose.OffsetX=position.X;entry.Pose.OffsetZ=spec.Binding=="Road-fixed"?MotionCoordinates.RoadToEgoZ(position.Z,f.Travel):position.Z;
    }
    void ShowProperties()
    {
        int i=explorer.SelectedIndex;
        if(i<0||i>=entries.Count){nameBox.Text=xBox.Text=zBox.Text=headingBox.Text=gainBox.Text=vxBox.Text=vzBox.Text=startBox.Text=durationBox.Text="";bindingBox.SelectedIndex=-1;return;}
        var s=entries[i].Spec;
        nameBox.Text=s.Name;xBox.Text=Number(s.X);zBox.Text=Number(s.Z);headingBox.Text=Number(s.Heading);
        gainBox.Text=Number(s.Gain);bindingBox.SelectedItem=s.Binding;
        vxBox.Text=Number(s.Vx);vzBox.Text=Number(s.Vz);startBox.Text=Number(s.Start);durationBox.Text=Number(s.Duration);
        objectStatus.Text=$"{s.Kind}: visual prop ({s.Binding}). To include a road-fixed car or pedestrian in the model, apply properties and choose Scene > Use selected as actor.";
    }
    void ApplyProperties()
    {
        int i=explorer.SelectedIndex;if(i<0||i>=entries.Count)return;
        if(!Parse(xBox.Text,out var x)||!Parse(zBox.Text,out var z)||!Parse(headingBox.Text,out var h)||!Parse(gainBox.Text,out var g)
            ||!Parse(vxBox.Text,out var vx)||!Parse(vzBox.Text,out var vz)||!Parse(startBox.Text,out var start)||!Parse(durationBox.Text,out var duration))
        {objectStatus.Text="Enter finite numbers using a decimal point.";return;}
        var old=entries[i];var spec=old.Spec with {Name=nameBox.Text.Trim(),X=x,Z=z,Heading=h,Gain=g,Binding=bindingBox.SelectedItem as string??"",Vx=vx,Vz=vz,Start=start,Duration=duration};
        if(!Valid(spec)){objectStatus.Text="Invalid name, mapping or numeric range.";return;}
        ((AxisAngleRotation3D)((RotateTransform3D)((Transform3DGroup)old.Model.Transform).Children[0]).Rotation).Angle=h;
        var updated=old with {Spec=spec};entries[i]=updated;explorer.Items[i]=spec.Name;explorer.SelectedIndex=i;UpdatePose(updated);
        objectStatus.Text="Properties applied (visualization only).";
    }
    void PromoteSelectedActor()
    {
        if(vm is null || explorer.SelectedIndex<0 || explorer.SelectedIndex>=entries.Count)
            throw new InvalidOperationException("Select a road-fixed car or pedestrian prop first.");
        var spec=entries[explorer.SelectedIndex].Spec;
        if(spec.Binding!="Road-fixed" || spec.Kind is not ("Car" or "Pedestrian"))
            throw new InvalidOperationException("Only road-fixed cars and pedestrians can become traffic actors.");
        if(Math.Abs(spec.Heading)>1e-8)
            throw new InvalidOperationException("Set heading to 0 before conversion. The traffic model uses longitudinal and lateral velocities, not heading.");
        var scenario=vm.Bench.Scenario.Clone();
        string stem=scenario.Name.Length>67?scenario.Name[..67]:scenario.Name;
        string name=stem+" (traffic)";
        int suffix=2;
        while(vm.Project.Scenarios.Any(s=>s.Name==name)) name=$"{stem} (traffic {suffix++})";
        scenario.Name=name;
        string actorName=spec.Name.Length>65?spec.Name[..65]:spec.Name;
        suffix=2;
        string unique=actorName;
        while(scenario.Traffic.Any(o=>o.Name==unique)) unique=$"{actorName} {suffix++}";
        var actor=MotionCoordinates.CreateActor(unique,spec.Kind,spec.X,spec.Z,spec.Vx,spec.Vz,spec.Start,spec.Duration);
        scenario.Traffic.Add(actor);
        scenario.Validate();
        StopMotionRecording();
        BackToLive();
        vm.LoadScenario(scenario);
        vm.RegisterScenario(scenario);
        RemoveSelected();
        RefreshScenarioPicker();
        objectStatus.Text=$"Created scenario '{scenario.Name}' with actor '{actor.Name}'. Forward speed applies from time zero; start and duration govern lateral motion.";
    }

    void RemoveSelected()
    {
        int i=explorer.SelectedIndex;if(i<0||i>=entries.Count)return;
        objects.Children.Remove(entries[i].Model);entries.RemoveAt(i);explorer.Items.RemoveAt(i);
        explorer.SelectedIndex=entries.Count==0?-1:Math.Min(i,entries.Count-1);objectStatus.Text="Object removed.";
    }
    void SaveScene()
    {
        var dialog=new Microsoft.Win32.SaveFileDialog{Filter="Global Scalar scene (*.json)|*.json",FileName="motion-scene.json"};
        if(dialog.ShowDialog()!=true)return;
        try{System.IO.File.WriteAllText(dialog.FileName,JsonSerializer.Serialize(entries.Select(e=>e.Spec).ToArray(),new JsonSerializerOptions{WriteIndented=true}));objectStatus.Text="Scene saved.";}
        catch(Exception ex){objectStatus.Text=ex.Message;}
    }
    void OpenScene()
    {
        var dialog=new Microsoft.Win32.OpenFileDialog{Filter="Global Scalar scene (*.json)|*.json"};
        if(dialog.ShowDialog()!=true)return;
        try{
            if(new System.IO.FileInfo(dialog.FileName).Length>1000000)throw new InvalidOperationException("Scene file too large.");
            var specs=JsonSerializer.Deserialize<SceneSpec[]>(System.IO.File.ReadAllText(dialog.FileName));
            if(specs==null||specs.Length>100||specs.Any(s=>!Valid(s)))throw new InvalidOperationException("Invalid scene file.");
            objects.Children.Clear();entries.Clear();explorer.Items.Clear();
            foreach(var spec in specs)AddEntry(spec);
            Refresh();objectStatus.Text="Scene loaded.";
        }catch(Exception ex){objectStatus.Text=ex.Message;}
    }
    static Model3DGroup CreateObject(string kind)
    {
        if(kind=="Car")return Car(Colors.OrangeRed);
        var g=new Model3DGroup();
        if(kind=="Pedestrian"){
            g.Children.Add(Box(1.6,0.7,-0.16,0.4,0.65,0.32,Colors.DarkBlue));
            g.Children.Add(Box(1.67,1.35,-0.12,0.26,0.28,0.24,Colors.Bisque));
            g.Children.Add(Box(1.62,0,-0.1,0.15,0.7,0.2,Colors.Black));g.Children.Add(Box(1.83,0,-0.1,0.15,0.7,0.2,Colors.Black));
        }else if(kind=="Cone"){
            g.Children.Add(Box(1.55,0,-0.25,0.5,0.1,0.5,Colors.Black));
            g.Children.Add(Box(1.63,0.1,-0.17,0.34,0.28,0.34,Colors.Orange));
            g.Children.Add(Box(1.69,0.38,-0.11,0.22,0.12,0.22,Colors.White));
            g.Children.Add(Box(1.73,0.5,-0.07,0.14,0.2,0.14,Colors.Orange));
        }else{
            g.Children.Add(Box(1.74,0,-0.06,0.12,2.5,0.12,Colors.Gray));
            g.Children.Add(Box(1.57,2.5,-0.14,0.46,0.95,0.28,Colors.Black));
            g.Children.Add(Box(1.68,3.15,0.15,0.24,0.2,0.03,Colors.Red));
            g.Children.Add(Box(1.68,2.85,0.15,0.24,0.2,0.03,Colors.DarkGoldenrod));
            g.Children.Add(Box(1.68,2.55,0.15,0.24,0.2,0.03,Colors.DarkGreen));
        }
        return g;
    }

    static Model3DGroup Car(Color color)
    {
        var g=new Model3DGroup();
        g.Children.Add(Box(0.85,0.35,-2.2,1.9,0.65,4.4,color));
        g.Children.Add(Box(1.0,1.0,-1.05,1.6,0.6,2.1,Color.FromRgb(70,93,115)));
        g.Children.Add(Box(1.05,1.6,-0.85,1.5,0.06,1.7,color));
        foreach(double x in new[]{0.70,2.55}) foreach(double z in new[]{-1.55,1.05})
            g.Children.Add(Box(x,0.04,z,0.3,0.62,0.68,Colors.Black));
        foreach(double x in new[]{0.95,2.35}) {
            g.Children.Add(Box(x,0.65,2.20,0.28,0.19,0.06,Colors.Red));
            g.Children.Add(Box(x,0.65,-2.24,0.28,0.19,0.06,Colors.LightYellow));
        }
        return g;
    }
    static GeometryModel3D Box(double x,double y,double z,double w,double h,double d,Color c)
    {
        var m=new MeshGeometry3D();
        foreach(var p in new[]{new Point3D(x,y,z),new Point3D(x+w,y,z),new Point3D(x+w,y+h,z),new Point3D(x,y+h,z),
        new Point3D(x,y,z+d),new Point3D(x+w,y,z+d),new Point3D(x+w,y+h,z+d),new Point3D(x,y+h,z+d)})m.Positions.Add(p);
        foreach(int i in new[]{0,2,1,0,3,2,4,5,6,4,6,7,0,4,7,0,7,3,1,2,6,1,6,5,3,7,6,3,6,2,0,1,5,0,5,4})m.TriangleIndices.Add(i);
        var mat=new DiffuseMaterial(new SolidColorBrush(c));
        return new GeometryModel3D(m,mat){BackMaterial=mat};
    }
}
