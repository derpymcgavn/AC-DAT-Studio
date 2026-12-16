using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DatReaderWriter.DBObjs;
using DBObj=DatReaderWriter.Types.DBObj;

namespace ACAssetTool;

/// <summary>Native setup primitives, read-only mesh physics and isolated rigid-model fitting.</summary>
public sealed class CollisionWindow:Window
{
    public string ProjectFolder {get;}
    public uint? SelectedSetupId=>(setups.SelectedItem as SetupChoice)?.Id;
    private readonly string source;
    private readonly uint? preferred;
    private readonly ComboBox setups=new();
    private readonly ListBox primitives=new(){MinHeight=126,MaxHeight=170};
    private readonly TextBox[] xyz=[Number(),Number(),Number()];
    private readonly TextBox radius=Number(),height=Number(),padding=Number("0.02");
    private readonly TextBox[] metadata=[Number(),Number(),Number(),Number()];
    private readonly CheckBox show=new(){Content="Show collision",IsChecked=true};
    private readonly CheckBox selection=new(){Content="Selection bound"},sorting=new(){Content="Sorting bound"};
    private readonly CheckBox convert=new(){Content="Replace existing mesh BSP with primitives",Visibility=Visibility.Collapsed};
    private readonly CheckBox matchMetadata=new(){Content="Also update physics height / radius",IsChecked=false};
    private readonly TextBlock status=Text("Loading project…"),capability=Text(""),caption=Text(""),primitiveHint=Text("");
    private readonly AnimatedParticlePreview scene=new();
    private readonly StackPanel form=new();
    private readonly List<Button> buttons=[];
    private readonly Button apply,remove,fitModel;
    private readonly DispatcherTimer debounce=new(){Interval=TimeSpan.FromMilliseconds(230)};
    private Engine? engine;
    private IReadOnlyDictionary<uint,DBObj> objects=new Dictionary<uint,DBObj>();
    private SetupCollisionSnapshot? snapshot;
    private SetupCollisionEdit? draft;
    private Entry? currentEntry;
    private string savedSignature="",manifestHash="";
    private bool loading,busy,initialized,dirty,invalid,modelFitPending,disposed;
    private float modelFitPadding;
    private sealed record SetupChoice(uint Id,string Label){public override string ToString()=>Label;}
    private sealed record Entry(string Kind,int Index,string Label){public override string ToString()=>Label;}

    public CollisionWindow(string sourceDirectory,string projectFolder,uint? preferredSetup=null)
    {
        StudioTheme.Apply(this);source=sourceDirectory;ProjectFolder=Path.GetFullPath(projectFolder);preferred=preferredSetup;
        Title="Model and collision";Width=1440;Height=980;MinWidth=1120;MinHeight=760;
        var root=new DockPanel{Margin=new Thickness(16)};Content=root;
        var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        top.Children.Add(new TextBlock{Text="Model and collision",FontSize=25,FontWeight=FontWeights.SemiBold});
        top.Children.Add(Text("Edit native setup collision beside the animated model. Apply saves project changes; Build writes new DAT copies."));
        top.Children.Add(Row("Target setup",setups));
        var footer=new DockPanel{Margin=new Thickness(0,10,0,0)};DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};DockPanel.SetDock(actions,Dock.Right);footer.Children.Add(actions);
        actions.Children.Add(Button("Reload project",async()=>{if(DiscardDraft("reload the project"))await LoadProject(SelectedSetupId);}));
        actions.Children.Add(Button("Undo guided change",async()=>{if(DiscardDraft("undo the last guided change"))await Commit(()=>GuidedAssets.UndoLastChange(ProjectFolder));}));
        actions.Children.Add(Button("Reset native collision",async()=>{if(SelectedSetupId is uint id&&DiscardDraft("restore the preserved collision"))await Commit(()=>SetupCollisionEditing.Reset(source,ProjectFolder,id));}));
        apply=Button("Apply to project",Apply);apply.Style=StudioTheme.PrimaryButton;actions.Children.Add(apply);footer.Children.Add(status);
        var body=new Grid{Margin=new Thickness(0,8,0,0)};body.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});body.ColumnDefinitions.Add(new(){Width=new GridLength(420)});root.Children.Add(body);
        var viewport=new DockPanel{Margin=new Thickness(0,0,12,0)};body.Children.Add(viewport);DockPanel.SetDock(caption,Dock.Bottom);viewport.Children.Add(caption);viewport.Children.Add(scene);
        var panel=new Border{Background=StudioTheme.Brush("Panel"),BorderBrush=StudioTheme.Brush("Border"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10)};Grid.SetColumn(panel,1);body.Children.Add(panel);
        panel.Child=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Content=form};form.Margin=new Thickness(14);
        form.Children.Add(Heading("Collision layers"));var layers=new WrapPanel();layers.Children.Add(show);layers.Children.Add(selection);layers.Children.Add(sorting);form.Children.Add(layers);
        form.Children.Add(Text("Amber: spheres · Teal: flat-ended cylinders\nPink: native mesh BSP (read-only)\nBlue: selection · Purple: sorting · White: selected primitive"));
        form.Children.Add(Text("Selection and sorting bounds help picking and drawing order. They do not provide physical collision."));
        form.Children.Add(convert);form.Children.Add(primitives);
        var add=new WrapPanel();add.Children.Add(Button("+ Sphere",()=>Add(false)));add.Children.Add(Button("+ Cylinder",()=>Add(true)));remove=Button("Delete",Delete);add.Children.Add(remove);form.Children.Add(add);
        form.Children.Add(Row("Origin XYZ",Axis(xyz)));form.Children.Add(Row("Radius",radius));form.Children.Add(Row("Cylinder height",height));form.Children.Add(primitiveHint);
        form.Children.Add(Heading("Fit collision to the model"));form.Children.Add(Row("Padding",padding));
        var fits=new WrapPanel();foreach(var kind in Enum.GetValues<CollisionFitKind>()){var k=kind;fits.Children.Add(Button(kind.ToString(),()=>FitCollision(k)));}form.Children.Add(fits);
        form.Children.Add(matchMetadata);form.Children.Add(Text("Fits the placement pose, in setup coordinates. The upright capsule uses a cylinder and end spheres; short or flat models use one enclosing sphere. Step heights stay unchanged."));
        form.Children.Add(Heading("Fit the model to collision"));fitModel=Button("Preview rigid model fit",PreviewFitModel);form.Children.Add(fitModel);form.Children.Add(capability);
        form.Children.Add(Text("Uniform scale about the original grip pivot. Rigid single-part models only; native LOD chains and articulated rigs need a coordinated resize. Item / creature scale from ACE is excluded."));
        var details=new StackPanel();details.Children.Add(Row("Physics height",metadata[0]));details.Children.Add(Row("Physics radius",metadata[1]));details.Children.Add(Row("Step up",metadata[2]));details.Children.Add(Row("Step down",metadata[3]));details.Children.Add(Text("These are separate native physics metadata. Change them deliberately; the fit presets update height/radius only when the checkbox above is selected."));
        form.Children.Add(new Expander{Header="Physics metadata",Content=details,Margin=new Thickness(0,12,0,0)});
        setups.SelectionChanged+=async(_,_)=>{if(loading||busy||SelectedSetupId is not uint id)return;if(!DiscardDraft("switch models")){loading=true;setups.SelectedItem=setups.Items.Cast<SetupChoice>().FirstOrDefault(s=>s.Id==snapshot?.SetupId);loading=false;return;}await Guard(()=>LoadSetup(id));};
        primitives.SelectionChanged+=(_,_)=>SelectEntry();
        foreach(var input in xyz.Concat([radius,height,padding]).Concat(metadata))input.TextChanged+=(_,_)=>Invalidate();
        convert.Checked+=(_,_)=>Invalidate();convert.Unchecked+=(_,_)=>Invalidate();
        foreach(var check in new[]{show,selection,sorting}){check.Checked+=(_,_)=>Overlay();check.Unchecked+=(_,_)=>Overlay();}
        debounce.Tick+=(_,_)=>{debounce.Stop();RefreshDraft();};
        Loaded+=async(_,_)=>{if(initialized)return;initialized=true;await Guard(()=>LoadProject(preferred));};
        Closing+=(_,e)=>{if(busy||!DiscardDraft("close this editor"))e.Cancel=true;};
        Closed+=(_,_)=>DisposeScene();
        UpdateButtons();
    }
    private static TextBox Number(string value="0")=>new(){Text=value,MinWidth=62,Width=74,Margin=new Thickness(2),VerticalContentAlignment=VerticalAlignment.Center};
    private static TextBlock Text(string value)=>new(){Text=value,TextWrapping=TextWrapping.Wrap,Foreground=StudioTheme.Brush("Muted"),Margin=new Thickness(0,4,0,7)};
    private static TextBlock Heading(string value)=>new(){Text=value,FontSize=15,FontWeight=FontWeights.SemiBold,Foreground=StudioTheme.Brush("Accent"),Margin=new Thickness(0,12,0,7)};
    private static FrameworkElement Axis(TextBox[] fields){var row=new WrapPanel();foreach(var field in fields)row.Children.Add(field);return row;}
    private static FrameworkElement Row(string label,FrameworkElement field){var row=new DockPanel{Margin=new Thickness(0,4,0,4)};var title=Text(label);title.Width=112;title.VerticalAlignment=VerticalAlignment.Center;DockPanel.SetDock(title,Dock.Left);row.Children.Add(title);row.Children.Add(field);return row;}
    private Button Button(string text,Func<Task> action){var b=new Button{Content=text,Margin=new Thickness(2),Padding=new Thickness(9,6,9,6)};buttons.Add(b);b.Click+=async(_,_)=>await Guard(action);return b;}
    private async Task Guard(Func<Task> action){try{await action();}catch(Exception e){status.Text=e.GetBaseException().Message;}}
    private async Task Work(Action action)
    {
        busy=true;setups.IsEnabled=form.IsEnabled=false;UpdateButtons();Cursor=System.Windows.Input.Cursors.Wait;
        try{await Task.Run(action);}finally{busy=false;setups.IsEnabled=form.IsEnabled=true;Cursor=null;UpdateButtons();}
    }
    private async Task LoadProject(uint? selected)
    {
        AssetProject? project=null;IReadOnlyDictionary<uint,DBObj>? loaded=null;Engine? reader=null;
        try{await Work(()=>{project=JsonFiles.Read<AssetProject>(Path.Combine(ProjectFolder,"project.json"));if(project.RecordWorkspace)throw new InvalidDataException("Choose an exported setup asset project, rather than a raw record workspace.");reader=new Engine(source);loaded=reader.PreviewObjects(ProjectFolder);});}
        catch{reader?.Dispose();throw;}
        engine?.Dispose();engine=reader;objects=loaded!;var choices=objects.Values.OfType<Setup>().Select(s=>new SetupChoice(s.Id,$"{s.Id:X8} · {s.Parts.Count} part{(s.Parts.Count==1?"":"s")}")).OrderBy(s=>s.Id).ToArray();
        if(choices.Length==0)throw new InvalidDataException("This project contains no setup model.");
        manifestHash=Engine.Hash(Path.Combine(ProjectFolder,"project.json"));
        loading=true;setups.ItemsSource=choices;setups.SelectedItem=choices.FirstOrDefault(c=>c.Id==selected)??choices[0];loading=false;
        await LoadSetup(SelectedSetupId!.Value);
    }
    private async Task LoadSetup(uint id)
    {
        if(manifestHash.Length>0&&Engine.Hash(Path.Combine(ProjectFolder,"project.json"))!=manifestHash){await LoadProject(id);return;}
        SetupCollisionSnapshot? loaded=null;await Work(()=>loaded=SetupCollisionEditing.Get(source,ProjectFolder,id));InstallSnapshot(loaded!);
    }
    private void InstallSnapshot(SetupCollisionSnapshot loaded)
    {
        debounce.Stop();snapshot=loaded;draft=SetupCollisionEditing.Copy(loaded.Collision);loading=true;
        draft.Height=loaded.Height;draft.Radius=loaded.Radius;draft.StepUpHeight=loaded.StepUpHeight;draft.StepDownHeight=loaded.StepDownHeight;
        for(int i=0;i<4;i++)metadata[i].Text=F(new[]{loaded.Height,loaded.Radius,loaded.StepUpHeight,loaded.StepDownHeight}[i]);
        convert.Visibility=loaded.HasPhysicsBsp?Visibility.Visible:Visibility.Collapsed;convert.IsChecked=false;loading=false;
        savedSignature=Signature(draft);dirty=invalid=modelFitPending=false;manifestHash=Engine.Hash(Path.Combine(ProjectFolder,"project.json"));
        FillEntries();ShowSavedModel();status.Text="Saved project collision · Changes stay in this project until Build.";UpdateButtons();
    }
    private void ShowSavedModel()
    {
        if(engine==null||snapshot==null)return;scene.ConfigureAsset(engine,objects,objects[snapshot.SetupId]);
        var record=JsonFiles.Read<AssetProject>(Path.Combine(ProjectFolder,"project.json")).Records.FirstOrDefault(r=>JsonFiles.Id(r.Id)==snapshot.SetupId);
        if(record?.GeneratedTopology!=null)scene.UseGeneratedMotionPlayback();Overlay();
    }
    private void FillEntries(string? kind=null,int index=0)
    {
        if(draft==null)return;loading=true;var entries=draft.Spheres.Select((_,i)=>new Entry("Sphere",i,$"Sphere {i+1}")).Concat(draft.Cylinders.Select((_,i)=>new Entry("Cylinder",i,$"Cylinder {i+1}"))).Concat([new("Selection",0,"Selection bound · picking"),new("Sorting",0,"Sorting bound · draw order")]).ToArray();
        primitives.ItemsSource=entries;currentEntry=entries.FirstOrDefault(e=>e.Kind==kind&&e.Index==index)??entries[0];primitives.SelectedItem=currentEntry;loading=false;ShowEntry();
    }
    private void SelectEntry()
    {
        if(loading||draft==null)return;
        if(!RefreshDraft()){loading=true;primitives.SelectedItem=currentEntry;loading=false;return;}
        currentEntry=primitives.SelectedItem as Entry;ShowEntry();Overlay();
    }
    private void ShowEntry()
    {
        if(draft==null||currentEntry==null)return;loading=true;var (origin,r,h)=Value(draft,currentEntry);for(int i=0;i<3;i++)xyz[i].Text=F(origin[i]);radius.Text=F(r);height.Text=F(h);height.IsEnabled=currentEntry.Kind=="Cylinder";
        if(currentEntry.Kind=="Selection")selection.IsChecked=true;if(currentEntry.Kind=="Sorting")sorting.IsChecked=true;
        primitiveHint.Text=currentEntry.Kind=="Cylinder"?"Origin is the center of the flat bottom. Height extends upward along +Z; native cylinders do not have rounded caps.":currentEntry.Kind is "Selection" or "Sorting"?"This bound is separate from physical collision; radius zero disables its overlay.":"Sphere origin and radius are in native setup units.";loading=false;UpdateButtons();
    }
    private static (float[] Origin,float Radius,float Height) Value(SetupCollisionEdit d,Entry e)=>e.Kind switch {"Sphere"=>(d.Spheres[e.Index].Origin,d.Spheres[e.Index].Radius,0),"Cylinder"=>(d.Cylinders[e.Index].Origin,d.Cylinders[e.Index].Radius,d.Cylinders[e.Index].Height),"Selection"=>(d.SelectionSphere.Origin,d.SelectionSphere.Radius,0),_=>(d.SortingSphere.Origin,d.SortingSphere.Radius,0)};
    private SetupCollisionEdit ReadDraft()
    {
        var d=SetupCollisionEditing.Copy(draft??throw new InvalidDataException("Select a setup first."));
        if(currentEntry is {} e){float[] p=xyz.Select(N).ToArray();float r=N(radius);switch(e.Kind){case "Sphere":d.Spheres[e.Index]=new(){Origin=p,Radius=r};break;case "Cylinder":d.Cylinders[e.Index]=new(){Origin=p,Radius=r,Height=N(height)};break;case "Selection":d.SelectionSphere=new(){Origin=p,Radius=r};break;case "Sorting":d.SortingSphere=new(){Origin=p,Radius=r};break;}}
        d.ReplacePhysicsBsp=convert.IsChecked==true;d.Height=N(metadata[0]);d.Radius=N(metadata[1]);d.StepUpHeight=N(metadata[2]);d.StepDownHeight=N(metadata[3]);SetupCollisionEditing.ValidateEdit(d);_ = FitPadding();return d;
    }
    private static string F(float x)=>x.ToString("R",CultureInfo.InvariantCulture);
    private static float N(TextBox box)=>float.TryParse(box.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out var x)&&float.IsFinite(x)?x:throw new InvalidDataException("Enter a finite number. The last valid preview is kept.");
    private float FitPadding(){float value=N(padding);if(value<0)throw new InvalidDataException("Padding cannot be negative.");return value;}
    private static string Signature(SetupCollisionEdit edit)=>JsonSerializer.Serialize(edit,JsonFiles.Options);
    private void Invalidate(){if(loading||busy||draft==null)return;dirty=true;debounce.Stop();debounce.Start();}
    private bool RefreshDraft()
    {
        if(loading||draft==null)return true;
        try{var next=ReadDraft();if(modelFitPending&&(Signature(next)!=Signature(draft)||FitPadding()!=modelFitPadding)){modelFitPending=false;ShowSavedModel();}draft=next;invalid=false;dirty=modelFitPending||Signature(draft)!=savedSignature;Overlay();status.Text=modelFitPending?"Unsaved rigid model fit · Apply saves the isolated model and collision together.":dirty?"Unsaved collision draft · Apply saves to this project.":"Saved collision · No unsaved changes.";UpdateButtons();return true;}
        catch(Exception e){invalid=true;dirty=true;status.Text=e.GetBaseException().Message+" Apply is disabled until the input is valid.";UpdateButtons();return false;}
    }
    private void Overlay()
    {
        if(loading||draft==null||disposed)return;
        try{scene.ShowCollision=show.IsChecked==true;scene.SetCollisionDraft(draft,selection.IsChecked==true,sorting.IsChecked==true,currentEntry?.Kind=="Sphere"?currentEntry.Index:-1,currentEntry?.Kind=="Cylinder"?currentEntry.Index:-1);caption.Text=$"Native units · placement-pose fitting · {snapshot?.ModelPoints.Length:N0} sampled drawing vertices. Model and collision can be inspected together during animation. Item scale is excluded.";}
        catch(Exception e){status.Text=e.GetBaseException().Message;}
    }
    private void UpdateButtons()
    {
        foreach(var b in buttons)b.IsEnabled=!busy;apply.IsEnabled=!busy&&draft!=null&&!invalid&&(dirty||modelFitPending);remove.IsEnabled=!busy&&currentEntry?.Kind is "Sphere" or "Cylinder";
        bool can=draft!=null&&snapshot?.PartCount==1&&!snapshot.HasVisualLod&&(!snapshot.HasPhysicsBsp||draft.ReplacePhysicsBsp)&&SetupCollisionEditing.IsFitTarget(draft);fitModel.IsEnabled=!busy&&!invalid&&can;
        capability.Text=snapshot==null?"":can?"Preview computes a temporary scale. Apply makes a private mesh; shared source assets and native grip frames stay unchanged.":snapshot.PartCount!=1?"Articulated model: fit collision to the model instead.":snapshot.HasVisualLod?"Native LOD chain: fitting one level would change size with distance.":snapshot.HasPhysicsBsp&&draft?.ReplacePhysicsBsp!=true?"Explicit BSP conversion is required before fitting the model.":"Choose one sphere, one cylinder, or a matching capsule preset. Arbitrary unions can contain gaps.";
    }
    private Task Add(bool cylinder)
    {
        if(!RefreshDraft()||draft==null||snapshot==null)return Task.CompletedTask;if(modelFitPending){modelFitPending=false;ShowSavedModel();}
        if(draft.Spheres.Count+draft.Cylinders.Count>=256)throw new InvalidDataException("Use at most 256 collision primitives.");
        var fit=SetupCollisionEditing.FitToModel(snapshot.ModelPoints,cylinder?CollisionFitKind.Cylinder:CollisionFitKind.Sphere,FitPadding()).Collision;
        if(cylinder){draft.Cylinders.Add(fit.Cylinders[0]);FillEntries("Cylinder",draft.Cylinders.Count-1);}else{draft.Spheres.Add(fit.Spheres[0]);FillEntries("Sphere",draft.Spheres.Count-1);}dirty=true;Overlay();UpdateButtons();return Task.CompletedTask;
    }
    private Task Delete()
    {
        if(!RefreshDraft()||draft==null||currentEntry==null)return Task.CompletedTask;if(currentEntry.Kind=="Sphere")draft.Spheres.RemoveAt(currentEntry.Index);else if(currentEntry.Kind=="Cylinder")draft.Cylinders.RemoveAt(currentEntry.Index);else return Task.CompletedTask;
        if(modelFitPending){modelFitPending=false;ShowSavedModel();}dirty=true;FillEntries();Overlay();UpdateButtons();return Task.CompletedTask;
    }
    private Task FitCollision(CollisionFitKind kind)
    {
        if(!RefreshDraft()||snapshot==null||draft==null)return Task.CompletedTask;
        var result=SetupCollisionEditing.FitToModel(snapshot.ModelPoints,kind,FitPadding());var next=result.Collision;next.ReplacePhysicsBsp=draft.ReplacePhysicsBsp;next.Height=draft.Height;next.Radius=draft.Radius;next.StepUpHeight=draft.StepUpHeight;next.StepDownHeight=draft.StepDownHeight;
        if(matchMetadata.IsChecked==true){next.Height=result.Height;next.Radius=result.Radius;loading=true;metadata[0].Text=F(result.Height);metadata[1].Text=F(result.Radius);loading=false;}
        if(modelFitPending){modelFitPending=false;ShowSavedModel();}draft=next;dirty=true;FillEntries();Overlay();status.Text=result.Message;UpdateButtons();return Task.CompletedTask;
    }
    private Task PreviewFitModel()
    {
        if(!RefreshDraft()||engine==null||snapshot==null||draft==null)return Task.CompletedTask;
        var result=SetupCollisionEditing.PlanModelFit(snapshot,draft,snapshot.NativePivot,FitPadding());var preview=SetupCollisionEditing.PreviewModelFit(engine,objects,snapshot.SetupId,draft,FitPadding());scene.ConfigureAsset(engine,preview,preview[snapshot.SetupId]);modelFitPadding=FitPadding();modelFitPending=true;dirty=true;Overlay();status.Text="UNSAVED MODEL FIT · "+result.Message;UpdateButtons();return Task.CompletedTask;
    }
    private async Task Apply()
    {
        debounce.Stop();if(!RefreshDraft()||draft==null||SelectedSetupId is not uint id)return;var copy=SetupCollisionEditing.Copy(draft);bool fit=modelFitPending;float pad=FitPadding();
        await Commit(()=>fit?SetupCollisionEditing.FitModel(source,ProjectFolder,id,copy,pad):SetupCollisionEditing.Save(source,ProjectFolder,id,copy));
    }
    private async Task Commit(Func<GuidedChangeResult> operation)
    {
        EnsureCurrent();GuidedChangeResult? result=null;uint? selected=SelectedSetupId;await Work(()=>result=operation());dirty=false;await LoadProject(selected);status.Text=result!.Message;
    }
    private void EnsureCurrent(){if(Engine.Hash(Path.Combine(ProjectFolder,"project.json"))!=manifestHash)throw new InvalidDataException("The project changed outside this editor. Reload before applying a draft.");}
    private bool DiscardDraft(string action)=>!dirty||MessageBox.Show(this,$"There are unsaved collision or model-fit changes. Discard them and {action}?","Unsaved collision draft",MessageBoxButton.YesNo,MessageBoxImage.Question)==MessageBoxResult.Yes;
    private void DisposeScene(){if(disposed)return;disposed=true;debounce.Stop();scene.Dispose();engine?.Dispose();engine=null;}

    private static CollisionWindow VerificationWindow(string source,string folder,uint setupId)
    {
        var window=new CollisionWindow(source,folder,setupId){initialized=true,loading=true};window.engine=new Engine(source);window.objects=window.engine.PreviewObjects(folder);var setup=(Setup)window.objects[setupId];var choice=new SetupChoice(setupId,$"{setupId:X8} · {setup.Parts.Count} part{(setup.Parts.Count==1?"":"s")}");window.setups.ItemsSource=new[]{choice};window.setups.SelectedItem=choice;window.loading=false;window.InstallSnapshot(SetupCollisionEditing.Get(source,folder,setupId));return window;
    }
    public static void CaptureForVerification(string source,string folder,uint setupId,string outputPng,int width=1440,int height=980)
    {
        var window=VerificationWindow(source,folder,setupId);
        try{window.FitCollision(CollisionFitKind.Capsule).GetAwaiter().GetResult();window.selection.IsChecked=true;window.scene.SetCameraView(-135,.65);var content=(FrameworkElement)window.Content;window.Content=null;var surface=new Border{Width=width,Height=height,Background=window.Background,Child=content};StudioTheme.ApplyTo(surface);surface.Measure(new Size(width,height));surface.Arrange(new Rect(0,0,width,height));surface.UpdateLayout();window.scene.AdvanceForVerification(.7);surface.UpdateLayout();var image=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);image.Render(surface);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPng))!);using var stream=File.Create(outputPng);png.Save(stream);}
        finally{window.DisposeScene();}
    }
    public static IReadOnlyList<string> VerifyGuidedFlow(string source,string folder,uint setupId)
    {
        var results=new List<string>();string hash=Engine.Hash(Path.Combine(folder,"project.json"));var window=VerificationWindow(source,folder,setupId);
        void Check(bool ok,string message){if(!ok)throw new InvalidDataException("Collision UI: "+message);results.Add(message);}
        void Pump(){var frame=new DispatcherFrame();var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(320)};timer.Tick+=(_,_)=>{timer.Stop();frame.Continue=false;};timer.Start();Dispatcher.PushFrame(frame);}
        try
        {
            Check(window.scene.DisplayedSetupId==setupId&&window.scene.ShowCollision,"Permanent model preview includes native collision");window.FitCollision(CollisionFitKind.Sphere).GetAwaiter().GetResult();int revision=window.scene.ConfigurationRevision;
            window.radius.Text="0.23";Pump();Check(window.draft!.Spheres[0].Radius==.23f&&window.scene.ConfigurationRevision==revision,"Debounced primitive editing updates overlay without model reload");var last=window.draft;window.radius.Text="-";Pump();Check(ReferenceEquals(last,window.draft)&&!window.apply.IsEnabled,"Incomplete numeric input keeps last valid overlay and disables Apply");
            window.radius.Text="0.3";Pump();Check(window.draft!.Spheres[0].Radius==.3f&&window.apply.IsEnabled,"Corrected numeric input resumes draft preview");window.selection.IsChecked=true;window.sorting.IsChecked=true;Check(window.scene.ConfigurationRevision==revision,"Selection and sorting overlays do not reset animation");
            window.Add(true).GetAwaiter().GetResult();Check(window.draft!.Cylinders.Count==1,"Add cylinder creates a native flat-ended primitive");window.Delete().GetAwaiter().GetResult();Check(window.draft!.Cylinders.Count==0,"Delete removes only the selected physical primitive");
            window.primitives.SelectedIndex=0;window.xyz[0].Text=F(window.snapshot!.NativePivot.X);window.xyz[1].Text=F(window.snapshot.NativePivot.Y);window.xyz[2].Text=F(window.snapshot.NativePivot.Z);window.radius.Text="0.6";Pump();window.PreviewFitModel().GetAwaiter().GetResult();
            Check(window.modelFitPending&&window.dirty&&window.scene.ConfigurationRevision>revision,"Rigid model fitting previews actual isolated geometry and remains a dirty draft");window.RefreshDraft();Check(window.dirty&&window.modelFitPending,"Validating an unchanged fit retains the unsaved-model close guard");
            window.padding.Text="0.04";Pump();Check(!window.modelFitPending,"Changing fit padding discards stale scaled preview before a new fit");
            Check(Engine.Hash(Path.Combine(folder,"project.json"))==hash,"All draft controls and fitting previews leave project files unchanged");return results;
        }
        finally{window.DisposeScene();}
    }
}

