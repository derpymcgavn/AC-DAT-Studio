using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using DatReaderWriter.DBObjs;

namespace ACAssetTool;

internal sealed class ArmorWorldCatalogWindow : Window
{
    private readonly Engine engine;
    private readonly IReadOnlyList<ArmorWorldEntry> available;
    private readonly IReadOnlyList<MountRiderBody> bodies;
    private readonly uint? initialBody;
    private readonly TextBox search = new();
    private readonly ComboBox region = new();
    private readonly ListBox results = new() { DisplayMemberPath=nameof(ArmorWorldEntry.Name) };
    private readonly ComboBox body = new() { DisplayMemberPath=nameof(MountRiderBody.Name),MinWidth=175 };
    private readonly CheckBox worn = new() { Content="On player" };
    private readonly CheckBox includeClothing = new() { Content="Include clothing",IsChecked=true };
    private readonly TextBlock caption = new() { TextWrapping=TextWrapping.Wrap };
    private readonly TextBlock status = new() { TextWrapping=TextWrapping.Wrap };
    private readonly Button choose = new() { Content="Use as fitting reference" };
    private readonly Viewport3D view = new() { ClipToBounds=true };
    private readonly OrthographicCamera camera = new() { UpDirection=new(0,0,1),NearPlaneDistance=.01,FarPlaneDistance=200 };
    private readonly ModelVisual3D visual = new();
    private ClothingTable? table;
    private int matches;
    private bool updating,dragging;
    private Point dragPoint;
    private Point3D center;
    private double yaw=16,elevation=8,zoom=1,size=1;

    public ArmorWorldEntry? Chosen {get;private set;}
    public uint? ChosenBody {get;private set;}

    internal ArmorWorldCatalogWindow(Engine engine,uint? preferredBody=null)
    {
        this.engine=engine;
        initialBody=preferredBody;
        available=ArmorWorldCatalog.Available(engine);
        bodies=MountRiderBodies.Read(engine);
        Title="Armor WorldObj catalog";
        Width=1040;Height=730;MinWidth=760;MinHeight=540;
        StudioTheme.Apply(this);
        choose.Style=StudioTheme.PrimaryButton;
        Content=Layout();
        view.Camera=camera;
        view.Children.Add(visual);
        region.ItemsSource=new[]{"All regions"}.Concat(available.Select(entry=>entry.Region).Distinct().Order()).ToArray();
        region.SelectedIndex=0;
        search.ToolTip="Search armor names, WCIDs, Setup IDs or ClothingTable IDs";
        AutomationProperties.SetName(search,"Search armor catalog");
        search.TextChanged+=(_,_)=>RefreshResults();
        region.SelectionChanged+=(_,_)=>RefreshResults();
        includeClothing.Checked+=(_,_)=>RefreshResults();
        includeClothing.Unchecked+=(_,_)=>RefreshResults();
        results.SelectionChanged+=(_,_)=>SelectResult();
        worn.Checked+=(_,_)=>RefreshPreview();
        worn.Unchecked+=(_,_)=>RefreshPreview();
        body.SelectionChanged+=(_,_)=>RefreshPreview();
        choose.Click+=(_,_)=>ChooseResult();
        view.MouseLeftButtonDown+=(_,e)=>{dragPoint=e.GetPosition(view);dragging=view.CaptureMouse();};
        view.MouseLeftButtonUp+=(_,_)=>view.ReleaseMouseCapture();
        view.LostMouseCapture+=(_,_)=>dragging=false;
        view.MouseMove+=(_,e)=>
        {
            if(!dragging)return;
            Point next=e.GetPosition(view);
            yaw+=(next.X-dragPoint.X)*.45;
            elevation=Math.Clamp(elevation+(next.Y-dragPoint.Y)*.33,-72,72);
            dragPoint=next;Aim();
        };
        view.MouseWheel+=(_,e)=>{zoom=Math.Clamp(zoom*Math.Pow(.88,e.Delta/120d),.18,8);Aim();};
        view.SizeChanged+=(_,_)=>Aim();
        RefreshResults();
    }

    private FrameworkElement Layout()
    {
        var root=new Grid{Margin=new(14)};
        root.ColumnDefinitions.Add(new(){Width=new GridLength(310)});
        root.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        var side=new DockPanel{Margin=new(0,0,12,0)};
        root.Children.Add(side);
        var find=new StackPanel();
        DockPanel.SetDock(find,Dock.Top);
        side.Children.Add(find);
        find.Children.Add(Heading("Armor WorldObjs"));
        find.Children.Add(Label("Search name or ID"));
        find.Children.Add(search);
        find.Children.Add(Label("Equipment region"));
        find.Children.Add(region);
        find.Children.Add(includeClothing);
        var browse=new WrapPanel{Margin=new(0,7,0,7)};
        browse.Children.Add(Click("Previous",()=>Step(-1)));
        browse.Children.Add(Click("Next",()=>Step(1)));
        find.Children.Add(browse);
        VirtualizingStackPanel.SetIsVirtualizing(results,true);
        VirtualizingStackPanel.SetVirtualizationMode(results,VirtualizationMode.Recycling);
        side.Children.Add(results);

        var right=new DockPanel();
        Grid.SetColumn(right,1);root.Children.Add(right);
        var controls=new WrapPanel();
        DockPanel.SetDock(controls,Dock.Top);right.Children.Add(controls);
        controls.Children.Add(worn);
        controls.Children.Add(body);
        controls.Children.Add(Click("Front",()=>{yaw=0;elevation=8;Aim();}));
        controls.Children.Add(Click("Side",()=>{yaw=90;elevation=8;Aim();}));
        controls.Children.Add(Click("Back",()=>{yaw=180;elevation=8;Aim();}));
        var info=new StackPanel{Margin=new(0,9,0,0)};
        DockPanel.SetDock(info,Dock.Bottom);right.Children.Add(info);
        info.Children.Add(caption);info.Children.Add(status);
        choose.HorizontalAlignment=HorizontalAlignment.Left;choose.Margin=new(0,8,0,0);info.Children.Add(choose);
        right.Children.Add(new Border{Child=view,Background=StudioTheme.Brush("Panel"),CornerRadius=new(7)});
        return root;
    }

    private void RefreshResults()
    {
        uint? prior=(results.SelectedItem as ArmorWorldEntry)?.Wcid;
        var found=ArmorWorldCatalog.Find(available,search.Text,region.SelectedIndex<=0?null:region.SelectedItem as string,includeClothing.IsChecked==true);
        matches=found.Length;
        updating=true;
        results.ItemsSource=found;
        results.SelectedItem=found.FirstOrDefault(entry=>entry.Wcid==prior)??found.FirstOrDefault();
        updating=false;
        SelectResult();
    }

    private void Step(int delta)
    {
        if(matches==0)return;
        results.SelectedIndex=(results.SelectedIndex+delta+matches)%matches;
        results.ScrollIntoView(results.SelectedItem);
    }

    private void SelectResult()
    {
        if(updating)return;
        updating=true;
        try
        {
            uint? prior=(body.SelectedItem as MountRiderBody)?.SetupId??initialBody;
            table=results.SelectedItem is ArmorWorldEntry entry?ArmorWorldCatalog.GetClothing(engine,entry):null;
            var supported=ArmorWorldCatalog.WornBodies(table,bodies);
            worn.IsEnabled=choose.IsEnabled=supported.Count>0;
            body.ItemsSource=supported;
            body.SelectedItem=supported.FirstOrDefault(candidate=>candidate.SetupId==prior)??supported.FirstOrDefault();
        }
        catch(Exception ex)
        {
            table=null;body.ItemsSource=null;worn.IsEnabled=choose.IsEnabled=false;
            status.Text=ex.GetBaseException().Message;
        }
        finally{updating=false;}
        RefreshPreview();
    }

    private void ChooseResult()
    {
        if(results.SelectedItem is not ArmorWorldEntry entry||body.SelectedItem is not MountRiderBody target)return;
        Chosen=entry;
        ChosenBody=target.SetupId;
        DialogResult=true;
    }

    private void RefreshPreview()
    {
        if(updating)return;
        body.IsEnabled=worn.IsChecked==true&&body.Items.Count>0;
        if(results.SelectedItem is not ArmorWorldEntry entry)
        {
            visual.Content=null;caption.Text="No armor matches the current search.";status.Text="";return;
        }
        uint? target=body.IsEnabled?(body.SelectedItem as MountRiderBody)?.SetupId:null;
        caption.Text=$"{results.SelectedIndex+1:N0} / {matches:N0}   ·   {entry.Name}   ·   WCID {entry.Wcid}";
        try
        {
            var preview=ArmorWorldCatalog.Preview(engine,entry,table,target);
            var bounds=preview.Model.Bounds;
            if(bounds.IsEmpty)throw new InvalidDataException("This record has no visible mesh.");
            visual.Content=preview.Model;
            center=new Point3D(bounds.X+bounds.SizeX*.5,bounds.Y+bounds.SizeY*.5,bounds.Z+bounds.SizeZ*.5);
            size=Math.Max(.035,Math.Max(bounds.SizeZ,Math.Max(bounds.SizeX,bounds.SizeY)))*1.23;
            zoom=1;Aim();
            string place=target.HasValue?$"Player {target:X8}":$"WorldObj {entry.SetupId:X8}";
            string cbe=entry.ClothingId==0?"":$"   ·   Clothing {entry.ClothingId:X8}";
            string variants=entry.Variants>1?$"   ·   {entry.Variants} same-name variants":"";
            status.Text=place+cbe+variants;
        }
        catch(Exception ex)
        {
            visual.Content=null;
            status.Text=ex.GetBaseException().Message;
        }
    }

    private void Aim()
    {
        double angle=yaw*Math.PI/180,pitch=elevation*Math.PI/180;
        var offset=new Vector3D(-Math.Sin(angle)*Math.Cos(pitch),Math.Cos(angle)*Math.Cos(pitch),Math.Sin(pitch))*Math.Max(3,size*3);
        camera.Position=center+offset;camera.LookDirection=-offset;
        camera.Width=size*zoom*Math.Max(1,view.ActualWidth/Math.Max(1,view.ActualHeight));
    }

    private static TextBlock Label(string value)=>new(){Text=value,Margin=new(0,6,0,3),Foreground=StudioTheme.Brush("Muted")};
    private static TextBlock Heading(string value)=>new(){Text=value,FontSize=19,FontWeight=FontWeights.SemiBold};
    private static Button Click(string value,Action action)
    {
        var button=new Button{Content=value,Margin=new(0,2,6,2)};
        button.Click+=(_,_)=>action();
        return button;
    }

    internal static void Verify(string source,string output)
    {
        Directory.CreateDirectory(output);
        using var engine=new Engine(source);
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        RenderOptions.ProcessRenderMode=RenderMode.SoftwareOnly;
        var window=new ArmorWorldCatalogWindow(engine,0x02000001);
        var checkNames=new List<string>();
        try
        {
            Check(window.matches>1000,"Bundled world armor list binds to the source DATs");
            window.search.Text="chainmail";
            Check(window.matches>=13&&window.visual.Content!=null,"Named filter and ground model preview");
            int first=window.results.SelectedIndex;
            window.Step(1);
            Check(window.results.SelectedIndex!=first&&window.visual.Content!=null,"Next cycles the world model");
            window.Step(-1);
            Check(window.results.SelectedIndex==first,"Previous reverses the browse order");
            window.search.Text="Olthoi Fighter Sleeves";
            var entry=window.results.SelectedItem as ArmorWorldEntry;
            Check(entry?.Wcid==24268&&window.visual.Content!=null,"Search finds the exact Olthoi Fighter WorldObj");
            Check(window.body.Items.Cast<MountRiderBody>().Any(row=>row.Key=="human-male")
                &&!window.body.Items.Cast<MountRiderBody>().Any(row=>row.Key=="lugian-male"),"Empty Lugian route is not presented as compatible");
            window.worn.IsChecked=true;
            Check(window.visual.Content!=null&&window.status.Text.StartsWith("Player"),"Worn mode uses the selected player route");
            window.includeClothing.IsChecked=false;
            const string robe="Empowered Robe of the Perfect Light";
            window.search.Text=robe;
            Check(window.matches==0,"Armor-only filter hides clothing items");
            window.includeClothing.IsChecked=true;
            Check(window.results.SelectedItem is ArmorWorldEntry gown&&gown.Name==robe&&window.visual.Content!=null,
                "Clothing filter exposes a verified robe and its wearable model");
            window.search.Text="49626";
            Check(window.results.SelectedItem is ArmorWorldEntry shadow&&shadow.Name=="Shadow Pauldrons","WCID search");
            var donor=ArmorProjects.GetWorldDonor(engine,0x1000084A,49626);
            Check(donor!=null&&donor.Routes.Any(route=>route.SetupId==0x02000001&&route.Parts.Count==2),"Catalog entry resolves as a legal Armor Builder reference");
            var doc=ArmorGeometry.Create(engine,0x02000001);
            ArmorGeometry.ImportNativeExample(engine,doc,donor!.ClothingTableId);
            Check(doc.Triangles.Count>0&&doc.Assignments.All(row=>row.PartIndex is 10 or 13),"Native donor loads through the fitting workflow with exact body slots");
            var content=(FrameworkElement)window.Content;
            window.Content=null;
            var surface=new Border{Child=content,Background=StudioTheme.Brush("WindowBg"),Width=1040,Height=680};
            StudioTheme.ApplyTo(surface);
            surface.Measure(new Size(1040,680));surface.Arrange(new Rect(0,0,1040,680));surface.UpdateLayout();
            var png=new PngBitmapEncoder();
            var bitmap=new RenderTargetBitmap(1040,680,96,96,PixelFormats.Pbgra32);
            bitmap.Render(surface);png.Frames.Add(BitmapFrame.Create(bitmap));
            using(var file=File.Create(Path.Combine(output,"Armor-WorldObj-Catalog.png")))png.Save(file);
            JsonFiles.Write(Path.Combine(output,"armor-world-catalog-check.json"),new
            {
                Passed=true,Source=source,Available=window.available.Count,Armor=window.available.Count(item=>item.IsArmor),
                Clothing=window.available.Count(item=>!item.IsArmor),Checks=checkNames
            });
            Console.WriteLine($"Armor catalog verified {checkNames.Count} checks on {window.available.Count} records.");
        }
        finally{window.Close();app.Shutdown();}

        void Check(bool ok,string name)
        {
            if(!ok)throw new InvalidDataException("Armor catalog check failed: "+name);
            checkNames.Add(name);
        }
    }
}
