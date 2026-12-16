using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using DatReaderWriter.DBObjs;
using Animation=DatReaderWriter.DBObjs.Animation;

namespace ACAssetTool;

/// <summary>A per-body fitting workspace. Editing never writes source DATs.</summary>
public sealed class ArmorBuilderWindow:Window
{
    private sealed record Choice(int Index,string Name){public override string ToString()=>Name;}
    private sealed record ClipChoice(uint Id,string Name,int Low=0,int High=-1,double Rate=20,bool Reverse=false){public override string ToString()=>Name;}
    private sealed record PaletteChoice(uint Id,string Name){public override string ToString()=>Name;}
    private sealed record FaceRow(int Id,string Material,string Group,string Part,string Review);
    private sealed class UiSession
    {
        public uint DonorClothingTableId{get;set;}
        public uint WorldReferenceWcid{get;set;}
        public bool MixedNativeParts{get;set;}
        public int PainterUndoLevels{get;set;}=30;
        public Dictionary<int,ArmorPaletteInput> PaletteByMaterial{get;set;}=[];
    }
    private readonly string sourceDirectory;
    private readonly string? initialSession;
    private readonly uint? preferredSetup;
    private Engine? engine;
    private ArmorBuilderDocument? document;
    private List<ArmorDonor> donorCatalog=[];
    private readonly Dictionary<uint,ArmorBuilderDocument> bodyDrafts=[];
    private readonly Dictionary<int,Model3DGroup> nativeModels=[],armorModels=[];
    private readonly Dictionary<int,ArmorPaletteInput> paletteInputs=[];
    private readonly Dictionary<int,PaletteAdapterResult> paletteConversions=[];
    private readonly Dictionary<int,PixelImage> palettePixels=[];
    private PaletteAdapterPreset? palettePreset;
    private uint palettePresetId;
    private int painterUndoLevels=30;
    private readonly StackPanel paletteControls=new();
    private readonly ComboBox colorTemplate=new(){DisplayMemberPath="Name"};
    private readonly Slider colorShade=new(){Minimum=0,Maximum=1,Value=.5,TickFrequency=.01,IsSnapToTickEnabled=true};
    private readonly TextBlock colorShadeLabel=Help("Shade 0.50");
    private readonly DispatcherTimer colorDelay=new(){Interval=TimeSpan.FromMilliseconds(200)};
    private Setup? previewRig;
    private Animation? previewClip;
    private Model3DGroup? unassignedModel;
    private readonly List<Button> buttons=[];
    private readonly List<Button> textureButtons=[];
    private readonly Viewport3D view=new(){ClipToBounds=true};
    private readonly Model3DGroup scene=new();
    private readonly OrthographicCamera camera=new(){UpDirection=new(0,0,1),NearPlaneDistance=.01,FarPlaneDistance=100};
    private readonly ComboBox family=new(),donor=new(){DisplayMemberPath="Name"},target=new(){DisplayMemberPath="Label"},part=new(){DisplayMemberPath="Name"},clips=new(){DisplayMemberPath="Name"};
    private readonly TextBlock modelLabel=Help("Open an OBJ or Meshy ZIP, or try a native clothing example."),summary=Help("Choose a clothing reference to begin."),status=Help("Source DATs are read-only."),selectionLabel=Help("Select triangles below, then choose their body part."),poseLabel=Help("Stored native animation"),sessionLabel=Help("Unsaved fitting session"),exportLabel=Help("Export makes a separate clothing project. Build DAT copies in Studio after review.");
    private readonly StackPanel textures=new();
    private readonly CheckBox underlay=new(){Content="Keep native body beneath armor",IsChecked=true},showReview=new(){Content="Show only triangles needing review"};
    private readonly TextBox faceFilter=new(){ToolTip="Filter by triangle number, material, group, body part or review note"};
    private readonly DataGrid triangles=new(){AutoGenerateColumns=false,IsReadOnly=true,SelectionMode=DataGridSelectionMode.Extended,SelectionUnit=DataGridSelectionUnit.FullRow,CanUserAddRows=false,CanUserDeleteRows=false,EnableRowVirtualization=true,EnableColumnVirtualization=true,HeadersVisibility=DataGridHeadersVisibility.Column,Background=StudioTheme.Brush("Panel"),Foreground=StudioTheme.Brush("Text"),RowBackground=StudioTheme.Brush("Panel"),AlternatingRowBackground=StudioTheme.Brush("PanelRaised"),BorderThickness=new(0)};
    private readonly TextBox scale=Number("1"),moveX=Number("0"),moveY=Number("0"),moveZ=Number("0"),rotateX=Number("0"),rotateY=Number("0"),rotateZ=Number("0");
    private readonly TextBox partScale=Number("1"),partX=Number("0"),partY=Number("0"),partZ=Number("0");
    private readonly Slider timeline=new(){Minimum=0,Maximum=0,IsSnapToTickEnabled=true,TickFrequency=1};
    private readonly Button play=new(){Content="Pause",Margin=new(3),Padding=new(12,6,12,6)};
    private readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(33)};
    private readonly Stopwatch clock=Stopwatch.StartNew();
    private double lastTime,playbackPosition,yaw=25,elevation=12,viewWidth=2.4;
    private Vector3 center=new(0,0,1);
    private Point dragStart;
    private bool dragging,playing=true,loading,busy,dirty,disposed,captureMode;
    private string? sessionPath;
    private int currentFrame,frameCount=1;
    private int previewLow,previewHigh;
    private double previewRate=20;
    private bool previewReverse;
    private uint previewAnimationId,activeDonorId;
    private readonly Dictionary<(uint Setup,uint Donor),Dictionary<int,ArmorPaletteInput>> paletteDrafts=[];
    private List<FaceRow> rows=[];
    public string? ProjectFolder{get;private set;}

    public ArmorBuilderWindow(string sourceDirectory,string? sessionPath=null,uint? preferredSetup=null)
    {
        this.sourceDirectory=Path.GetFullPath(sourceDirectory);initialSession=sessionPath;this.preferredSetup=preferredSetup;
        Title="Armor Builder — AC DAT Studio";Width=1440;Height=960;MinWidth=1120;MinHeight=760;StudioTheme.Apply(this);
        var root=new DockPanel{Margin=new(14)};Content=root;
        var header=new DockPanel{Margin=new(0,0,0,10)};DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};DockPanel.SetDock(actions,Dock.Right);header.Children.Add(actions);
        actions.Children.Add(Button("Open model…",OpenModel,true));actions.Children.Add(Button("Load session…",LoadSession));actions.Children.Add(Button("Save session…",SaveSession));
        var title=new StackPanel();header.Children.Add(title);title.Children.Add(new TextBlock{Text="Armor Builder",FontSize=25,FontWeight=FontWeights.SemiBold});title.Children.Add(Help("Import → fit one body → check movement → export a clothing project"));
        var footer=new StackPanel();DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);footer.Children.Add(status);footer.Children.Add(sessionLabel);
        var workspace=new Grid();workspace.ColumnDefinitions.Add(new(){Width=new GridLength(330)});workspace.ColumnDefinitions.Add(new(){Width=new GridLength(12)});workspace.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star),MinWidth=500});root.Children.Add(workspace);
        var controls=new StackPanel{Margin=new(0,0,8,0)};workspace.Children.Add(new ScrollViewer{Content=controls,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        controls.Children.Add(Heading("1. Choose a reference and body"));controls.Children.Add(Help("The reference supplies the clothing slot and native color rules. Each body has its own fitting draft."));controls.Children.Add(Button("Browse armor WorldObjs…",BrowseWorldArmor));controls.Children.Add(Label("Clothing family",family));controls.Children.Add(Label("Native clothing reference",donor));controls.Children.Add(Label("Fit this body",target));controls.Children.Add(Button("Load native clothing example",LoadExample));controls.Children.Add(Button("Export body reference for modeling…",ExportMannequin));
        controls.Children.Add(Button("Add or replace parts from catalog…",AddPainterParts));
        controls.Children.Add(Heading("2. Fit your model"));controls.Children.Add(modelLabel);controls.Children.Add(Button("Fit size and center to reference",FitToReference));
        controls.Children.Add(new Expander{Header="Move, turn and resize the whole model",Margin=new(0,6,0,5),Content=FitControls()});
        controls.Children.Add(Button("Suggest body-part assignments",Suggest));controls.Children.Add(Help("Suggestions split triangles between rigid body parts. Review joins at shoulders, elbows, hips and knees while the body moves."));controls.Children.Add(underlay);controls.Children.Add(Help("On: retain skin beneath your model; check for intersections. Off: replace each assigned native part entirely; uncovered areas can disappear."));
        controls.Children.Add(Heading("3. Assign and adjust pieces"));controls.Children.Add(part);controls.Children.Add(Button("Assign selected triangles to this part",Assign));controls.Children.Add(Button("Select triangles on this part",SelectPart));controls.Children.Add(selectionLabel);
        var perPart=new StackPanel();perPart.Children.Add(Row("Size",partScale));perPart.Children.Add(Triple("Move (meters)",partX,partY,partZ));perPart.Children.Add(Button("Apply adjustment to this piece",AdjustPart));perPart.Children.Add(Button("Reset this piece adjustment",ResetPart));controls.Children.Add(new Expander{Header="Adjust selected body piece",Content=perPart,Margin=new(0,6,0,0)});
        controls.Children.Add(Heading("4. Textures and native colors"));controls.Children.Add(textures);paletteControls.Children.Add(Label("Preview Amuli color",colorTemplate));paletteControls.Children.Add(colorShade);paletteControls.Children.Add(colorShadeLabel);paletteControls.Children.Add(Button("Update native color preview",UpdatePalettePreview));controls.Children.Add(paletteControls);controls.Children.Add(Button("Open native palette adapter",OpenPaletteAdapter));controls.Children.Add(Help("For optional Amuli recoloring, import a region mask made in the palette adapter for each texture. Convert once, then preview the same native pixels with Pal and Shade. Original PNGs remain unchanged."));
        controls.Children.Add(Button("Lock fit & paint…",OpenPainter,true));
        controls.Children.Add(Heading("5. Save a clothing project"));controls.Children.Add(summary);controls.Children.Add(Button("Export clothing project…",ExportProject,true));controls.Children.Add(exportLabel);
        var right=new Grid();right.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star),MinHeight=310});right.RowDefinitions.Add(new(){Height=new GridLength(235),MinHeight=170});Grid.SetColumn(right,2);workspace.Children.Add(right);
        var preview=new DockPanel();right.Children.Add(preview);var tools=new WrapPanel{Margin=new(2,0,0,5)};DockPanel.SetDock(tools,Dock.Top);preview.Children.Add(tools);
        foreach(var item in new[]{("Front",0d),("Diagonal",25d),("Side",90d),("Back",180d)})tools.Children.Add(Button(item.Item1,()=>{yaw=item.Item2;UpdateCamera();return Task.CompletedTask;}));tools.Children.Add(Button("Fit view",()=>{FitCamera();return Task.CompletedTask;}));tools.Children.Add(Help("Drag to orbit · wheel to zoom"));
        var animation=new StackPanel();DockPanel.SetDock(animation,Dock.Bottom);preview.Children.Add(animation);var bar=new DockPanel();bar.Children.Add(play);var find=Button("Find native animations",FindClips);DockPanel.SetDock(find,Dock.Right);bar.Children.Add(find);bar.Children.Add(clips);animation.Children.Add(bar);animation.Children.Add(timeline);animation.Children.Add(poseLabel);
        view.Camera=camera;view.Children.Add(new ModelVisual3D{Content=scene});preview.Children.Add(new Border{Background=new SolidColorBrush(Color.FromRgb(31,40,54)),BorderBrush=StudioTheme.Brush("Border"),BorderThickness=new(1),CornerRadius=new(8),Child=view});
        var assignmentPanel=new DockPanel{Margin=new(0,9,0,0)};Grid.SetRow(assignmentPanel,1);right.Children.Add(assignmentPanel);var search=new DockPanel{Margin=new(0,0,0,5)};DockPanel.SetDock(search,Dock.Top);assignmentPanel.Children.Add(search);DockPanel.SetDock(showReview,Dock.Right);search.Children.Add(showReview);search.Children.Add(faceFilter);assignmentPanel.Children.Add(triangles);
        foreach(var column in new[]{("Triangle","Id",65d),("Material","Material",130d),("Group","Group",150d),("Body part","Part",180d),("Review","Review",200d)})triangles.Columns.Add(new DataGridTextColumn{Header=column.Item1,Binding=new Binding(column.Item2),Width=new DataGridLength(column.Item3)});
        var headerStyle=new Style(typeof(DataGridColumnHeader));headerStyle.Setters.Add(new Setter(Control.BackgroundProperty,StudioTheme.Brush("PanelRaised")));headerStyle.Setters.Add(new Setter(Control.ForegroundProperty,StudioTheme.Brush("Text")));headerStyle.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(7,6,7,6)));triangles.ColumnHeaderStyle=headerStyle;
        var cellStyle=new Style(typeof(DataGridCell));cellStyle.Setters.Add(new Setter(Control.ForegroundProperty,StudioTheme.Brush("Text")));triangles.CellStyle=cellStyle;
        var rowStyle=new Style(typeof(DataGridRow));rowStyle.Setters.Add(new Setter(Control.ForegroundProperty,StudioTheme.Brush("Text")));triangles.RowStyle=rowStyle;
        var textStyle=new Style(typeof(TextBlock));textStyle.Setters.Add(new Setter(TextBlock.ForegroundProperty,StudioTheme.Brush("Text")));foreach(var column in triangles.Columns.OfType<DataGridTextColumn>())column.ElementStyle=textStyle;
        family.SelectionChanged+=async(_,_)=>{if(!loading)await Guard(()=>{SetDonorChoices();return Task.CompletedTask;});};donor.SelectionChanged+=async(_,_)=>{if(!loading)await Guard(()=>{SetTargetChoices();return Task.CompletedTask;});};target.SelectionChanged+=async(_,_)=>{if(!loading)await Guard(()=>{ChangeTarget();return Task.CompletedTask;});};
        underlay.Checked+=(_,_)=>ChangeUnderlay();underlay.Unchecked+=(_,_)=>ChangeUnderlay();faceFilter.TextChanged+=(_,_)=>FilterRows();showReview.Checked+=(_,_)=>FilterRows();showReview.Unchecked+=(_,_)=>FilterRows();triangles.SelectionChanged+=(_,_)=>selectionLabel.Text=$"{triangles.SelectedItems.Count:N0} selected triangles";
        clips.SelectionChanged+=(_,_)=>{if(loading||document==null||clips.SelectedItem is not ClipChoice c)return;try{previewAnimationId=c.Id;currentFrame=0;playbackPosition=0;ConfigureFrameCount();DrawFrame();}catch(Exception ex){status.Text=ex.Message;}};
        timeline.ValueChanged+=(_,_)=>{if(loading||busy)return;currentFrame=(int)timeline.Value;playbackPosition=previewReverse?previewHigh-currentFrame:currentFrame-previewLow;DrawFrame();};play.Click+=(_,_)=>{playing=!playing;play.Content=playing?"Pause":"Play";lastTime=clock.Elapsed.TotalSeconds;};timer.Tick+=(_,_)=>Tick();
        colorTemplate.SelectionChanged+=(_,_)=>QueueColorPreview();colorShade.ValueChanged+=(_,_)=>{colorShadeLabel.Text=$"Shade {colorShade.Value:0.00}";QueueColorPreview();};colorDelay.Tick+=async(_,_)=>{colorDelay.Stop();await Guard(UpdatePalettePreview);};
        view.MouseLeftButtonDown+=(_,e)=>{dragStart=e.GetPosition(view);dragging=true;view.CaptureMouse();};view.MouseLeftButtonUp+=(_,_)=>{dragging=false;view.ReleaseMouseCapture();};view.MouseMove+=(_,e)=>{if(!dragging)return;var p=e.GetPosition(view);yaw+=(p.X-dragStart.X)*.5;elevation=Math.Clamp(elevation+(p.Y-dragStart.Y)*.3,-55,70);dragStart=p;UpdateCamera();};view.MouseWheel+=(_,e)=>{viewWidth=Math.Clamp(viewWidth*Math.Pow(.9,e.Delta/120d),.05,100);UpdateCamera();};view.SizeChanged+=(_,_)=>UpdateCamera();
        Loaded+=async(_,_)=>{if(!captureMode)await Guard(Initialize);};Closing+=(_,e)=>{if(busy){e.Cancel=true;return;}if(!captureMode&&dirty){var answer=MessageBox.Show(this,"Save this body's fitting session before closing?","Armor Builder",MessageBoxButton.YesNoCancel,MessageBoxImage.Question);if(answer==MessageBoxResult.Cancel)e.Cancel=true;else if(answer==MessageBoxResult.Yes&&!SaveSessionNow())e.Cancel=true;}};Closed+=(_,_)=>DisposeWorkspace();
    }
    private FrameworkElement FitControls(){var p=new StackPanel();p.Children.Add(Help("Apply these adjustments to the current fit. X / Y / Z use native AC axes; Z points upward."));p.Children.Add(Row("Size multiplier",scale));p.Children.Add(Triple("Turn (degrees)",rotateX,rotateY,rotateZ));p.Children.Add(Triple("Move (meters)",moveX,moveY,moveZ));p.Children.Add(Button("Apply whole-model adjustment",AdjustModel));return p;}
    private static TextBox Number(string value)=>new(){Text=value,MinWidth=68,Margin=new(0,2,5,2)};
    private static TextBlock Help(string text)=>new(){Text=text,Foreground=StudioTheme.Brush("Muted"),TextWrapping=TextWrapping.Wrap,FontSize=12,Margin=new(0,4,0,5)};
    private static TextBlock Heading(string text)=>new(){Text=text,FontWeight=FontWeights.SemiBold,FontSize=16,Margin=new(0,14,0,7)};
    private static FrameworkElement Label(string text,FrameworkElement child){var p=new StackPanel();p.Children.Add(Help(text));p.Children.Add(child);return p;}
    private static FrameworkElement Row(string text,FrameworkElement child)=>Label(text,child);
    private static FrameworkElement Triple(string text,params TextBox[] boxes){var p=new StackPanel();p.Children.Add(Help(text));var g=new UniformGrid{Columns=3};foreach(var box in boxes)g.Children.Add(box);p.Children.Add(g);return p;}
    private Button Button(string text,Func<Task> action,bool primary=false){var b=new Button{Content=text,Margin=new(0,3,5,3),Padding=new(9,6,9,6)};AutomationProperties.SetName(b,text);if(primary)b.Style=StudioTheme.PrimaryButton;b.Click+=async(_,_)=>await Guard(action);buttons.Add(b);return b;}
    private async Task Guard(Func<Task> work){if(busy||disposed)return;try{await work();}catch(Exception ex){status.Text=ex.GetBaseException().Message;MessageBox.Show(this,status.Text,"Armor Builder",MessageBoxButton.OK,MessageBoxImage.Error);}}
    private async Task Work(Action action){busy=true;foreach(var b in buttons)b.IsEnabled=false;try{await Dispatcher.Yield(DispatcherPriority.Background);action();}finally{busy=false;foreach(var b in buttons)b.IsEnabled=true;}}
    private async Task Compute(Action action){busy=true;foreach(var b in buttons)b.IsEnabled=false;family.IsEnabled=donor.IsEnabled=target.IsEnabled=part.IsEnabled=clips.IsEnabled=underlay.IsEnabled=timeline.IsEnabled=colorTemplate.IsEnabled=colorShade.IsEnabled=false;try{await Task.Run(action);}finally{busy=false;foreach(var b in buttons)b.IsEnabled=true;family.IsEnabled=donor.IsEnabled=target.IsEnabled=part.IsEnabled=clips.IsEnabled=underlay.IsEnabled=timeline.IsEnabled=colorTemplate.IsEnabled=colorShade.IsEnabled=true;}}
    private async Task Initialize(){await Work(()=>{engine=new Engine(sourceDirectory);donorCatalog=ArmorProjects.GetDonors(engine).ToList();if(donorCatalog.Count==0)throw new InvalidDataException("This DAT source has no supported native armor references.");loading=true;family.ItemsSource=donorCatalog.Select(d=>d.Family).Distinct().Order().ToArray();family.SelectedIndex=0;loading=false;SetDonorChoices();if(initialSession!=null)LoadSessionPath(initialSession);});lastTime=clock.Elapsed.TotalSeconds;timer.Start();}
    private Task BrowseWorldArmor()
    {
        if(engine==null)return Task.CompletedTask;
        bool wasPlaying=playing;
        playing=false;
        var window=new ArmorWorldCatalogWindow(engine,document?.SetupId??preferredSetup){Owner=this};
        try
        {
            if(window.ShowDialog()!=true||window.Chosen is not ArmorWorldEntry chosen)return Task.CompletedTask;
            var reference=ArmorProjects.GetWorldDonor(engine,chosen.ClothingId,chosen.Wcid)
                ??throw new InvalidDataException("This world object has no supported player armor route.");
            AddWorldReference(reference,window.ChosenBody);
            status.Text=$"{reference.Name} loaded as the fitting reference. Use Load native clothing example to put it on the body.";
        }
        finally{playing=wasPlaying;lastTime=clock.Elapsed.TotalSeconds;}
        return Task.CompletedTask;
    }
    private void AddWorldReference(ArmorDonor reference,uint? setup)
    {
        donorCatalog.RemoveAll(item=>item.Family==reference.Family&&item.ClothingTableId==reference.ClothingTableId);
        donorCatalog.Add(reference);
        loading=true;
        try
        {
            family.ItemsSource=donorCatalog.Select(item=>item.Family).Distinct().Order().ToArray();
            family.SelectedItem=reference.Family;
            donor.ItemsSource=donorCatalog.Where(item=>item.Family==reference.Family).OrderBy(item=>item.Name).ToArray();
            donor.SelectedItem=reference;
            target.ItemsSource=reference.Routes;
            target.SelectedItem=reference.Routes.FirstOrDefault(route=>route.SetupId==setup)??reference.Routes.First();
        }
        finally{loading=false;}
        ChangeTarget();
    }
    private async Task AddPainterParts()
    {
        NeedDocument();
        var source = document!;
        bool wasPlaying = playing;
        playing = false;
        colorDelay.Stop();
        try
        {
            var catalog = new ArmorWorldCatalogWindow(engine!, source.SetupId) { Owner = this };
            if (catalog.ShowDialog() != true || catalog.Chosen is not ArmorWorldEntry chosen) return;
            var reference = ArmorProjects.GetWorldDonor(engine!, chosen.ClothingId, chosen.Wcid)
                ?? throw new InvalidDataException("This world object has no supported player armor route.");
            var route = ArmorProjects.GetTargets(engine!, reference).FirstOrDefault(candidate => candidate.SetupId == source.SetupId)
                ?? throw new InvalidDataException("This armor has no native model for the active body.");
            var slots = route.Parts.Select(part => source.Parts.Single(bodyPart => bodyPart.Index == (int)part.Index));
            var selected = ArmorPainterWindow.PickParts(this, slots.Select(part => (part.Index, part.Name)), "Choose parts from " + reference.Name, "Use selected parts");
            if (selected == null) return;

            ArmorPainterDonorResult? merged = null;
            await Compute(() => merged = ArmorPainterDonors.ReplaceParts(engine!, source, reference.ClothingTableId, selected));
            var result = merged!;
            var previousMasks = new Dictionary<int, ArmorPaletteInput>(paletteInputs);
            paletteInputs.Clear();
            foreach (var (oldSlot, newSlot) in result.RetainedMaterialIndices)
                if (previousMasks.TryGetValue(oldSlot, out var input))
                    paletteInputs.Add(newSlot, CopyPaletteInput(input));
            UsePaintDraft(result.Document, $"{result.ReplacedParts.Count} part(s) fitted from {reference.Name}.");
            FitCamera();
        }
        finally
        {
            playing = wasPlaying;
            lastTime = clock.Elapsed.TotalSeconds;
            QueueColorPreview();
        }
    }
    private async Task OpenPainter()
    {
        NeedModel();
        var source = document!;
        var assigned = source.Assignments.Select(assignment => assignment.PartIndex).Where(index => index >= 0).ToHashSet();
        if (assigned.Count == 0) throw new InvalidOperationException("Assign a model part before locking the fit.");
        bool wasPlaying = playing;
        playing = false;
        colorDelay.Stop();
        try
        {
            var parts = source.Parts.Where(part => assigned.Contains(part.Index)).Select(part => (part.Index, part.Name));
            var locked = ArmorPainterWindow.PickParts(this, parts, "Choose which fitted parts to paint", "Lock fit & paint");
            if (locked == null) return;
            uint reference = (donor.SelectedItem as ArmorDonor)?.ClothingTableId ?? source.NativeClothingTableId;
            var painter = new ArmorPainterWindow(engine!, source, previewAnimationId, currentFrame, locked,
                painterUndoLevels, reference, paletteInputs) { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            bool apply = painter.ShowDialog() == true;
            if (painterUndoLevels != painter.UndoLevels)
            {
                painterUndoLevels = painter.UndoLevels;
                dirty = true;
                sessionLabel.Text = (sessionPath ?? "Unsaved fitting session") + " · changes pending";
            }
            if (!apply) return;
            await ApplyPainterEdits(source, painter.Edits);
        }
        finally
        {
            playing = wasPlaying;
            lastTime = clock.Elapsed.TotalSeconds;
            QueueColorPreview();
        }
    }
    private async Task ApplyPainterEdits(ArmorBuilderDocument source, IReadOnlyList<ArmorPaintEdit> edits)
    {
        string folder = Path.Combine(Path.GetTempPath(), "AC-DAT-Studio-Armor", "paint-" + Guid.NewGuid().ToString("N"));
        (ArmorBuilderDocument Document, Dictionary<int, int> SourceMaterialByEdit)? painted = null;
        await Compute(() => painted = ArmorPaintDraft.Apply(source, edits, folder));
        var result = painted ?? throw new InvalidOperationException("The texture draft was not created.");
        var previousMasks = new Dictionary<int, ArmorPaletteInput>(paletteInputs);
        foreach (var (slot, originalSlot) in result.SourceMaterialByEdit)
            if (previousMasks.TryGetValue(originalSlot, out var input))
                paletteInputs[slot] = CopyPaletteInput(input);
        UsePaintDraft(result.Document, $"{edits.Count} painted surface(s) applied. Save the session to keep the textures.");
    }
    private static ArmorPaletteInput CopyPaletteInput(ArmorPaletteInput input) => new()
    {
        MaskPath = input.MaskPath, Template = input.Template, Shade = input.Shade,
        BasisTemplate = input.BasisTemplate, BasisShade = input.BasisShade
    };
    private void UsePaintDraft(ArmorBuilderDocument next, string message)
    {
        document = next;
        bodyDrafts[next.SetupId] = next;
        palettePixels.Clear();
        paletteConversions.Clear();
        Changed(message);
    }
    private void SetDonorChoices(){loading=true;try{donor.ItemsSource=donorCatalog.Where(d=>d.Family==family.SelectedItem as string).ToArray();donor.SelectedIndex=0;}finally{loading=false;}SetTargetChoices();}
    private void SetTargetChoices(){if(engine==null||donor.SelectedItem is not ArmorDonor d)return;loading=true;try{var options=ArmorProjects.GetTargets(engine,d).ToArray();target.ItemsSource=options;target.SelectedItem=options.FirstOrDefault(t=>t.SetupId==(document?.SetupId??preferredSetup))??options.FirstOrDefault();}finally{loading=false;}ChangeTarget();DrawTextures();}
    private void ChangeTarget(){if(engine==null||target.SelectedItem is not ArmorDonorRoute route||donor.SelectedItem is not ArmorDonor selected)return;if(document!=null){bodyDrafts[document.SetupId]=document;paletteDrafts[(document.SetupId,activeDonorId)]=new(paletteInputs);}if(!bodyDrafts.TryGetValue(route.SetupId,out var next)){next=ArmorGeometry.Create(engine,route.SetupId);if(document!=null&&!string.IsNullOrEmpty(document.SourceObjPath)&&File.Exists(document.SourceObjPath))ArmorGeometry.ImportObj(next,document.SourceObjPath);bodyDrafts.Add(route.SetupId,next);}document=next;activeDonorId=selected.ClothingTableId;paletteInputs.Clear();if(paletteDrafts.TryGetValue((next.SetupId,activeDonorId),out var saved))foreach(var entry in saved)paletteInputs.Add(entry.Key,entry.Value);sessionPath=null;ConfigureDocument();status.Text="Fitting "+route.Label+". Other body drafts are retained in this window.";}
    private List<int> AllowedParts()=>target.SelectedItem is ArmorDonorRoute r?r.Parts.Select(p=>checked((int)p.Index)).ToList():[];
    private void ConfigureDocument(){if(document==null)return;palettePresetId=0;palettePixels.Clear();paletteConversions.Clear();loading=true;try{var allowed=AllowedParts();part.ItemsSource=document.Parts.Where(p=>allowed.Contains(p.Index)).Select(p=>new Choice(p.Index,p.Name)).ToArray();previewAnimationId=document.AnimationId;part.SelectedIndex=0;underlay.IsChecked=document.PreserveBodyUnderlay;clips.ItemsSource=new[]{new ClipChoice(document.AnimationId,document.AnimationId==0?"Reference pose":$"Native animation {document.AnimationId:X8}")};clips.SelectedIndex=0;}finally{loading=false;}currentFrame=0;playbackPosition=0;RefreshClipChoices();ConfigureFrameCount();BuildModels();RefreshRows();DrawTextures();FitCamera();UpdateSummary();}
    private async Task OpenModel(){var dialog=new Microsoft.Win32.OpenFileDialog{Title="Open armor model",Filter="Armor model or Meshy ZIP|*.obj;*.zip|Wavefront OBJ|*.obj|Meshy ZIP|*.zip"};if(dialog.ShowDialog(this)!=true)return;NeedDocument();var next=ArmorGeometry.Clone(document!);string path=dialog.FileName;status.Text="Importing model and material references…";await Compute(()=>{var imported=ArmorImportPackage.Open(path,Path.Combine(Path.GetTempPath(),"AC-DAT-Studio-Armor"));ArmorGeometry.ImportObj(next,imported.ObjFile);});document=next;bodyDrafts[next.SetupId]=next;paletteInputs.Clear();Changed("Model imported. Fit its size, then suggest and review body-part assignments.");}
    private async Task LoadExample(){NeedDocument();if(donor.SelectedItem is not ArmorDonor d)return;var next=ArmorGeometry.Clone(document!);await Compute(()=>ArmorGeometry.ImportNativeExample(engine!,next,d.ClothingTableId));document=next;bodyDrafts[next.SetupId]=next;paletteInputs.Clear();loading=true;underlay.IsChecked=next.PreserveBodyUnderlay;loading=false;Changed("Native clothing example loaded with its actual rigid-part assignments.");}
    private async Task ExportMannequin(){NeedDocument();var dialog=new Microsoft.Win32.OpenFolderDialog{Title="Choose a parent folder for a NEW body reference"};if(dialog.ShowDialog(this)!=true)return;string output=Path.Combine(dialog.FolderName,"AC-Body-Reference-"+DateTime.Now.ToString("yyyyMMdd-HHmmss"));var snapshot=ArmorGeometry.Clone(document!);await Compute(()=>ArmorGeometry.ExportMannequin(snapshot,output));status.Text="Body reference exported for external modeling: "+output;}
    private void NeedDocument(){if(engine==null||document==null)throw new InvalidOperationException("Choose a native clothing reference and a body first.");}
    private void NeedModel(){NeedDocument();if(document!.Triangles.Count==0)throw new InvalidOperationException("Open a model or load a native clothing example first.");}
    private void Changed(string message){dirty=true;BuildModels();RefreshRows();DrawTextures();UpdateSummary();status.Text=message;sessionLabel.Text=(sessionPath??"Unsaved fitting session")+" · changes pending";}
    private async Task FitToReference(){await Work(()=>{NeedModel();if(donor.SelectedItem is not ArmorDonor||target.SelectedItem is not ArmorDonorRoute route)return;var source=ArmorGeometry.GetSourceFaces(document!).SelectMany(f=>f.Corners).Select(c=>c.Position).ToArray();var reference=route.Parts.SelectMany(p=>ArmorGeometry.GetReferenceFaces(document!,checked((int)p.Index),true)).SelectMany(f=>f.Corners).Select(c=>c.Position).ToArray();var fit=ReferenceFit(source,reference);ArmorGeometry.SetSourceTransform(document!,ToArray(Matrix(document!.SourceTransform)*fit));Changed("Size and center matched to the selected reference. Check orientation and movement before assigning pieces.");FitCamera();});}
    internal static Matrix4x4 ReferenceFit(Vector3[] source,Vector3[] target){if(source.Length<3||target.Length<3)throw new InvalidDataException("Source and reference need visible geometry.");var s0=source.Aggregate(Vector3.Min);var s1=source.Aggregate(Vector3.Max);var t0=target.Aggregate(Vector3.Min);var t1=target.Aggregate(Vector3.Max);var s=s1-s0;var t=t1-t0;float ratio=new[]{(s.X,t.X),(s.Y,t.Y),(s.Z,t.Z)}.Where(p=>p.Item1>1e-5f&&p.Item2>1e-5f).Select(p=>p.Item2/p.Item1).DefaultIfEmpty(1).Min();if(!float.IsFinite(ratio)||ratio<=0)throw new InvalidDataException("Cannot fit a degenerate model.");return Matrix4x4.CreateTranslation(-(s0+s1)/2)*Matrix4x4.CreateScale(ratio)*Matrix4x4.CreateTranslation((t0+t1)/2);}
    private async Task Suggest(){NeedModel();var next=ArmorGeometry.Clone(document!);var allowed=AllowedParts();await Compute(()=>ArmorGeometry.SuggestAssignments(next,new ArmorAssignmentOptions{AllowedParts=allowed}));document=next;bodyDrafts[next.SetupId]=next;Changed("Suggestions updated for this reference's body pieces. Manually assigned triangles are preserved; review marked joins.");}
    private async Task Assign(){await Work(()=>{NeedModel();if(part.SelectedItem is not Choice p)return;var ids=triangles.SelectedItems.Cast<FaceRow>().Select(r=>r.Id).ToArray();if(ids.Length==0)throw new InvalidOperationException("Select one or more triangles in the table first.");ArmorGeometry.Reassign(document!,ids,p.Index);Changed($"Assigned {ids.Length:N0} triangles to {p.Name}.");});}
    private Task SelectPart(){if(part.SelectedItem is Choice p){triangles.SelectedItems.Clear();foreach(var row in triangles.Items.Cast<FaceRow>().Where(r=>document!.Assignments.Any(a=>a.TriangleId==r.Id&&a.PartIndex==p.Index)))triangles.SelectedItems.Add(row);}return Task.CompletedTask;}
    private async Task AdjustModel(){await Work(()=>{NeedModel();var adjustment=ReadAdjustment(scale.Text,rotateX.Text,rotateY.Text,rotateZ.Text,moveX.Text,moveY.Text,moveZ.Text);ArmorGeometry.SetSourceTransform(document!,ToArray(Matrix(document!.SourceTransform)*adjustment));ResetAdjustment();Changed("Whole-model adjustment applied to this body's fit.");});}
    internal static Matrix4x4 ReadAdjustment(string size,string rx,string ry,string rz,string x,string y,string z){float Read(string s){if(!float.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out float v)||!float.IsFinite(v))throw new InvalidDataException("Enter finite numbers using a decimal point.");return v;}float scale=Read(size);if(scale<=0||scale>1000)throw new InvalidDataException("Size multiplier must be greater than zero and at most 1000.");const float radians=MathF.PI/180;var m=Matrix4x4.CreateScale(scale)*Matrix4x4.CreateRotationX(Read(rx)*radians)*Matrix4x4.CreateRotationY(Read(ry)*radians)*Matrix4x4.CreateRotationZ(Read(rz)*radians)*Matrix4x4.CreateTranslation(Read(x),Read(y),Read(z));if(!Matrix4x4.Invert(m,out _))throw new InvalidDataException("The adjustment must preserve a valid rigid part frame.");return m;}
    private void ResetAdjustment(){scale.Text="1";foreach(var t in new[]{moveX,moveY,moveZ,rotateX,rotateY,rotateZ})t.Text="0";}
    private async Task AdjustPart(){await Work(()=>{NeedModel();if(part.SelectedItem is not Choice p)return;var old=document!.Parts.Single(i=>i.Index==p.Index);ArmorGeometry.SetPartFit(document,p.Index,ToArray(Matrix(old.FitTransform)*ReadAdjustment(partScale.Text,"0","0","0",partX.Text,partY.Text,partZ.Text)));partScale.Text="1";partX.Text=partY.Text=partZ.Text="0";Changed("Adjustment applied only to "+p.Name+".");});}
    private async Task ResetPart(){await Work(()=>{NeedModel();if(part.SelectedItem is Choice p){ArmorGeometry.SetPartFit(document!,p.Index,ToArray(Matrix4x4.Identity));Changed(p.Name+" adjustment reset.");}});}
    private void ChangeUnderlay(){if(loading||document==null)return;document.PreserveBodyUnderlay=underlay.IsChecked==true;Changed("Native body underlay "+(document.PreserveBodyUnderlay?"enabled; check for intersections.":"disabled; assigned parts fully replace the body."));}
    private void RefreshRows(){if(document==null){rows=[];FilterRows();return;}var assignments=document.Assignments.ToDictionary(a=>a.TriangleId);var allowed=AllowedParts();rows=document.Triangles.Select(t=>{assignments.TryGetValue(t.Id,out var a);bool unassigned=a==null||a.PartIndex<0;string review=unassigned?"Unassigned":!allowed.Contains(a!.PartIndex)?"Outside clothing reference":a.Ambiguous?"Close to multiple parts":a.CrossesPartBoundary?"Crosses a joint":a.NeedsReview?"Fit changed; review":"";return new FaceRow(t.Id,document.Materials.FirstOrDefault(m=>m.Index==t.Material)?.Name??$"Material {t.Material}",string.IsNullOrWhiteSpace(t.GroupName)?t.ObjectName:t.GroupName,unassigned?"Unassigned":document.Parts.FirstOrDefault(p=>p.Index==a!.PartIndex)?.Name??$"Part {a!.PartIndex}",review);}).ToList();FilterRows();}
    private void FilterRows(){string text=faceFilter.Text.Trim();triangles.ItemsSource=rows.Where(r=>(showReview.IsChecked!=true||r.Review.Length>0)&&(text.Length==0||$"{r.Id} {r.Material} {r.Group} {r.Part} {r.Review}".Contains(text,StringComparison.OrdinalIgnoreCase))).ToArray();}
    private void UpdateSummary(){if(document==null)return;int assigned=document.Assignments.Where(a=>a.PartIndex>=0).Select(a=>a.TriangleId).Distinct().Count();summary.Text=$"{document.Triangles.Count:N0} triangles · {assigned:N0} assigned\n{document.Assignments.Where(a=>a.PartIndex>=0).Select(a=>a.PartIndex).Distinct().Count()} body pieces · {rows.Count(r=>r.Review.Length>0):N0} to review";modelLabel.Text=document.Triangles.Count==0?"No model imported yet.":string.IsNullOrWhiteSpace(document.SourceObjPath)?"Native clothing example":Path.GetFileName(document.SourceObjPath);}
    private void DrawTextures(){ConfigurePaletteControls();foreach(var b in textureButtons)buttons.Remove(b);textureButtons.Clear();textures.Children.Clear();if(document==null)return;foreach(var m in document.Materials){int slot=m.Index;var row=new StackPanel{Margin=new(0,2,0,8)};row.Children.Add(new TextBlock{Text=m.Name,FontWeight=FontWeights.SemiBold});row.Children.Add(Help(m.UseNativeTexture?"Native material":string.IsNullOrWhiteSpace(m.TexturePath)?"Choose a texture PNG":Path.GetFileName(m.TexturePath)));row.Children.Add(TextureButton("Choose PNG…",()=>ChooseTexture(slot)));if(donor.SelectedItem is ArmorDonor d&&d.SupportsAmuliPaletteAdapter){row.Children.Add(TextureButton(paletteInputs.ContainsKey(slot)?"Change color region mask…":"Use Amuli color region mask…",()=>ChooseMask(slot)));if(paletteInputs.TryGetValue(slot,out var input))row.Children.Add(Help($"Amuli colors enabled · quantized at Pal {input.Template}, Shade {input.Shade:0.00}"));}textures.Children.Add(row);}}
    private Button TextureButton(string text,Func<Task> action){var b=Button(text,action);textureButtons.Add(b);return b;}
    private void ConfigurePaletteControls(){bool enabled=donor.SelectedItem is ArmorDonor d&&d.SupportsAmuliPaletteAdapter;paletteControls.Visibility=enabled?Visibility.Visible:Visibility.Collapsed;if(!enabled||engine==null)return;uint id=((ArmorDonor)donor.SelectedItem).ClothingTableId;if(palettePresetId==id&&palettePreset!=null)return;palettePreset=PaletteAdapter.LoadPreset(engine,id);palettePresetId=id;loading=true;try{colorTemplate.ItemsSource=palettePreset.Templates.Select(t=>new PaletteChoice(t.Id,t.Name)).ToArray();uint chosen=paletteInputs.Values.FirstOrDefault()?.Template??14;colorTemplate.SelectedItem=colorTemplate.Items.Cast<PaletteChoice>().FirstOrDefault(t=>t.Id==chosen)??colorTemplate.Items[0];colorShade.Value=paletteInputs.Values.FirstOrDefault()?.Shade??.5;}finally{loading=false;}}
    private void QueueColorPreview(){if(loading||busy||paletteInputs.Count==0)return;colorDelay.Stop();colorDelay.Start();}
    private async Task UpdatePalettePreview(){if(document==null||palettePreset==null||paletteInputs.Count==0)return;uint pal=(colorTemplate.SelectedItem as PaletteChoice)?.Id??14;double shade=colorShade.Value;var sources=paletteInputs.Select(entry=>(Slot:entry.Key,Input:entry.Value,Material:document.Materials.Single(m=>m.Index==entry.Key))).ToArray();var converted=new Dictionary<int,PaletteAdapterResult>();var images=new Dictionary<int,PixelImage>();foreach(var entry in sources){entry.Input.Template=pal;entry.Input.Shade=shade;}
        await Compute(()=>{var resolved=PaletteAdapter.ResolvePalette(engine!,palettePreset,pal,shade);foreach(var entry in sources){if(string.IsNullOrWhiteSpace(entry.Material.TexturePath))throw new InvalidDataException("Choose the source PNG for each masked material.");var pixels=PixelImage.LoadPng(entry.Material.TexturePath);var map=File.ReadAllBytes(entry.Input.MaskPath);if(!paletteConversions.TryGetValue(entry.Slot,out var result))result=PaletteAdapter.Convert(engine!,palettePreset,pixels,map,14,.5);converted.Add(entry.Slot,result);images.Add(entry.Slot,PaletteAdapterWindow.DecodeIndex16(result.Indices,result.Width,result.Height,resolved));}});
        foreach(var pair in converted){paletteConversions[pair.Key]=pair.Value;paletteInputs[pair.Key].Converted=pair.Value;paletteInputs[pair.Key].BasisTemplate=14;paletteInputs[pair.Key].BasisShade=.5;}foreach(var pair in images)palettePixels[pair.Key]=pair.Value;dirty=true;BuildModels();status.Text=$"Native indexed colors previewed on the armor: {((PaletteChoice)colorTemplate.SelectedItem).Name}, Shade {shade:0.00}.";
    }
    private async Task ChooseTexture(int slot){var dialog=new Microsoft.Win32.OpenFileDialog{Title="Choose texture PNG",Filter="PNG image|*.png"};if(dialog.ShowDialog(this)!=true)return;await Work(()=>{NeedModel();_ = PixelImage.LoadPng(dialog.FileName);var material=document!.Materials.Single(m=>m.Index==slot);material.TexturePath=Path.GetFullPath(dialog.FileName);material.TextureSHA256=Engine.Hash(dialog.FileName);material.PaintLayerPath=material.PaintLayerSHA256=null;material.UseNativeTexture=false;paletteInputs.Remove(slot);palettePixels.Remove(slot);paletteConversions.Remove(slot);Changed("Texture selected; source PNG is unchanged.");});}
    private Task OpenPaletteAdapter(){var adapter=new PaletteAdapterWindow(sourceDirectory){Owner=this};adapter.ShowDialog();status.Text="Use the palette adapter's Export mask, then import that mask beside an Amuli texture.";return Task.CompletedTask;}
    private Task ChooseMask(int slot){NeedModel();var material=document!.Materials.Single(m=>m.Index==slot);if(string.IsNullOrWhiteSpace(material.TexturePath))throw new InvalidOperationException("Choose a PNG for this material before assigning a color mask.");var dialog=new Microsoft.Win32.OpenFileDialog{Title="Choose native color region mask",Filter="Region masks|*.png;*.bin"};if(dialog.ShowDialog(this)!=true)return Task.CompletedTask;var image=PixelImage.LoadPng(material.TexturePath);byte[] map=PaletteAdapterWindow.ReadRegionMap(dialog.FileName,image.Width,image.Height);if(map.Any(i=>i>8))throw new InvalidDataException("Color masks must use region IDs 0 through 8.");string folder=Path.Combine(Path.GetTempPath(),"AC-DAT-Studio-Armor","masks");Directory.CreateDirectory(folder);string path=Path.Combine(folder,Guid.NewGuid().ToString("N")+".bin");File.WriteAllBytes(path,map);paletteInputs[slot]=new ArmorPaletteInput{MaskPath=path,Template=(colorTemplate.SelectedItem as PaletteChoice)?.Id??14,Shade=colorShade.Value};paletteConversions.Remove(slot);palettePixels.Remove(slot);dirty=true;DrawTextures();status.Text="Amuli color mask assigned; previewing the indexed material on the model.";return UpdatePalettePreview();}
    private Task FindClips(){NeedDocument();RefreshClipChoices();ConfigureFrameCount();DrawFrame();status.Text="Showing this body's native Ready, Walk and Run motions with their stored frame range and timing.";return Task.CompletedTask;}
    private void RefreshClipChoices(){if(document==null||engine==null)return;var native=ArmorGeometry.GetAnimationChoices(engine,document);var choices=native.Select(c=>new ClipChoice(c.Id,c.Name,c.LowFrame,c.HighFrame,Math.Abs(c.FramesPerSecond),c.Reverse)).ToList();if(choices.Count==0)choices.Add(new(document.AnimationId,"Reference pose"));var selected=choices.FirstOrDefault(c=>c.Id==previewAnimationId&&c.High>c.Low)??choices.FirstOrDefault(c=>c.High>c.Low)??choices.First();loading=true;clips.ItemsSource=choices;clips.SelectedItem=selected;previewAnimationId=selected.Id;loading=false;}
    private void ConfigureFrameCount(){frameCount=1;previewRig=document==null?null:(Setup)engine!.Read(document.SetupId);previewClip=null;if(document!=null&&previewAnimationId!=0&&engine!.Read(previewAnimationId) is Animation a){if(a.NumParts!=document.Parts.Count)throw new InvalidDataException("Choose an animation with the same native body-part count.");previewClip=a;frameCount=Math.Max(1,a.PartFrames.Count);}var selected=clips.SelectedItem as ClipChoice;previewLow=Math.Clamp(selected?.Low??0,0,frameCount-1);previewHigh=Math.Clamp(selected?.High>=0?selected.High:frameCount-1,previewLow,frameCount-1);previewRate=selected?.Rate>0?selected.Rate:20;previewReverse=selected?.Reverse==true;currentFrame=previewReverse?previewHigh:previewLow;playbackPosition=0;loading=true;timeline.Minimum=previewLow;timeline.Maximum=previewHigh;timeline.Value=currentFrame;loading=false;}
    private void BuildModels(){if(engine==null||document==null)return;scene.Children.Clear();nativeModels.Clear();armorModels.Clear();scene.Children.Add(new AmbientLight(Color.FromRgb(130,130,130)));scene.Children.Add(new DirectionalLight(Colors.White,new Vector3D(-1,-2,-3)));foreach(var p in document.Parts){var preview=StudioPreview.Load(engine,engine.Read(p.NativeMeshId));var native=new Model3DGroup();foreach(var model in preview.Model.Children.Where(m=>m is not Light))native.Children.Add(model.Clone());nativeModels[p.Index]=native;var faces=ArmorGeometry.GetPartFaces(document,p.Index);if(faces.Count>0)armorModels[p.Index]=BuildImported(faces);}var unassigned=document.Assignments.Where(a=>a.PartIndex<0).Select(a=>a.TriangleId).ToHashSet();var allSource=ArmorGeometry.GetSourceFaces(document);var loose=allSource.Where((f,i)=>unassigned.Contains(document.Triangles[i].Id)).ToList();unassignedModel=loose.Count==0?null:BuildImported(loose);if(unassignedModel!=null)scene.Children.Add(unassignedModel);DrawFrame();}
    private Model3DGroup BuildImported(List<Meshes.Face> faces){var group=new Model3DGroup();foreach(var slot in faces.GroupBy(f=>f.Material)){var geometry=new MeshGeometry3D();foreach(var face in slot){int first=geometry.Positions.Count;foreach(var c in face.Corners){geometry.Positions.Add(new(c.Position.X,c.Position.Y,c.Position.Z));geometry.Normals.Add(new(c.Normal.X,c.Normal.Y,c.Normal.Z));geometry.TextureCoordinates.Add(new(c.UV.X,c.UV.Y));}for(int i=1;i<face.Corners.Count-1;i++){geometry.TriangleIndices.Add(first);geometry.TriangleIndices.Add(first+i);geometry.TriangleIndices.Add(first+i+1);}}geometry.Freeze();var info=document!.Materials.FirstOrDefault(m=>m.Index==slot.Key);Material material;if(palettePixels.TryGetValue(slot.Key,out var indexedPreview)){var bmp=BitmapSource.Create(indexedPreview.Width,indexedPreview.Height,96,96,PixelFormats.Bgra32,null,indexedPreview.Bgra,indexedPreview.Width*4);bmp.Freeze();material=new DiffuseMaterial(new ImageBrush(bmp){TileMode=TileMode.Tile,ViewportUnits=BrushMappingMode.Absolute,Viewport=new Rect(0,0,1,1)});}else if(info!=null&&info.UseNativeTexture&&info.NativeSurfaceId!=0)material=StudioPreview.MaterialForSurface(engine!,info.NativeSurfaceId,textureOverride:info.NativeTextureId);else if(info?.TexturePath is string png&&File.Exists(png)){var bitmap=new BitmapImage();using(var stream=File.OpenRead(png)){bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.StreamSource=stream;bitmap.EndInit();}bitmap.Freeze();var brush=new ImageBrush(bitmap){TileMode=TileMode.Tile,ViewportUnits=BrushMappingMode.Absolute,Viewport=new Rect(0,0,1,1)};brush.Freeze();material=new DiffuseMaterial(brush);}else if(info!=null&&info.NativeSurfaceId!=0)material=StudioPreview.MaterialForSurface(engine!,info.NativeSurfaceId,textureOverride:info.NativeTextureId);else material=new DiffuseMaterial(Brushes.SlateBlue);material.Freeze();group.Children.Add(new GeometryModel3D(geometry,material){BackMaterial=material});}return group;}
    private void DrawFrame(){if(document==null||previewRig==null||disposed)return;try{var poses=RigAnimationEditing.BuildPose(previewRig,previewClip,currentFrame);foreach(var p in document.Parts){bool hasArmor=armorModels.ContainsKey(p.Index);bool showNative=!hasArmor||(document.PreserveBodyUnderlay&&p.PreserveBodyUnderlay);var matrix=W(poses[p.Index]);if(nativeModels.TryGetValue(p.Index,out var native)){native.Transform=new MatrixTransform3D(matrix);if(showNative&&!scene.Children.Contains(native))scene.Children.Add(native);else if(!showNative)scene.Children.Remove(native);}if(armorModels.TryGetValue(p.Index,out var armor)){armor.Transform=new MatrixTransform3D(matrix);if(!scene.Children.Contains(armor))scene.Children.Add(armor);}}poseLabel.Text=$"Frame {currentFrame+1} / {frameCount} · stored native motion · {previewRate:0.##} fps · drag to orbit";}catch(Exception ex){playing=false;play.Content="Play";status.Text=ex.GetBaseException().Message;}}
    private void Tick(){double now=clock.Elapsed.TotalSeconds,dt=Math.Clamp(now-lastTime,0,.1);lastTime=now;if(!playing||busy||document==null||previewHigh<=previewLow)return;playbackPosition=(playbackPosition+dt*previewRate)%(previewHigh-previewLow+1);currentFrame=previewReverse?previewHigh-(int)playbackPosition:previewLow+(int)playbackPosition;loading=true;timeline.Value=currentFrame;loading=false;DrawFrame();}
    private void FitCamera(){var b=scene.Bounds;if(!b.IsEmpty){center=new((float)(b.X+b.SizeX/2),(float)(b.Y+b.SizeY/2),(float)(b.Z+b.SizeZ/2));double aspect=Math.Max(.2,view.ActualWidth/Math.Max(1,view.ActualHeight));viewWidth=Math.Max(.3,Math.Max(b.SizeX,Math.Max(b.SizeY*.8,b.SizeZ*aspect)))*1.25;}UpdateCamera();}
    private void UpdateCamera(){double a=yaw*Math.PI/180,e=elevation*Math.PI/180;var direction=new Vector3D(Math.Sin(a)*Math.Cos(e),Math.Cos(a)*Math.Cos(e),Math.Sin(e));var eye=new Point3D(center.X,center.Y,center.Z)+direction*10;camera.Position=eye;camera.LookDirection=-direction;camera.Width=viewWidth;}
    private Task SaveSession(){SaveSessionNow();return Task.CompletedTask;}
    private bool SaveSessionNow(){if(document==null)return false;var dialog=new Microsoft.Win32.SaveFileDialog{Title="Save this body's armor fitting session",Filter="Armor fitting session|*.armor.json",FileName=sessionPath==null?"Armor-fit.armor.json":Path.GetFileName(sessionPath)};if(dialog.ShowDialog(this)!=true)return false;SaveSessionTo(dialog.FileName);return true;}
    private void SaveSessionTo(string path)
    {
        NeedDocument();path=Path.GetFullPath(path);
        string assets=Path.Combine(path+".assets","revision-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(assets);
        var saved=ArmorGeometry.Clone(document!);
        var savedColors=new Dictionary<int,ArmorPaletteInput>();
        foreach(var material in saved.Materials)
        {
            if(!string.IsNullOrWhiteSpace(material.TexturePath))
            {
                string copy=Path.Combine(assets,"materials",$"material-{material.Index}"+Path.GetExtension(material.TexturePath));
                CopySessionAsset(material.TexturePath,copy,material.TextureSHA256);
                material.TexturePath=copy;material.TextureSHA256=Engine.Hash(copy);
            }
            if(!string.IsNullOrWhiteSpace(material.PaintLayerPath))
            {
                string copy=Path.Combine(assets,"layers",$"material-{material.Index}.armorpaint");
                CopySessionAsset(material.PaintLayerPath,copy,material.PaintLayerSHA256);
                material.PaintLayerPath=copy;material.PaintLayerSHA256=Engine.Hash(copy);
            }
        }
        foreach(var pair in paletteInputs)
        {
            var input=pair.Value;string copy=Path.Combine(assets,"masks",$"material-{pair.Key}.bin");
            CopySessionAsset(input.MaskPath,copy,input.Converted?.RegionsSHA256);
            savedColors.Add(pair.Key,new ArmorPaletteInput{MaskPath=copy,Template=input.Template,Shade=input.Shade,BasisTemplate=input.BasisTemplate,BasisShade=input.BasisShade});
        }
        if(!string.IsNullOrWhiteSpace(saved.SourceObjPath))
        {
            saved.SourceObjPath=CopySessionSourcePackage(saved.SourceObjPath,Path.Combine(assets,"source-package"),saved.SourceSHA256);
        }
        // Stage both files before replacing either existing session file. Each save uses a fresh
        // asset revision, so an older session/asset revision is never overwritten by the copy.
        string staged=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        string stagedUi=staged+".ui.json";
        byte[]? previousUi=File.Exists(path+".ui.json")?File.ReadAllBytes(path+".ui.json"):null;bool uiPromoted=false;
        try
        {
            ArmorGeometry.Save(saved,staged);
            var allowed = AllowedParts().ToHashSet();
            JsonFiles.Write(stagedUi,new UiSession{DonorClothingTableId=(donor.SelectedItem as ArmorDonor)?.ClothingTableId??0,WorldReferenceWcid=donor.SelectedItem is ArmorDonor savedDonor&&savedDonor.Family=="World armor catalog"?savedDonor.SourceWcid:0,MixedNativeParts=saved.Assignments.Any(a=>a.PartIndex>=0&&!allowed.Contains(a.PartIndex)),PainterUndoLevels=painterUndoLevels,PaletteByMaterial=savedColors});
            File.Move(stagedUi,path+".ui.json",true);uiPromoted=true;File.Move(staged,path,true);
        }
        catch{if(uiPromoted){if(previousUi!=null)File.WriteAllBytes(path+".ui.json",previousUi);else File.Delete(path+".ui.json");}throw;}
        finally{if(File.Exists(staged))File.Delete(staged);if(File.Exists(stagedUi))File.Delete(stagedUi);}
        document=saved;bodyDrafts[saved.SetupId]=saved;paletteInputs.Clear();foreach(var pair in savedColors)paletteInputs.Add(pair.Key,pair.Value);
        sessionPath=path;dirty=false;sessionLabel.Text=Path.GetFileName(sessionPath)+" · saved with texture assets";
    }
    private static void CopySessionAsset(string source,string destination,string? expectedHash=null)
    {
        source=Path.GetFullPath(source);if(!File.Exists(source))throw new FileNotFoundException("A source asset is missing. Reopen the texture or model before saving.",source);
        if(!string.IsNullOrEmpty(expectedHash)&&Engine.Hash(source)!=expectedHash)throw new InvalidDataException("A source asset changed after it was loaded. Reopen it before saving.");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);File.Copy(source,destination,false);
        if(Engine.Hash(source)!=Engine.Hash(destination))throw new IOException("Saved asset copy did not match its source.");
    }
    private static string CopySessionSourcePackage(string sourceObj,string destination,string sourceHash)
    {
        sourceObj=Path.GetFullPath(sourceObj);string root=Path.GetDirectoryName(sourceObj)!;
        var copied=new HashSet<string>(StringComparer.OrdinalIgnoreCase);long totalBytes=0;
        string Copy(string file,string? expected=null)
        {
            file=Path.GetFullPath(file);string relative=Path.GetRelativePath(root,file);
            if(Path.IsPathRooted(relative)||relative==".."||relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal))throw new InvalidDataException("A model reference leaves its source package. Choose that texture explicitly before saving.");
            string target=Path.Combine(destination,relative);
            if(copied.Add(file)){if(copied.Count>4096||!File.Exists(file)||(totalBytes=checked(totalBytes+new FileInfo(file).Length))>1024L*1024*1024)throw new InvalidDataException("The saved model package is missing a file or exceeds its size limit.");CopySessionAsset(file,target,expected);}
            return target;
        }
        string obj=Copy(sourceObj,sourceHash);
        foreach(string raw in File.ReadLines(sourceObj))
        {
            string line=raw.Split('#')[0].Trim();if(!line.StartsWith("mtllib ",StringComparison.Ordinal)&&!line.StartsWith("mtllib\t",StringComparison.Ordinal))continue;
            string name=line[6..].Trim().Trim('"');if(name.Length==0||Path.IsPathRooted(name))continue;
            string mtl=Path.GetFullPath(Path.Combine(root,name));if(!mtl.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||!File.Exists(mtl))continue;
            Copy(mtl);
            foreach(string materialLine in File.ReadLines(mtl))
            {
                string map=materialLine.Split('#')[0].Trim();if(!map.StartsWith("map_Kd ",StringComparison.Ordinal)&&!map.StartsWith("map_Kd\t",StringComparison.Ordinal))continue;
                string texture=map[6..].Trim().Trim('"');if(texture.Length==0||Path.IsPathRooted(texture))continue;
                string png=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(mtl)!,texture));
                if(png.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&File.Exists(png))Copy(png);
            }
        }
        return obj;
    }
    private Task LoadSession(){var dialog=new Microsoft.Win32.OpenFileDialog{Title="Load armor fitting session",Filter="Armor fitting session|*.armor.json;*.json"};if(dialog.ShowDialog(this)==true)LoadSessionPath(dialog.FileName);return Task.CompletedTask;}
    private void LoadSessionPath(string path)
    {
        var next = ArmorGeometry.Load(path);
        ArmorGeometry.VerifyNativeHashes(engine!, next);
        var ui = File.Exists(path + ".ui.json") ? JsonFiles.Read<UiSession>(path + ".ui.json") : null;
        int restoredUndoLevels = Math.Clamp(ui?.PainterUndoLevels ?? 30, 1, 100);
        var savedWorld = ui?.WorldReferenceWcid > 0 ? ArmorProjects.GetWorldDonor(engine!, ui.DonorClothingTableId, ui.WorldReferenceWcid) : null;
        if (savedWorld != null)
        {
            donorCatalog.RemoveAll(item => item.Family == savedWorld.Family && item.ClothingTableId == savedWorld.ClothingTableId);
            donorCatalog.Add(savedWorld);
        }
        var reference = savedWorld ?? donorCatalog.FirstOrDefault(item => item.ClothingTableId == ui?.DonorClothingTableId)
            ?? donorCatalog.FirstOrDefault(item => item.Routes.Any(route => route.SetupId == next.SetupId))
            ?? throw new InvalidDataException("The session's body is absent from this native clothing catalog.");
        var routes = ArmorProjects.GetTargets(engine!, reference).ToArray();
        var selected = routes.FirstOrDefault(route => route.SetupId == next.SetupId)
            ?? throw new InvalidDataException("The reference has no route for this body.");
        var allowed = selected.Parts.Select(part => (int)part.Index).ToHashSet();
        if (ui?.MixedNativeParts != true && next.Assignments.Any(assignment => assignment.PartIndex >= 0 && !allowed.Contains(assignment.PartIndex)))
            throw new InvalidDataException("The session assigns pieces outside its clothing reference.");
        document = next;
        painterUndoLevels = restoredUndoLevels;
        bodyDrafts[next.SetupId] = next;
        activeDonorId = reference.ClothingTableId;
        loading = true;
        try
        {
            family.ItemsSource = donorCatalog.Select(item => item.Family).Distinct().Order().ToArray();
            family.SelectedItem = reference.Family;
            donor.ItemsSource = donorCatalog.Where(item => item.Family == reference.Family).ToArray();
            donor.SelectedItem = reference;
            target.ItemsSource = routes;
            target.SelectedItem = selected;
        }
        finally { loading = false; }
        paletteInputs.Clear();
        if (ui != null)
            foreach (var (slot, input) in ui.PaletteByMaterial)
                paletteInputs.Add(slot, input);
        sessionPath = Path.GetFullPath(path);
        dirty = false;
        ConfigureDocument();
        sessionLabel.Text = Path.GetFileName(path) + " · loaded";
        status.Text = "Saved source hashes and assignments restored.";
    }
    private async Task ExportProject(){NeedModel();if(donor.SelectedItem is not ArmorDonor d)throw new InvalidOperationException("Choose a clothing reference.");if(paletteInputs.Count>0)await UpdatePalettePreview();var dialog=new Microsoft.Win32.OpenFolderDialog{Title="Choose a parent folder for a NEW armor project"};if(dialog.ShowDialog(this)!=true)return;string folder=Path.Combine(dialog.FolderName,"AC-Armor-"+DateTime.Now.ToString("yyyyMMdd-HHmmss"));var options=new ArmorProjectOptions{PaletteByMaterial=new(paletteInputs),WorldReferenceWcid=d.Family=="World armor catalog"?d.SourceWcid:0};var snapshot=ArmorGeometry.Clone(document!);ArmorProjectExport? exported=null;await Compute(()=>exported=ArmorProjects.Export(engine!,snapshot,folder,d.ClothingTableId,options));ProjectFolder=exported!.ProjectFolder;exportLabel.Text=ProjectFolder;status.Text=$"Clothing project exported for this body ({exported.ReplacedParts.Length} replaced parts). Review it in Studio before building DAT copies.";}
    private void DisposeWorkspace(){disposed=true;timer.Stop();colorDelay.Stop();scene.Children.Clear();nativeModels.Clear();armorModels.Clear();engine?.Dispose();engine=null;}
    private static Matrix4x4 Matrix(float[] m){if(m.Length!=16)throw new InvalidDataException("Expected a complete fit transform.");return new(m[0],m[1],m[2],m[3],m[4],m[5],m[6],m[7],m[8],m[9],m[10],m[11],m[12],m[13],m[14],m[15]);}
    private static float[] ToArray(Matrix4x4 m)=>[m.M11,m.M12,m.M13,m.M14,m.M21,m.M22,m.M23,m.M24,m.M31,m.M32,m.M33,m.M34,m.M41,m.M42,m.M43,m.M44];
    private static Matrix3D W(Matrix4x4 m)=>new(m.M11,m.M12,m.M13,m.M14,m.M21,m.M22,m.M23,m.M24,m.M31,m.M32,m.M33,m.M34,m.M41,m.M42,m.M43,m.M44);
    private static void CompleteUi(Func<Task> action,Dispatcher dispatcher){var previous=SynchronizationContext.Current;SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));try{var task=action();if(!task.IsCompleted){var frame=new DispatcherFrame();task.GetAwaiter().OnCompleted(()=>frame.Continue=false);Dispatcher.PushFrame(frame);}task.GetAwaiter().GetResult();}finally{SynchronizationContext.SetSynchronizationContext(previous);}}
    public static IReadOnlyList<string> VerifyInputWorkflow(string dats,string newFolder)
    {
        if(Directory.Exists(newFolder))throw new IOException("Use a new Armor Builder verification folder.");Directory.CreateDirectory(newFolder);var checks=new List<string>();
        void Check(bool ok,string text){if(!ok)throw new InvalidDataException("Armor Builder UI: "+text);checks.Add(text);}
        var window=new ArmorBuilderWindow(dats){captureMode=true};
        try{
            CompleteUi(window.Initialize,window.Dispatcher);Check(window.donor.Items.Count>0&&window.target.Items.Count>0&&window.document!=null,"Native references and supported target bodies populate real controls");
            Check(window.scene.Bounds.SizeZ>0&&!window.scene.Bounds.IsEmpty,"A native body is always visible before model import");
            CompleteUi(window.LoadExample,window.Dispatcher);var d=window.document!;Check(d.Triangles.Count>0&&d.Assignments.Count==d.Triangles.Count,"Load native example uses actual clothing geometry and assignments");Check(!d.PreserveBodyUnderlay&&window.underlay.IsChecked==false,"Native example disables redundant body underlay in both document and control");
            window.underlay.IsChecked=true;Check(d.PreserveBodyUnderlay,"Underlay checkbox updates the geometry/export document");
            var first=window.rows.First();window.faceFilter.Text=first.Id.ToString(CultureInfo.InvariantCulture);Check(window.triangles.Items.Count>0&&window.triangles.Items.Cast<FaceRow>().Any(r=>r.Id==first.Id),"Triangle filter retains the intended source triangle");window.faceFilter.Clear();window.triangles.SelectedItem=window.rows.First();
            CompleteUi(window.Assign,window.Dispatcher);Check(d.Assignments.Single(a=>a.TriangleId==first.Id).Manual,"Table selection and Assign button path record a manual rigid-part assignment");
            window.scale.Text="1.01";var before=(float[])d.SourceTransform.Clone();CompleteUi(window.AdjustModel,window.Dispatcher);Check(!before.SequenceEqual(d.SourceTransform)&&window.scale.Text=="1","Whole-model adjustments update the document then reset relative input fields");
            bool rejected=false;try{ReadAdjustment("-1","0","0","0","0","0","0");}catch(InvalidDataException){rejected=true;}Check(rejected,"Negative size cannot silently flip imported winding");rejected=false;try{ReadAdjustment("NaN","0","0","0","0","0","0");}catch(InvalidDataException){rejected=true;}Check(rejected,"Nonfinite adjustment values are rejected before modifying a fit");
            var fit=ReferenceFit([new(-1,-1,-1),new(1,1,1),new(0,0,0)],[new(-2,-2,-2),new(2,2,2),new(0,0,0)]);Check(Math.Abs(fit.GetDeterminant()-8)<1e-5,"Reference fitting preserves a proper positive uniform transform");
            string session=Path.Combine(newFolder,"native-example.armor.json");window.SaveSessionTo(session);window.LoadSessionPath(session);Check(window.document!.Triangles.Count==d.Triangles.Count&&window.document.Assignments.Any(a=>a.Manual),"Save and load restore native-source geometry plus manual assignments");Check(!window.dirty&&File.Exists(session+".ui.json"),"Saved session retains the native clothing reference and clears unsaved status");
            if(window.frameCount>1){window.timeline.Value=Math.Min(2,window.frameCount-1);Check(window.currentFrame==(int)window.timeline.Value&&window.poseLabel.Text.Contains($"Frame {window.currentFrame+1}"),"Timeline scrubbing updates the visible stored animation frame");}
            string project=Path.Combine(newFolder,"exported-clothing");var selected=(ArmorDonor)window.donor.SelectedItem;var exported=ArmorProjects.Export(window.engine!,window.document!,project,selected.ClothingTableId,new ArmorProjectOptions());Check(File.Exists(Path.Combine(exported.ProjectFolder,"project.json"))&&exported.ReplacedParts.Length>0,"Reviewed fitting exports a separate usable clothing asset project");
            // Exercise the same save path with task-owned temporary OBJ/MTL/PNG and mask inputs,
            // then remove those originals to reproduce expiry of a ZIP extraction/temp mask.
            string scratch=Path.Combine(newFolder,"temporary-source"),scratchTextures=Path.Combine(scratch,"textures");Directory.CreateDirectory(scratchTextures);
            string pngPath=Path.Combine(scratchTextures,"color.png"),maskPath=Path.Combine(scratch,"regions.bin"),objPath=Path.Combine(scratch,"model.obj"),mtlPath=Path.Combine(scratch,"model.mtl");
            new PixelImage(2,2,[40,70,120,255,50,80,130,255,60,90,140,255,70,100,150,255]).SavePng(pngPath);File.WriteAllBytes(maskPath,[1,0,0,1]);
            ArmorGeometry.WriteObj(ArmorGeometry.GetSourceFaces(window.document!),objPath,"model.mtl");File.WriteAllText(mtlPath,"newmtl ac_slot_0\nmap_Kd textures/color.png\n");
            string objHash=Engine.Hash(objPath),pngHash=Engine.Hash(pngPath),maskHash=Engine.Hash(maskPath);
            window.document!.SourceObjPath=objPath;window.document.SourceSHA256=objHash;window.document.NativeClothingTableId=0;
            var material=window.document.Materials[0];material.TexturePath=pngPath;material.TextureSHA256=pngHash;material.UseNativeTexture=false;
            window.paletteInputs.Clear();window.paletteInputs[material.Index]=new ArmorPaletteInput{MaskPath=maskPath};
            string persistent=Path.Combine(newFolder,"persistent-fit.armor.json");window.SaveSessionTo(persistent);
            var persisted=ArmorGeometry.Load(persistent);var persistedUi=JsonFiles.Read<UiSession>(persistent+".ui.json");string assets=Path.GetFullPath(persistent+".assets")+Path.DirectorySeparatorChar;
            Check(persisted.Materials[0].TexturePath!.StartsWith(assets,StringComparison.OrdinalIgnoreCase)&&Engine.Hash(persisted.Materials[0].TexturePath!)==pngHash,"Save copies a referenced texture into a fresh sibling assets revision byte-exactly");
            Check(persistedUi.PaletteByMaterial[material.Index].MaskPath.StartsWith(assets,StringComparison.OrdinalIgnoreCase)&&Engine.Hash(persistedUi.PaletteByMaterial[material.Index].MaskPath)==maskHash,"Save copies region masks out of temporary storage");
            Check(persisted.SourceObjPath.StartsWith(assets,StringComparison.OrdinalIgnoreCase)&&Engine.Hash(persisted.SourceObjPath)==objHash&&Engine.Hash(objPath)==objHash&&Engine.Hash(pngPath)==pngHash,"Save retains the original source package and leaves input OBJ/PNG bytes unchanged");
            File.Delete(objPath);File.Delete(mtlPath);File.Delete(pngPath);File.Delete(maskPath);Directory.Delete(scratchTextures);Directory.Delete(scratch);
            window.LoadSessionPath(persistent);Check(File.Exists(window.document!.Materials[0].TexturePath)&&File.Exists(window.paletteInputs[material.Index].MaskPath)&&window.scene.Bounds.SizeZ>0,"Saved fit loads and previews after temporary textures and masks are removed");
            CompleteUi(window.UpdatePalettePreview,window.Dispatcher);Check(window.palettePixels.Count==1&&window.paletteInputs[material.Index].Converted!=null,"Saved persistent mask and PNG reconvert into an actual native indexed 3D preview after temp expiry");
            string persistedExport=Path.Combine(newFolder,"export-after-temp-expiry");var persistentProject=ArmorProjects.Export(window.engine!,window.document,persistedExport,selected.ClothingTableId,new ArmorProjectOptions{PaletteByMaterial=new(window.paletteInputs)});
            var exportedAssets=JsonFiles.Read<AssetProject>(Path.Combine(persistentProject.ProjectFolder,"project.json"));var indexed=exportedAssets.Records.Single(r=>r.ArmorIndexedImage!=null).ArmorIndexedImage!;
            Check(File.ReadAllBytes(Engine.SafePath(persistedExport,indexed.Indices)).SequenceEqual(window.paletteInputs[material.Index].Converted!.Indices)&&PixelImage.LoadPng(Engine.SafePath(persistedExport,indexed.PreviewPng)).Bgra.SequenceEqual(window.palettePixels[material.Index].Bgra),"Post-expiry project export preserves the same actual masked INDEX16 pixels and reviewed color preview");
            var importedAgain=ArmorGeometry.Create(window.engine!,window.document.SetupId);ArmorGeometry.ImportObj(importedAgain,window.document.SourceObjPath);
            Check(importedAgain.Materials.Any(m=>m.TexturePath!=null&&File.Exists(m.TexturePath))&&importedAgain.Triangles.Count==window.document.Triangles.Count,"Saved OBJ/MTL/texture package remains usable when fitting another body after temp expiry");
            string priorTexture=window.document.Materials[0].TexturePath!;window.SaveSessionTo(persistent);Check(window.document.Materials[0].TexturePath!=priorTexture&&File.Exists(priorTexture)&&Engine.Hash(priorTexture)==pngHash,"A later save creates another assets revision without overwriting prior saved assets");
            Check(window.view.Parent!=null&&window.triangles.Parent!=null,"Animated preview and assignment table remain in the same visible workspace");
            window.LoadSessionPath(session);
            var paintSource = window.document!;
            var paint = ArmorPainterWindow.Verify(window.engine!, paintSource, Path.Combine(newFolder, "Armor-Painter.png"), checks);
            var startMaterials = paintSource.Triangles.ToDictionary(triangle => triangle.Id, triangle => triangle.Material);
            CompleteUi(() => window.ApplyPainterEdits(paintSource, [paint]), window.Dispatcher);
            var painted = window.document!;
            var paintedTriangles = painted.Assignments.Where(assignment => assignment.PartIndex == paint.Key.Part)
                .Select(assignment => assignment.TriangleId).ToHashSet();
            Check(painted.Triangles.All(triangle => paintedTriangles.Contains(triangle.Id) || triangle.Material == startMaterials[triangle.Id]),
                "Applying paint preserves material indices on every other body part");
            string paintedSession = Path.Combine(newFolder, "painted-fit.armor.json");
            window.painterUndoLevels = 57;
            window.SaveSessionTo(paintedSession);
            window.painterUndoLevels = 30;
            window.LoadSessionPath(paintedSession);
            Check(window.painterUndoLevels == 57, "The selected undo depth is restored with the saved session");
            var savedStroke = window.document!.Materials.Single(item => !item.UseNativeTexture && item.TexturePath != null);
            Check(savedStroke.TexturePath!.StartsWith(Path.GetFullPath(paintedSession + ".assets") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                PixelImage.LoadPng(savedStroke.TexturePath).Bgra.SequenceEqual(paint.Image.Bgra),
                "A painted PNG saves with the session and reopens with the same pixels");
            Check(savedStroke.PaintLayerPath?.StartsWith(Path.GetFullPath(paintedSession + ".assets") + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase) == true, "The saved session carries its own editable layer archive");
            var restored = ArmorPaintLayerArchive.Load(savedStroke.PaintLayerPath!, savedStroke.PaintLayerSHA256);
            var expected = paint.Layers!;
            Check(restored.ActiveLayerId == expected.ActiveLayerId && restored.Basis.Bgra.SequenceEqual(expected.Basis.Bgra) &&
                restored.Layers.Count == expected.Layers.Count && restored.Layers.Zip(expected.Layers).All(pair =>
                    pair.First.Id == pair.Second.Id && pair.First.Name == pair.Second.Name &&
                    pair.First.Visible == pair.Second.Visible && pair.First.Opacity == pair.Second.Opacity && pair.First.BlendMode == pair.Second.BlendMode &&
                    pair.First.Image.Bgra.SequenceEqual(pair.Second.Image.Bgra)),
                "Saved layers reopen losslessly with their source pixels, order, names, visibility, opacity, and active layer");
            ArmorPainterWindow.VerifyReopened(window.engine!, window.document, paint.Key.Part, savedStroke.Index, paint.Image, checks);
            var paintedProject = ArmorProjects.Export(window.engine!,window.document,Path.Combine(newFolder,"export-painted-clothing"),selected.ClothingTableId,new ArmorProjectOptions());
            Check(File.Exists(Path.Combine(paintedProject.ProjectFolder,"project.json")), "The painted fitting exports via the normal clothing project workflow");
        }finally{window.dirty=false;window.DisposeWorkspace();window.Close();}
        Check(window.disposed&&!window.timer.IsEnabled,"Closing the builder releases playback and native DAT handles");return checks;
    }
    public static void CaptureForVerification(string dats,string outputPng,string? sessionPath=null,int width=1440,int height=960)
    {
        if(File.Exists(outputPng))throw new IOException("Preserve prior Armor Builder captures.");var window=new ArmorBuilderWindow(dats,sessionPath){captureMode=true,Width=width,Height=height};
        try{CompleteUi(window.Initialize,window.Dispatcher);if(sessionPath==null)CompleteUi(window.LoadExample,window.Dispatcher);window.timer.Stop();window.playing=false;var content=(FrameworkElement)window.Content;window.Content=null;var host=new Border{Child=content,Width=width,Height=height,Background=StudioTheme.Brush("WindowBg")};StudioTheme.ApplyTo(host);host.Measure(new(width,height));host.Arrange(new Rect(0,0,width,height));host.UpdateLayout();window.FitCamera();host.UpdateLayout();var image=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);image.Render(host);Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPng))!);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));using var stream=new FileStream(outputPng,FileMode.CreateNew);png.Save(stream);}finally{window.dirty=false;window.DisposeWorkspace();window.Close();}
    }
}
