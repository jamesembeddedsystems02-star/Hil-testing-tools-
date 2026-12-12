using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Hil.Desktop;

// Original procedural geometry; visualization only, not a sensor or vehicle dynamics engine.
public sealed class MotionView : UserControl
{
    readonly Viewport3D viewport = new();
    readonly PerspectiveCamera camera = new() { FieldOfView=65, NearPlaneDistance=0.1, FarPlaneDistance=500 };
    readonly TranslateTransform3D leadPose = new(), roadPose = new();
    readonly Model3DGroup radar = new();
    readonly ModelVisual3D radarVisual = new();
    readonly TextBlock telemetry = new() { Margin=new Thickness(8), TextWrapping=TextWrapping.Wrap };
    WorkbenchViewModel? vm;
    int cameraMode;
    bool showRadar=true;

    public MotionView()
    {
        var root=new DockPanel();
        var bar=new WrapPanel { Margin=new Thickness(4) };
        void Button(string caption, Action action) {
            var b=new Button { Content=caption, Margin=new Thickness(3), Padding=new Thickness(9,5,9,5) };
            b.Click+=(_,_)=>action(); bar.Children.Add(b);
        }
        Button("Chase",()=>SetCamera(0)); Button("Driver",()=>SetCamera(1));
        Button("Overhead",()=>SetCamera(2)); Button("Radar overlay",()=>{showRadar=!showRadar; Refresh();});
        Button("Run",()=>vm?.Start.Execute(null)); Button("Stop / pause",()=>vm?.Stop.Execute(null));
        Button("Reset",()=>vm?.Reset.Execute(null));
        DockPanel.SetDock(bar,Dock.Top);root.Children.Add(bar);
        DockPanel.SetDock(telemetry,Dock.Bottom);root.Children.Add(telemetry);
        viewport.Camera=camera;
        var sky=new Border { Background=new SolidColorBrush(Color.FromRgb(155,194,218)), Child=viewport, MinHeight=230 };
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
        var lead=Car(Colors.OrangeRed); lead.Transform=leadPose; world.Children.Add(lead);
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
        Item("Run simulation",()=>vm?.Start.Execute(null));Item("Pause simulation",()=>vm?.Stop.Execute(null));
        sky.ContextMenu=menu;
        Loaded+=(_,_)=>Attach(); Unloaded+=(_,_)=>Detach(); DataContextChanged+=(_,_)=>{if(IsLoaded) Attach();};
        SetCamera(0);
    }

    void Attach(){Detach();vm=DataContext as WorkbenchViewModel;if(vm!=null)vm.PropertyChanged+=Changed;Refresh();}
    void Detach(){if(vm!=null)vm.PropertyChanged-=Changed;vm=null;}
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
        leadPose.OffsetZ=-(vm.Gap+4.4);
        roadPose.OffsetZ=vm.EgoTravel%10;
        radarVisual.Content=showRadar&&vm.RadarValid?radar:null;
        telemetry.Text=$"{vm.RunState} | t={vm.VirtualTime:F2} s | Ego {vm.EgoKph:F1} km/h | Gap {vm.Gap:F1} m | {vm.Mode}\nCamera: {new[]{"Chase","Driver","Overhead"}[cameraMode]} | virtual pose updates at 10 Hz; radar cone illustrative";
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
