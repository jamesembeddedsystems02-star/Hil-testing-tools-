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
    readonly Model3DGroup objects = new();
    // Scenario traffic from the simulation model (detected by the radar, can be hit) — not editable here.
    readonly Model3DGroup traffic = new();
    readonly List<(TrafficObject Obj, TranslateTransform3D Pose)> trafficPoses = new();
    readonly List<SceneEntry> entries = new();
    readonly ListBox explorer = new() { MinHeight=180 };
    readonly TextBox nameBox = new(), xBox = new(), zBox = new(), headingBox = new(), gainBox = new();
    readonly TextBox vxBox=new(), vzBox=new(), startBox=new(), durationBox=new();
    readonly ComboBox bindingBox = new() { ItemsSource=new[]{"Fixed","Following gap","Ego travel"} };
    readonly TextBlock objectStatus = new() { TextWrapping=TextWrapping.Wrap, Margin=new Thickness(4) };
    public sealed record SceneSpec(string Name, string Kind, double X, double Z, double Heading, string Binding, double Gain, double Vx=0, double Vz=0, double Start=0, double Duration=0);
    sealed record SceneEntry(SceneSpec Spec, Model3DGroup Model, TranslateTransform3D Pose);
    readonly Model3DGroup radar = new();
    readonly ModelVisual3D radarVisual = new();
    readonly TextBlock telemetry = new() { Margin=new Thickness(8), TextWrapping=TextWrapping.Wrap };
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
                    Ui.Command("Overhead",Glyph.Car,()=>SetCamera(2)),
                    Ui.Command("Radar overlay",Glyph.Network,()=>{showRadar=!showRadar; Refresh();})),
                Ui.Group("Scenario (model traffic)",
                    Ui.Command("Crossing scenario",Glyph.Download,()=>LoadScenario("Pedestrian crossing")),
                    Ui.Command("Cut-in scenario",Glyph.Download,()=>LoadScenario("Cut-in")))
            }),
            ("Scene",new[]
            {
                Ui.Group("Decorations",
                    Ui.Command("Add car",Glyph.Add,()=>Insert("Car")),
                    Ui.Command("Add pedestrian",Glyph.Add,()=>Insert("Pedestrian")),
                    Ui.Command("Add cone",Glyph.Add,()=>Insert("Cone")),
                    Ui.Command("Add traffic light",Glyph.Add,()=>Insert("Traffic light"))),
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
        Field("Heading (deg)",headingBox);Field("Z signal",bindingBox);Field("Signal gain",gainBox);
        Field("Lateral velocity (m/s)",vxBox);Field("Relative Z velocity (m/s)",vzBox);
        Field("Motion start (s)",startBox);Field("Motion duration (s)",durationBox);
        var apply=new Button{Content="Apply properties",Margin=new Thickness(3)};apply.Click+=(_,_)=>ApplyProperties();props.Children.Add(apply);
        var remove=new Button{Content="Remove object",Margin=new Thickness(3)};remove.Click+=(_,_)=>RemoveSelected();props.Children.Add(remove);
        props.Children.Add(objectStatus);DockPanel.SetDock(right,Dock.Right);root.Children.Add(right);
        explorer.SelectionChanged+=(_,_)=>ShowProperties();
        var objectMenu=new ContextMenu();
        void ObjectItem(string label,Action action){var item=new MenuItem{Header=label};item.Click+=(_,_)=>action();objectMenu.Items.Add(item);}
        ObjectItem("Add car",()=>Insert("Car"));ObjectItem("Add pedestrian",()=>Insert("Pedestrian"));
        ObjectItem("Add cone",()=>Insert("Cone"));ObjectItem("Add traffic light",()=>Insert("Traffic light"));
        ObjectItem("Load crossing scenario",()=>LoadScenario("Pedestrian crossing"));ObjectItem("Load cut-in scenario",()=>LoadScenario("Cut-in"));
        ObjectItem("Apply selected properties",ApplyProperties);ObjectItem("Remove selected object",RemoveSelected);
        explorer.ContextMenu=objectMenu;
        root.Children.Add(sky); Content=root;
        var world=new Model3DGroup();
        world.Children.Add(new AmbientLight(Color.FromRgb(175,175,175)));
        world.Children.Add(new DirectionalLight(Colors.White,new Vector3D(-0.5,-1,-0.4)));
        world.Children.Add(Box(-30,-0.2,-190,60,0.1,240,Colors.DarkSeaGreen));
        world.Children.Add(Box(-4,-0.1,-190,8,0.1,240,Color.FromRgb(58,63,72)));
        world.Children.Add(Box(-3.95,0,-190,0.12,0.02,240,Colors.White));
        world.Children.Add(Box(3.83,0,-190,0.12,0.02,240,Colors.White));
        var markings=new Model3DGroup { Transform=roadPose };
        for(int i=-20;i<8;i++) markings.Children.Add(Box(-0.06,0.01,i*10,0.12,0.02,4,Colors.White));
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
        Item("Chase camera",()=>SetCamera(0));Item("Driver camera",()=>SetCamera(1));Item("Overhead camera",()=>SetCamera(2));
        Item("Toggle radar overlay",()=>{showRadar=!showRadar;Refresh();});
        Item("Insert car",()=>Insert("Car"));Item("Insert pedestrian",()=>Insert("Pedestrian"));Item("Insert cone",()=>Insert("Cone"));Item("Insert traffic light",()=>Insert("Traffic light"));
        Item("Run simulation",()=>vm?.Start.Execute(null));Item("Pause simulation",()=>vm?.Stop.Execute(null));
        sky.ContextMenu=menu;
        Loaded+=(_,_)=>Attach(); Unloaded+=(_,_)=>Detach(); DataContextChanged+=(_,_)=>{if(IsLoaded) Attach();};
        SetCamera(0);
    }

    void Attach(){Detach();vm=DataContext as WorkbenchViewModel;if(vm!=null){vm.PropertyChanged+=Changed;vm.PlatformReset+=RebuildTraffic;}RebuildTraffic();}
    void Detach(){if(vm!=null){vm.PropertyChanged-=Changed;vm.PlatformReset-=RebuildTraffic;}vm=null;}

    void LoadScenario(string name)
    {
        if(vm==null)return;
        var scenario=vm.Project.Scenarios.FirstOrDefault(s=>s.Name==name)??ScenarioLibrary.BuiltIn().First(s=>s.Name==name);
        vm.LoadScenario(scenario);
        objectStatus.Text=$"Scenario '{name}' downloaded: its traffic is part of the model (radar, AEB and collision react). Press Run.";
    }

    /// <summary>Creates 3D bodies for the traffic objects of the scenario running on the platform.</summary>
    void RebuildTraffic()
    {
        traffic.Children.Clear();trafficPoses.Clear();
        if(vm!=null)
            foreach(var obj in vm.Bench.Model.Traffic)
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
        else if(mode==2){camera.Position=new Point3D(1.8,65,-18);camera.LookDirection=new Vector3D(0,-1,0);camera.UpDirection=new Vector3D(0,0,-1);}
        else{camera.Position=new Point3D(8,6,12);camera.LookDirection=new Vector3D(-6,-4,-30);camera.UpDirection=new Vector3D(0,1,0);}
        Refresh();
    }
    void Refresh()
    {
        if(vm==null) return;
        // Gap is bumper-to-bumper in this schematic: cars are 4.4 m long.
        foreach(var entry in entries) UpdatePose(entry);
        foreach(var (obj,pose) in trafficPoses)
        {
            var (distance,lateral)=obj.StateAt(vm.VirtualTime,vm.EgoTravel);
            // Ego front bumper is at z = -2.2; bodies are modelled around their own origin.
            pose.OffsetX=lateral;pose.OffsetZ=obj.Kind=="Pedestrian"?-2.2-distance-0.16:-4.4-distance;
        }
        roadPose.OffsetZ=vm.EgoTravel%10;
        var model=vm.Bench.Model;
        radarVisual.Content=showRadar&&model.RadarValid?radar:null;
        string target=model.Current.TargetDistance<=model.Parameters.SensorRange?$"target {model.Current.Target} at {model.Current.TargetDistance:F1} m":"no target";
        string crash=model.Collided?$" | COLLISION with {model.CollisionWith} at {model.ImpactSpeed*3.6:F1} km/h":"";
        telemetry.Text=$"{vm.RunState} | t={vm.VirtualTime:F2} s | Ego {vm.EgoKph:F1} km/h | Gap {vm.Gap:F1} m | {vm.Mode} | {target}{crash}\nScenario: {vm.ScenarioName} ({trafficPoses.Count} traffic object(s) in the model) | Camera: {new[]{"Chase","Driver","Overhead"}[cameraMode]} | pose updates at 10 Hz; radar cone illustrative";
        telemetry.Foreground=model.Collided?Brushes.DarkRed:Brushes.Black;
    }

    public IEnumerable<string> RunSelfCheck()
    {
        if(vm==null) throw new InvalidOperationException("View not attached.");
        LoadScenario("Pedestrian crossing");
        vm.Bench.Run(4);
        vm.RefreshAll();
        Refresh();
        yield return $"crossing scenario: {trafficPoses.Count} model object(s); mode={vm.Mode}; {telemetry.Text.Split('\n')[0]}";
        if(trafficPoses.Count!=1) throw new InvalidOperationException("Scenario traffic was not rendered.");
        SetCamera(2); Refresh();
        yield return "overhead camera";
        SetCamera(0); Refresh();
    }

    static string Number(double value)=>value.ToString("G",CultureInfo.InvariantCulture);
    static bool Parse(string text,out double value)=>double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out value)&&double.IsFinite(value);
    static bool Valid(SceneSpec? s)=>s!=null&&!string.IsNullOrWhiteSpace(s.Name)&&s.Name.Length<=80
        &&s.Kind is ("Car" or "Pedestrian" or "Cone" or "Traffic light")
        &&s.Binding is ("Fixed" or "Following gap" or "Ego travel")
        &&double.IsFinite(s.X)&&Math.Abs(s.X)<=1000&&double.IsFinite(s.Z)&&Math.Abs(s.Z)<=10000
        &&double.IsFinite(s.Heading)&&Math.Abs(s.Heading)<=3600&&double.IsFinite(s.Gain)&&Math.Abs(s.Gain)<=100
        &&double.IsFinite(s.Vx)&&Math.Abs(s.Vx)<=100&&double.IsFinite(s.Vz)&&Math.Abs(s.Vz)<=100
        &&double.IsFinite(s.Start)&&s.Start>=0&&s.Start<=3600
        &&double.IsFinite(s.Duration)&&s.Duration>=0&&s.Duration<=3600;
    void Insert(string kind)
    {
        if(entries.Count>=100){objectStatus.Text="Maximum 100 scene objects.";return;}
        AddEntry(new SceneSpec($"{kind} {entries.Count+1}",kind,0,-20-entries.Count*6,0,"Fixed",0));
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
    void UpdatePose(SceneEntry entry)
    {
        var spec=entry.Spec;
        double signal=spec.Binding switch {"Following gap"=>vm?.Gap??0,"Ego travel"=>vm?.EgoTravel??0,_=>0};
        var position=SceneMotion.Position(spec.X,spec.Z,signal,spec.Gain,vm?.VirtualTime??0,spec.Start,spec.Duration,spec.Vx,spec.Vz);
        entry.Pose.OffsetX=position.X;entry.Pose.OffsetZ=position.Z;
    }
    void ShowProperties()
    {
        int i=explorer.SelectedIndex;
        if(i<0||i>=entries.Count){nameBox.Text=xBox.Text=zBox.Text=headingBox.Text=gainBox.Text=vxBox.Text=vzBox.Text=startBox.Text=durationBox.Text="";bindingBox.SelectedIndex=-1;return;}
        var s=entries[i].Spec;
        nameBox.Text=s.Name;xBox.Text=Number(s.X);zBox.Text=Number(s.Z);headingBox.Text=Number(s.Heading);
        gainBox.Text=Number(s.Gain);bindingBox.SelectedItem=s.Binding;
        vxBox.Text=Number(s.Vx);vzBox.Text=Number(s.Vz);startBox.Text=Number(s.Start);durationBox.Text=Number(s.Duration);
        objectStatus.Text=$"{s.Kind}: visualization only; edits do not change ADAS physics.";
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
