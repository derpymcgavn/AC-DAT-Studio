using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Lib.IO;
using DBObj=DatReaderWriter.Types.DBObj;

namespace ACAssetTool;

/// <summary>Debounced, validated live edits. Preview changes never write the project.</summary>
public sealed class ParticleEditorWindow:Window
{
    public event Action<uint,ParticleEmitter>? LivePreviewChanged;
    public event Action? ProjectSaved;
    private readonly string sourceDirectory,projectFolder;
    private readonly bool previewOnly;
    private readonly uint? preferredSetup;
    private readonly ParticleAttachmentOptions? pendingBinding;
    private AssetProject project;
    private readonly ComboBox selected=new(){MinWidth=170};
    private readonly ComboBox setupChoice=new(){MinWidth=230};
    private readonly ComboBox anchorChoice=new(){MinWidth=170};
    private readonly StackPanel fields=new();
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap};
    private readonly CheckBox live=new(){Content="Live preview",IsChecked=true,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,0,0)};
    private readonly AnimatedParticlePreview scene=new();
    private readonly Dictionary<string,FrameworkElement> inputs=[];
    private readonly DispatcherTimer debounce=new(){Interval=TimeSpan.FromMilliseconds(250)};
    private IReadOnlyDictionary<uint,DBObj>? staged;
    private ParticleEmitter? baseline,active;
    private bool loading,dirty;
    private string? currentId,loadedRecordJsonHash,loadedParticleSnapshot;
    private sealed record Option(int Value,string Text){public override string ToString()=>Text;}
    private sealed record SetupOption(uint? Id,string Label){public override string ToString()=>Label;}
    private sealed record AnchorOption(int Part,string Label){public override string ToString()=>Label;}
    private static readonly Dictionary<string,string> Labels=new()
    {
        [nameof(ParticleEdit.EmitterType)]="Emission mode",[nameof(ParticleEdit.ParticleType)]="Motion model",
        [nameof(ParticleEdit.GfxObjId)]="Software mesh ID",[nameof(ParticleEdit.HwGfxObjId)]="Hardware mesh ID",
        [nameof(ParticleEdit.Birthrate)]="Birth interval (seconds or meters)",[nameof(ParticleEdit.MaxParticles)]="Maximum live particles",
        [nameof(ParticleEdit.InitialParticles)]="Initial burst count",[nameof(ParticleEdit.TotalParticles)]="Total count (0 = unlimited)",
        [nameof(ParticleEdit.TotalSeconds)]="Duration seconds (0 = unlimited)",[nameof(ParticleEdit.Lifespan)]="Particle lifespan (seconds)",
        [nameof(ParticleEdit.LifespanRand)]="Lifespan randomness ±seconds",[nameof(ParticleEdit.OffsetDir)]="Offset direction XYZ",
        [nameof(ParticleEdit.MinOffset)]="Offset minimum",[nameof(ParticleEdit.MaxOffset)]="Offset maximum",
        [nameof(ParticleEdit.A)]="Motion vector A XYZ",[nameof(ParticleEdit.B)]="Motion vector B XYZ",[nameof(ParticleEdit.C)]="Motion vector C XYZ",
        [nameof(ParticleEdit.MinA)]="A magnitude minimum",[nameof(ParticleEdit.MaxA)]="A magnitude maximum",
        [nameof(ParticleEdit.MinB)]="B magnitude minimum",[nameof(ParticleEdit.MaxB)]="B magnitude maximum",
        [nameof(ParticleEdit.MinC)]="C magnitude minimum",[nameof(ParticleEdit.MaxC)]="C magnitude maximum",
        [nameof(ParticleEdit.StartScale)]="Start scale",[nameof(ParticleEdit.FinalScale)]="Final scale",[nameof(ParticleEdit.ScaleRand)]="Scale randomness ±",
        [nameof(ParticleEdit.StartTrans)]="Start transparency (0 opaque)",[nameof(ParticleEdit.FinalTrans)]="End transparency (1 invisible)",
        [nameof(ParticleEdit.TransRand)]="Transparency randomness ±",[nameof(ParticleEdit.IsParentLocal)]="Follow parent/source movement"
    };

    public ParticleEditorWindow(string sourceDirectory,string projectFolder,bool previewOnly=false,uint? setupId=null,uint? emitterId=null,ParticleAttachmentOptions? pending=null)
    {
        StudioTheme.Apply(this);
        this.sourceDirectory=sourceDirectory;this.projectFolder=Path.GetFullPath(projectFolder);this.previewOnly=previewOnly;preferredSetup=setupId;pendingBinding=pending;
        project=JsonFiles.Read<AssetProject>(Path.Combine(this.projectFolder,"project.json"));
        Title=previewOnly?"AC DAT Studio — Temporary Live Particle Preview":"AC DAT Studio — Live Particle FX Editor";
        Width=1420;Height=940;MinWidth=1120;MinHeight=760;
        var root=new DockPanel{Margin=new Thickness(18)};Content=root;
        var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        top.Children.Add(new TextBlock{Text="Live particle FX editor",FontSize=26,FontWeight=FontWeights.SemiBold});
        top.Children.Add(new TextBlock{Text=previewOnly?"Temporary preview: changes here are discarded on close. The attachment project stays unchanged.":"Valid edits update the running preview automatically. Save project writes the emitter settings; Build creates separate DAT copies.",Foreground=StudioTheme.Brush("Muted"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,12)});
        var actions=new WrapPanel{Margin=new Thickness(0,0,0,8)};top.Children.Add(actions);actions.Children.Add(selected);
        actions.Children.Add(Button("Apply to preview",ApplyPreview));actions.Children.Add(Button("Save project",SaveProject,previewOnly));actions.Children.Add(Button("Undo last project change",UndoProject,previewOnly));actions.Children.Add(live);
        var context=new WrapPanel{Margin=new Thickness(0,0,0,8)};top.Children.Add(context);
        context.Children.Add(new TextBlock{Text="Preview setup ",VerticalAlignment=VerticalAlignment.Center});context.Children.Add(setupChoice);
        context.Children.Add(new TextBlock{Text=" Unbound emitter anchor ",VerticalAlignment=VerticalAlignment.Center});context.Children.Add(anchorChoice);
        context.Children.Add(new TextBlock{Text="Preview placement does not create an attachment.",Foreground=StudioTheme.Brush("Muted"),VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(9,0,0,0)});
        var bottom=new StackPanel();DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
        bottom.Children.Add(new TextBlock{Text="Approximate textured sprites with model depth. Client hooks, collision and exact particle mesh rendering still need an in-game check.",Foreground=StudioTheme.Brush("Muted"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,5)});bottom.Children.Add(status);
        var body=new Grid();body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(350)});body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});root.Children.Add(body);
        body.Children.Add(new Border{Background=StudioTheme.Brush("Panel"),BorderBrush=StudioTheme.Brush("Border"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(12),Margin=new Thickness(0,0,14,0),Padding=new Thickness(14),Child=new ScrollViewer{Content=fields,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled}});Grid.SetColumn(scene,1);body.Children.Add(scene);
        var choices=project.Records.Where(r=>r.Kind==nameof(Setup)&&r.Setup!=null).Select(r=>new SetupOption(JsonFiles.Id(r.Id),$"{r.Id} · {r.Setup!.Parts.Count} parts")).Prepend(new SetupOption(null,"Emitter only")).ToArray();
        setupChoice.ItemsSource=choices;setupChoice.SelectedItem=choices.FirstOrDefault(c=>c.Id==setupId)??choices.FirstOrDefault(c=>c.Id.HasValue)??choices[0];ResetAnchors();
        selected.ItemsSource=project.Records.Where(r=>r.Kind==nameof(ParticleEmitter)).Select(r=>r.Id).ToArray();
        debounce.Tick+=(_,_)=>{debounce.Stop();try{ApplyPreview();}catch(Exception ex){status.Text="Waiting for a valid edit · "+ex.GetBaseException().Message+" The last valid preview keeps playing.";}};
        selected.SelectionChanged+=(_,_)=>LoadSelection();
        setupChoice.SelectionChanged+=(_,_)=>{if(loading)return;ResetAnchors();TryConfigureScene();};
        anchorChoice.SelectionChanged+=(_,_)=>{if(!loading)TryConfigureScene();};
        live.Checked+=(_,_)=>QueuePreview();live.Unchecked+=(_,_)=>debounce.Stop();
        selected.SelectedItem=emitterId.HasValue?selected.Items.Cast<string>().FirstOrDefault(s=>JsonFiles.Id(s)==emitterId.Value):null;
        if(selected.SelectedItem==null)selected.SelectedIndex=selected.Items.Count>0?0:-1;
        if(selected.Items.Count==0)status.Text="This project contains no emitter records. Export an emitter or attach one to a setup first.";
        Closing+=(_,args)=>{if(!previewOnly&&dirty&&MessageBox.Show(this,"Discard unsaved particle edits?","Particle editor",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)args.Cancel=true;};
        Closed+=(_,_)=>{debounce.Stop();scene.Dispose();};
    }
    private Button Button(string text,Action action,bool disabled=false)
    {
        var button=new Button{Content=text,IsEnabled=!disabled,Padding=new Thickness(10,5,10,5),Margin=new Thickness(6,0,0,0)};
        if(text=="Save project")button.Style=StudioTheme.PrimaryButton;
        button.Click+=(_,_)=>{try{action();}catch(Exception ex){status.Text=ex.GetBaseException().Message;MessageBox.Show(this,status.Text,"Particle edit",MessageBoxButton.OK,MessageBoxImage.Error);}};return button;
    }
    private void ResetAnchors()
    {
        bool wasLoading=loading;loading=true;var chosen=setupChoice.SelectedItem as SetupOption;var setup=project.Records.FirstOrDefault(r=>chosen?.Id==JsonFiles.Id(r.Id))?.Setup;
        anchorChoice.ItemsSource=Enumerable.Range(0,setup?.Parts.Count??0).Select(i=>new AnchorOption(i,$"Part {i}")).Prepend(new AnchorOption(-1,"Whole object")).ToArray();anchorChoice.SelectedIndex=0;loading=wasLoading;
    }
    private void LoadSelection()
    {
        if(loading||selected.SelectedItem is not string id)return;debounce.Stop();
        try
        {
            if(!previewOnly&&dirty&&MessageBox.Show(this,"Discard unsaved form changes and open another emitter?","Particle editor",MessageBoxButton.YesNo)!=MessageBoxResult.Yes){loading=true;selected.SelectedItem=currentId;loading=false;return;}
            var record=project.Records.Single(r=>r.Id==id);baseline=new ParticleEmitter();baseline.Unpack(new DatBinReader(File.ReadAllBytes(Engine.SafePath(projectFolder,record.Binary))));baseline.Id=JsonFiles.Id(record.Id);
            loadedRecordJsonHash=null;
            if(record.RecordJson!=null)
            {
                var path=Engine.SafePath(projectFolder,record.RecordJson);loadedRecordJsonHash=Engine.Hash(path);
                if(record.Particle!=null&&record.ParticleDocumentHash!=null&&record.ParticleDocumentHash!=loadedRecordJsonHash)throw new InvalidDataException("Structured record JSON conflicts with the previous FX save. Restore matching JSON, or export a fresh project and reapply the edits.");
                if(loadedRecordJsonHash!=record.RecordJsonHash)RecordCodec.Apply(baseline,File.ReadAllText(path));
            }
            active=ParticleEditing.Copy(baseline);ParticleEditing.Apply(active,record);var dto=new AssetRecord();ParticleEditing.Export(active,dto);
            currentId=id;loadedParticleSnapshot=JsonSerializer.Serialize(record.Particle,JsonFiles.Options);BuildForm(dto.Particle!);dirty=false;
            if(TryConfigureScene())status.Text=$"Editing {id} · Live preview waits 250 ms for a valid edit. "+(previewOnly?"Temporary edits are discarded on close.":"Save project retains the changes.");
        }
        catch(Exception ex){baseline=active=null;currentId=null;inputs.Clear();fields.Children.Clear();dirty=false;status.Text=ex.GetBaseException().Message;}
    }
    private void BuildForm(ParticleEdit edit)
    {
        loading=true;fields.Children.Clear();inputs.Clear();
        foreach(var property in typeof(ParticleEdit).GetProperties())
        {
            var row=new StackPanel{Margin=new Thickness(0,0,0,9)};row.Children.Add(new TextBlock{Text=Labels.GetValueOrDefault(property.Name,property.Name),FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,3)});FrameworkElement input;
            if(property.Name is nameof(ParticleEdit.EmitterType) or nameof(ParticleEdit.ParticleType))
            {
                var type=property.Name==nameof(ParticleEdit.EmitterType)?typeof(EmitterType):typeof(ParticleType);
                var options=Enum.GetValues(type).Cast<object>().Select(v=>new Option(Convert.ToInt32(v),$"{Convert.ToInt32(v)} — {v}")).Where(o=>property.Name!=nameof(ParticleEdit.ParticleType)||o.Value<13).ToList();
                int value=(int)property.GetValue(edit)!;if(options.All(o=>o.Value!=value))options.Add(new(value,$"{value} — preserved retail value"));
                var combo=new ComboBox{ItemsSource=options,SelectedItem=options.Single(o=>o.Value==value)};combo.SelectionChanged+=(_,_)=>Edited();input=combo;
            }
            else if(property.PropertyType==typeof(bool)){var check=new CheckBox{IsChecked=(bool)property.GetValue(edit)!};check.Checked+=(_,_)=>Edited();check.Unchecked+=(_,_)=>Edited();input=check;}
            else
            {
                var value=property.GetValue(edit);var text=value is float[] vector?string.Join(", ",vector.Select(v=>v.ToString("R",CultureInfo.InvariantCulture))):Convert.ToString(value,CultureInfo.InvariantCulture)??"";
                var box=new TextBox{Text=text,Padding=new Thickness(4)};box.TextChanged+=(_,_)=>Edited();input=box;
            }
            inputs[property.Name]=input;row.Children.Add(input);fields.Children.Add(row);
        }
        loading=false;
    }
    private void Edited(){if(loading)return;dirty=true;QueuePreview();}
    private void QueuePreview(){debounce.Stop();if(!loading&&live.IsChecked==true&&baseline!=null)debounce.Start();}
    private ParticleEdit ReadForm()
    {
        var edit=new ParticleEdit();
        foreach(var property in typeof(ParticleEdit).GetProperties())
        {
            object value;
            if(inputs[property.Name] is ComboBox combo)value=((Option)combo.SelectedItem).Value;
            else if(inputs[property.Name] is CheckBox check)value=check.IsChecked==true;
            else
            {
                string text=((TextBox)inputs[property.Name]).Text.Trim();
                try{value=property.PropertyType==typeof(float[])?text.Split(new[]{',',' ',';'},StringSplitOptions.RemoveEmptyEntries).Select(v=>float.Parse(v,CultureInfo.InvariantCulture)).ToArray():property.PropertyType==typeof(string)?text:Convert.ChangeType(text,property.PropertyType,CultureInfo.InvariantCulture);}
                catch(Exception ex)when(ex is FormatException or OverflowException){throw new InvalidDataException($"Enter a valid value for {Labels.GetValueOrDefault(property.Name,property.Name)}.");}
            }
            property.SetValue(edit,value);
        }
        return edit;
    }
    private void ApplyPreview()
    {
        debounce.Stop();if(baseline==null||currentId==null)return;
        var candidate=ParticleEditing.Copy(baseline);ParticleEditing.Apply(candidate,new AssetRecord{Particle=ReadForm()});
        scene.SetEmitterOverride(JsonFiles.Id(currentId),candidate);active=candidate;status.Text=$"Live preview updated · {currentId} · "+(previewOnly?"Temporary edits are discarded on close.":"Changes remain in memory until Save project.");LivePreviewChanged?.Invoke(JsonFiles.Id(currentId),ParticleEditing.Copy(candidate));
    }
    private bool TryConfigureScene(){if(active==null||currentId==null)return false;try{ConfigureScene();return true;}catch(Exception ex){status.Text="Preview unavailable: "+ex.GetBaseException().Message;return false;}}
    private void ConfigureScene()
    {
        using var engine=new Engine(sourceDirectory);
        staged??=project.RecordWorkspace?new Dictionary<uint,DBObj>{{active!.Id,active}}:engine.PreviewObjects(projectFolder);
        uint? setup=(setupChoice.SelectedItem as SetupOption)?.Id;uint emitter=JsonFiles.Id(currentId!);ParticleAttachmentOptions? pending=null;uint? replace=null;
        if(setup.HasValue)
        {
            if(pendingBinding!=null&&setup==preferredSetup)
            {
                pending=new(){AttachmentId=pendingBinding.AttachmentId,PartIndex=pendingBinding.PartIndex,EmitterId=emitter,Delay=pendingBinding.Delay,Position=(float[])pendingBinding.Position.Clone(),RotationDegrees=(float[])pendingBinding.RotationDegrees.Clone()};
                if(pending.AttachmentId!=null)replace=project.Records.SelectMany(r=>r.GuidedParticleScript?.Attachments??[]).FirstOrDefault(a=>a.Id==pending.AttachmentId&&a.SetupId==setup.Value)?.EmitterId;
            }
            else
            {
                var target=(Setup)staged[setup.Value];var script=staged.GetValueOrDefault(target.DefaultScript.DataId) as PhysicsScript??(target.DefaultScript.DataId==0?null:engine.Dats.Get<PhysicsScript>(target.DefaultScript));
                bool bound=script?.ScriptData.Select(d=>d.Hook).OfType<DatReaderWriter.Types.CreateParticleHook>().Any(h=>h.EmitterInfoId.DataId==emitter)==true;
                if(!bound)pending=new(){EmitterId=emitter,PartIndex=(anchorChoice.SelectedItem as AnchorOption)?.Part??-1};
            }
        }
        scene.Configure(engine,staged,setup,emitter,pending,replace);if(setup.HasValue&&project.Records.Any(r=>JsonFiles.Id(r.Id)==setup.Value&&r.GeneratedTopology!=null))scene.UseGeneratedMotionPlayback();scene.SetEmitterOverride(emitter,active!);
    }
    private void SaveProject()
    {
        if(previewOnly||baseline==null||currentId==null)return;ApplyPreview();
        var result=GuidedAssets.SaveParticleEmitter(sourceDirectory,projectFolder,JsonFiles.Id(currentId),ReadForm(),loadedParticleSnapshot!,loadedRecordJsonHash);
        project=JsonFiles.Read<AssetProject>(Path.Combine(projectFolder,"project.json"));var target=project.Records.Single(r=>r.Id==currentId);
        loadedParticleSnapshot=JsonSerializer.Serialize(target.Particle,JsonFiles.Options);dirty=false;staged=null;
        status.Text=result.Message+" The current animation and camera keep playing.";ProjectSaved?.Invoke();
    }
    private void UndoProject()
    {
        if(previewOnly)return;
        if(dirty&&MessageBox.Show(this,"Discard unsaved form edits and undo the last project change?","Particle editor",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        var result=GuidedAssets.UndoLastChange(projectFolder);project=JsonFiles.Read<AssetProject>(Path.Combine(projectFolder,"project.json"));staged=null;dirty=false;
        LoadSelection();status.Text=result.Message;ProjectSaved?.Invoke();
    }
    public static void CaptureForVerification(string source,string folder,uint? setupId,uint emitterId,string png,int width=1400,int height=900)
    {
        var window=new ParticleEditorWindow(source,folder,true,setupId,emitterId);var content=(FrameworkElement)window.Content;window.Content=null;
        var surface=new Border{Background=window.Background,Child=content,Width=width,Height=height};StudioTheme.ApplyTo(surface);surface.SetValue(System.Windows.Documents.TextElement.ForegroundProperty,window.Foreground);
        surface.Measure(new Size(width,height));surface.Arrange(new Rect(0,0,width,height));surface.UpdateLayout();if(setupId.HasValue)window.scene.SelectFirstSourceClipForVerification();window.scene.AdvanceForVerification(1.5);surface.UpdateLayout();
        var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using(var output=File.Create(png))encoder.Save(output);window.scene.Dispose();window.debounce.Stop();
    }
    public static IReadOnlyList<string> VerifyLiveEditing(string source,string folder,uint emitterId)
    {
        var checks=new List<string>();var manifest=Path.Combine(folder,"project.json");var before=Engine.Hash(manifest);var window=new ParticleEditorWindow(source,folder,true,emitterId:emitterId);
        void Check(bool value,string label){if(!value)throw new InvalidDataException("Live editor verification failed: "+label);checks.Add(label);}
        void Pump(){var frame=new DispatcherFrame();var stop=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(400)};stop.Tick+=(_,_)=>{stop.Stop();frame.Continue=false;};stop.Start();Dispatcher.PushFrame(frame);}
        try
        {
            int callbacks=0;window.LivePreviewChanged+=(id,value)=>{if(id==emitterId&&value.Birthrate==.025)callbacks++;};
            var interval=(TextBox)window.inputs[nameof(ParticleEdit.Birthrate)];interval.Text="0.025";Pump();Check(window.active?.Birthrate==0.025,"Valid form edits automatically reach the preview after debounce");
            Check(callbacks>0,"Validated live emitter drafts notify their parent attachment preview");
            interval.Text="-";Pump();Check(window.active?.Birthrate==0.025&&window.status.Text.Contains("last valid preview"),"Incomplete input retains the last valid emitter without a modal error");
            window.live.IsChecked=false;interval.Text="0.05";Pump();Check(window.active?.Birthrate==0.025,"Live preview can be disabled while editing");
            window.live.IsChecked=true;Pump();Check(window.active?.Birthrate==0.05,"Re-enabling live preview applies the current valid form");
            Check(before==Engine.Hash(manifest),"Live editing leaves project.json unchanged");
            var writable=new ParticleEditorWindow(source,folder,emitterId:emitterId);
            try
            {
                ((TextBox)writable.inputs[nameof(ParticleEdit.Birthrate)]).Text="0.075";Pump();
                Check(before==Engine.Hash(manifest),"An editable live preview waits for explicit Save before writing");
                uint? clip=writable.scene.SelectFirstSourceClipForVerification();int configuration=writable.scene.ConfigurationRevision;
                writable.SaveProject();
                var saved=JsonFiles.Read<AssetProject>(manifest);var savedRecord=saved.Records.Single(r=>JsonFiles.Id(r.Id)==emitterId);
                Check(savedRecord.Particle!.Birthrate==0.075,"Explicit Save persists the validated live emitter settings");
                Check(writable.scene.ConfigurationRevision==configuration&&writable.scene.SelectedAnimationId==clip,"Saving emitter settings preserves the loaded model and selected animation");
                Check(saved.GuidedUndoFile!=null,"Emitter Save participates in project Undo");
                GuidedAssets.UndoLastChange(folder);Check(Engine.Hash(manifest)==before,"Undo restores the exact pre-save project manifest");
                writable.project=JsonFiles.Read<AssetProject>(manifest);writable.dirty=false;writable.LoadSelection();saved=JsonFiles.Read<AssetProject>(manifest);savedRecord=saved.Records.Single(r=>JsonFiles.Id(r.Id)==emitterId);
                savedRecord.Particle??=writable.ReadForm();savedRecord.Particle.Lifespan+=1;JsonFiles.Write(manifest,saved);bool conflict=false;
                try{writable.SaveProject();}catch(InvalidDataException ex)when(ex.Message.Contains("another editor")){conflict=true;}
                Check(conflict,"Saving rejects a concurrent change to the same emitter");
            }
            finally{writable.debounce.Stop();writable.scene.Dispose();}
            return checks;
        }
        finally{window.debounce.Stop();window.scene.Dispose();}
    }
}
