using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using DatReaderWriter.DBObjs;
using DBObj=DatReaderWriter.Types.DBObj;

namespace ACAssetTool;

/// <summary>Creation-script particle bindings. This view never executes client hooks.</summary>
public sealed class ParticleAttachmentWindow:Window
{
    public string ProjectFolder { get; }
    public uint? SelectedSetupId=>(setups.SelectedItem as SetupChoice)?.Id;
    private readonly string source;
    private readonly uint? preferredSetup;
    private readonly ComboBox setups=new();
    private readonly ComboBox parts=new();
    private readonly TextBox emitterFilter=new(){ToolTip="Filter emitter IDs, motion type, or lifetime"};
    private readonly ComboBox emitters=new();
    private readonly ComboBox owned=new();
    private readonly TextBox delay=Number("0");
    private readonly TextBox[] position=[Number("0"),Number("0"),Number("0")];
    private readonly TextBox[] rotation=[Number("0"),Number("0"),Number("0")];
    private readonly TextBox report=new(){IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MinHeight=190,Padding=new Thickness(8),Margin=new Thickness(0,10,0,0)};
    private readonly AnimatedParticlePreview scene=new();
    private readonly DispatcherTimer debounce=new(){Interval=TimeSpan.FromMilliseconds(250)};
    private IReadOnlyDictionary<uint,DBObj>? previewObjects;
    private AssetProject? previewProject;
    private uint? previewSetup;
    private ParticleAttachmentOptions? lastValidDraft;
    private readonly TextBlock caption=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(7)};
    private readonly CheckBox draftPreview=new(){Content="Preview unsaved draft",IsChecked=true,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(14,0,0,0)};
    private readonly List<Button> actions=[];
    private readonly Button apply;
    private readonly Button remove;
    private readonly TextBlock editMode=new(){Text="New attachment",FontWeight=FontWeights.Bold,Margin=new Thickness(0,5,0,5)};
    private List<EmitterChoice> emitterChoices=[];
    private string? editingId;
    private string? reviewedSignature;
    private bool loading;
    private bool busy;
    private bool initialized;
    private sealed record SetupChoice(uint Id,int PartCount,string Label){public override string ToString()=>Label;}
    private sealed record PartChoice(int Index,string Label){public override string ToString()=>Label;}
    private sealed record EmitterChoice(uint Id,bool Staged,string Label){public override string ToString()=>Label;}
    private sealed record OwnedChoice(GuidedParticleAttachment Data,string Label){public override string ToString()=>Label;}

    public ParticleAttachmentWindow(string sourceDirectory,string projectFolder,uint? selectedSetup=null)
    {
        StudioTheme.Apply(this);
        source=sourceDirectory;ProjectFolder=Path.GetFullPath(projectFolder);preferredSetup=selectedSetup;
        Title="Attach particle FX to a setup";Width=1440;Height=960;MinWidth=1120;MinHeight=760;
        var root=new DockPanel{Margin=new Thickness(18)};Content=root;
        var header=new StackPanel();DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        header.Children.Add(new TextBlock{Text="Attach particle FX",FontSize=26,FontWeight=FontWeights.SemiBold});
        header.Children.Add(new TextBlock{Text="Choose a model, emitter and anchor. Valid draft changes appear in the running model + FX preview. Add or update saves a private attachment; Build creates DAT copies.",Foreground=StudioTheme.Brush("Muted"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,5)});
        header.Children.Add(new TextBlock{Text="Creation/default-script binding only. This guide does not bind attacks, footsteps, or animation events.",TextWrapping=TextWrapping.Wrap,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,7)});
        header.Children.Add(new TextBlock{Text="The preview approximates client particles. Test the intended ACE spawn and held-item path in the retail client; event hooks and server state can change how an effect starts.",TextWrapping=TextWrapping.Wrap,Foreground=StudioTheme.Brush("Muted"),Margin=new Thickness(0,0,0,7)});
        header.Children.Add(new TextBlock{Text="Project: "+ProjectFolder,Foreground=StudioTheme.Brush("Muted"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)});
        header.Children.Add(Labeled("Target setup",setups));
        var commands=new WrapPanel{Margin=new Thickness(0,4,0,10)};commands.Children.Add(MakeButton("New attachment",NewAttachment));commands.Children.Add(MakeButton("Undo last guided change",Undo));commands.Children.Add(draftPreview);header.Children.Add(commands);
        var body=new Grid();body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(430)});body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});root.Children.Add(body);
        var left=new DockPanel{Margin=new Thickness(0,0,12,0)};body.Children.Add(left);
        apply=MakeButton("Add FX to project",Apply);apply.IsEnabled=false;apply.Margin=new Thickness(0,10,0,0);apply.Style=StudioTheme.PrimaryButton;DockPanel.SetDock(apply,Dock.Bottom);left.Children.Add(apply);
        var form=new StackPanel{Margin=new Thickness(14)};left.Children.Add(new Border{Background=StudioTheme.Brush("Panel"),BorderBrush=StudioTheme.Brush("Border"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(12),Child=new ScrollViewer{Content=form,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled}});
        form.Children.Add(Heading("Owned attachments"));form.Children.Add(owned);remove=MakeButton("Remove selected owned attachment",Remove);remove.IsEnabled=false;form.Children.Add(remove);form.Children.Add(new TextBlock{Text="This list contains only bindings created by this guide. Existing script events are preserved.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,8)});form.Children.Add(editMode);
        form.Children.Add(Heading("1. Choose the anchor and particle emitter"));form.Children.Add(Labeled("Anchor part",parts));form.Children.Add(Labeled("Find emitter",emitterFilter));form.Children.Add(emitters);form.Children.Add(MakeButton("Save private attachment + tune emitter",PreviewEmitter));form.Children.Add(new TextBlock{Text="Adding an FX binding copies the emitter into this project. Tuning the private copy cannot change other items using the source emitter.",Foreground=StudioTheme.Brush("Muted"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,0)});
        form.Children.Add(Heading("2. Position and rotate the emitter"));form.Children.Add(AxisRow("Offset XYZ",position));form.Children.Add(AxisRow("Rotation XYZ (°)",rotation));form.Children.Add(AxisRow("Start delay (s)",[delay]));form.Children.Add(new TextBlock{Text="Offsets are local to the selected part. The emitter follows that part rigidly. Start delay is measured from the setup's creation/default script.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,7,0,9)});
        form.Children.Add(Heading("3. Save to the project"));form.Children.Add(MakeButton("Validate draft and show script plan",Preview));form.Children.Add(report);
        var right=new DockPanel();Grid.SetColumn(right,1);body.Children.Add(right);
        caption.Text="Live draft preview · Animation and particles share one depth-tested view. Invalid or unfinished input keeps the last valid preview. Nothing is saved until Add / Update.";caption.Foreground=StudioTheme.Brush("Muted");DockPanel.SetDock(caption,Dock.Bottom);right.Children.Add(caption);right.Children.Add(scene);
        setups.SelectionChanged+=async(_,_)=>{if(!loading)await Guard(LoadSetup);};owned.SelectionChanged+=async(_,_)=>{if(!loading)await Guard(()=>{LoadOwned();return Task.CompletedTask;});};
        parts.SelectionChanged+=(_,_)=>Invalidate();emitters.SelectionChanged+=(_,_)=>Invalidate();emitterFilter.TextChanged+=(_,_)=>FilterEmitters();
        foreach(var input in position.Concat(rotation).Append(delay))input.TextChanged+=(_,_)=>Invalidate();
        debounce.Tick+=(_,_)=>{debounce.Stop();try{RefreshDraft();}catch(Exception e){caption.Text="Waiting for a valid draft · "+e.GetBaseException().Message+" The last valid model + FX preview keeps playing.";}};
        draftPreview.Checked+=(_,_)=>{if(!loading)try{RefreshDraft();}catch(Exception e){caption.Text=e.GetBaseException().Message+" The last valid preview is kept.";}};
        draftPreview.Unchecked+=(_,_)=>ShowSavedScene();
        Closing+=(_,e)=>{if(busy)e.Cancel=true;};
        Closed+=(_,_)=>{debounce.Stop();scene.Dispose();};
        Loaded+=async(_,_)=>{if(initialized)return;initialized=true;await Guard(LoadProject);};
    }
    private static TextBox Number(string value)=>new(){Text=value,Width=68,Margin=new Thickness(3,0,3,0)};
    private static TextBlock Heading(string text)=>new(){Text=text,FontSize=15,FontWeight=FontWeights.SemiBold,Foreground=StudioTheme.Brush("Accent"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,8)};
    private static FrameworkElement Labeled(string text,FrameworkElement field){var p=new DockPanel{Margin=new Thickness(0,4,0,4)};var label=new TextBlock{Text=text,Width=100,VerticalAlignment=VerticalAlignment.Center};DockPanel.SetDock(label,Dock.Left);p.Children.Add(label);p.Children.Add(field);return p;}
    private static FrameworkElement AxisRow(string label,TextBox[] fields){var p=new WrapPanel{Margin=new Thickness(0,5,0,0)};p.Children.Add(new TextBlock{Text=label,Width=105,VerticalAlignment=VerticalAlignment.Center});foreach(var box in fields)p.Children.Add(box);return p;}
    private Button MakeButton(string text,Func<Task> action){var b=new Button{Content=text,Padding=new Thickness(11,6,11,6),Margin=new Thickness(3,2,0,2)};actions.Add(b);b.Click+=async(_,_)=>await Guard(action);return b;}
    private async Task Guard(Func<Task> action){try{await action();}catch(Exception e){report.Text=e.GetBaseException().Message;MessageBox.Show(this,e.GetBaseException().Message,"Particle attachment",MessageBoxButton.OK,MessageBoxImage.Error);}}
    private async Task Busy(Action action)
    {
        busy=true;Cursor=System.Windows.Input.Cursors.Wait;foreach(var b in actions)b.IsEnabled=false;setups.IsEnabled=parts.IsEnabled=emitters.IsEnabled=owned.IsEnabled=emitterFilter.IsEnabled=false;foreach(var box in position.Concat(rotation).Append(delay))box.IsEnabled=false;
        try{await Task.Run(action);}finally{busy=false;Cursor=null;foreach(var b in actions)b.IsEnabled=true;setups.IsEnabled=parts.IsEnabled=emitters.IsEnabled=owned.IsEnabled=emitterFilter.IsEnabled=true;foreach(var box in position.Concat(rotation).Append(delay))box.IsEnabled=true;apply.IsEnabled=reviewedSignature!=null;remove.IsEnabled=owned.SelectedItem is OwnedChoice;}
    }
    private void Invalidate()
    {
        if(loading||busy)return;reviewedSignature=null;debounce.Stop();
        try{ParticleAttachments.ValidateOptions(Options(),(setups.SelectedItem as SetupChoice)?.PartCount??0);apply.IsEnabled=true;}
        catch{apply.IsEnabled=false;}
        draftPreview.IsChecked=true;debounce.Start();
    }
    private async Task LoadProject()
    {
        var project=JsonFiles.Read<AssetProject>(Path.Combine(ProjectFolder,"project.json"));if(project.RecordWorkspace)throw new InvalidDataException("This guide needs a setup asset project. Export a setup into a new asset project first.");
        var choices=project.Records.Where(r=>r.Kind==nameof(Setup)&&r.Setup!=null).Select(r=>new SetupChoice(JsonFiles.Id(r.Id),r.Setup!.Parts.Count,$"Setup with {r.Setup.Parts.Count} rigid parts · {r.Id}")).ToArray();
        if(choices.Length==0)throw new InvalidDataException("This project contains no setup. Export a setup first.");
        loading=true;setups.ItemsSource=choices;setups.SelectedItem=choices.FirstOrDefault(c=>c.Id==preferredSetup)??choices[0];loading=false;
        await LoadEmitters();await LoadSetup();
    }
    private async Task LoadEmitters()
    {
        var list=new Dictionary<uint,EmitterChoice>();await Busy(()=>
        {
            using var engine=new Engine(source);
            foreach(var id in engine.List("particle"))try{var emitter=(ParticleEmitter)engine.Read(id);list[id]=new(id,false,DescribeEmitter(id,emitter,false));}catch{ }
            var staged=engine.PreviewObjects(ProjectFolder);
            foreach(var emitter in staged.Values.OfType<ParticleEmitter>())list[emitter.Id]=new(emitter.Id,true,DescribeEmitter(emitter.Id,emitter,true));
        });emitterChoices=list.Values.OrderByDescending(v=>v.Staged).ThenBy(v=>v.Id).ToList();FilterEmitters();
    }
    private static string DescribeEmitter(uint id,ParticleEmitter emitter,bool staged)=>$"{(staged?"Project":"Source")} · {emitter.EmitterType} · lifetime {emitter.Lifespan:0.###}s · {id:X8}";
    private void FilterEmitters(){uint? previous=(emitters.SelectedItem as EmitterChoice)?.Id;var filter=emitterFilter.Text.Trim();var list=emitterChoices.Where(e=>e.Label.Contains(filter,StringComparison.OrdinalIgnoreCase)).ToArray();emitters.ItemsSource=list;if(previous.HasValue)emitters.SelectedItem=list.FirstOrDefault(e=>e.Id==previous);}
    private async Task LoadSetup()
    {
        if(setups.SelectedItem is not SetupChoice setup)return;debounce.Stop();reviewedSignature=null;editingId=null;editMode.Text="New attachment";apply.Content="Add FX to project";
        IReadOnlyList<SetupPartSlot>? slots=null;IReadOnlyList<GuidedParticleAttachment>? bindings=null;await Busy(()=>{slots=GuidedAssets.GetSetupParts(source,ProjectFolder,setup.Id);bindings=ParticleAttachments.GetAttachments(source,ProjectFolder,setup.Id);});
        loading=true;parts.ItemsSource=slots!.Select(p=>new PartChoice(p.Index,p.Label)).Prepend(new PartChoice(-1,"Whole object · root anchor")).ToArray();parts.SelectedIndex=0;owned.ItemsSource=bindings!.Select((a,i)=>new OwnedChoice(a,$"{i+1}. {(a.PartIndex<0?"Whole object":"Part "+a.PartIndex)} · emitter {a.EmitterRecordId:X8} · delay {a.Delay:0.###}s")).ToArray();owned.SelectedIndex=-1;loading=false;remove.IsEnabled=false;
        if(emitters.SelectedItem==null&&emitters.Items.Count>0)emitters.SelectedIndex=0;
        report.Text="Choose an emitter and local offsets. The running preview includes this unsaved draft; Add FX saves a private binding.";previewObjects=null;DrawAnchor();Invalidate();
    }
    private void LoadOwned()
    {
        Invalidate();if(owned.SelectedItem is not OwnedChoice choice){remove.IsEnabled=false;return;}var a=choice.Data;loading=true;editingId=a.Id;parts.SelectedItem=parts.Items.Cast<PartChoice>().FirstOrDefault(p=>p.Index==a.PartIndex);
        emitterFilter.Text="";emitters.SelectedItem=emitterChoices.FirstOrDefault(e=>e.Id==a.EmitterRecordId);delay.Text=a.Delay.ToString("R",CultureInfo.InvariantCulture);for(int i=0;i<3;i++){position[i].Text=a.Position[i].ToString("R",CultureInfo.InvariantCulture);rotation[i].Text=a.RotationDegrees[i].ToString("R",CultureInfo.InvariantCulture);}loading=false;editMode.Text="Editing an existing owned attachment";apply.Content="Update FX in project";remove.IsEnabled=true;report.Text="The existing binding is replaced by this draft in the preview. Update FX saves the changes.";RefreshDraft();Invalidate();
    }
    private Task NewAttachment(){loading=true;owned.SelectedIndex=-1;editingId=null;delay.Text="0";foreach(var box in position.Concat(rotation))box.Text="0";loading=false;editMode.Text="New attachment";apply.Content="Add FX to project";remove.IsEnabled=false;Invalidate();report.Text="New draft. The project's existing FX remain visible. Add FX saves a private copy.";RefreshDraft();return Task.CompletedTask;}
    private ParticleAttachmentOptions Options()
    {
        if(parts.SelectedItem is not PartChoice part)throw new InvalidDataException("Choose an anchor part.");if(emitters.SelectedItem is not EmitterChoice emitter)throw new InvalidDataException("Choose a particle emitter.");
        return new ParticleAttachmentOptions{AttachmentId=editingId,PartIndex=part.Index,EmitterId=emitter.Id,Delay=NumberValue(delay),Position=position.Select(b=>(float)NumberValue(b)).ToArray(),RotationDegrees=rotation.Select(b=>(float)NumberValue(b)).ToArray()};
    }
    private static double NumberValue(TextBox box){if(!double.TryParse(box.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out var d)||!double.IsFinite(d))throw new InvalidDataException("Use finite decimal numbers for the offset, rotation and delay.");return d;}
    private string Signature()=>string.Join("|",SelectedSetupId,editingId,(parts.SelectedItem as PartChoice)?.Index,(emitters.SelectedItem as EmitterChoice)?.Id,delay.Text,string.Join(",",position.Select(b=>b.Text)),string.Join(",",rotation.Select(b=>b.Text)),Engine.Hash(Path.Combine(ProjectFolder,"project.json")));
    private async Task Preview()
    {
        debounce.Stop();if(setups.SelectedItem is not SetupChoice setup)return;var options=Options();var signature=Signature();ParticleAttachmentPreview? result=null;await Busy(()=>result=ParticleAttachments.Preview(source,ProjectFolder,setup.Id,options));if(signature!=Signature())throw new IOException("The project changed while the binding was being validated. Validate it again before applying.");RefreshDraft(options);report.Text="VALID DRAFT\n\n"+result!.Summary+"\n\n"+string.Join("\n",result.Warnings.Select(w=>"• "+w))+"\n\nThe live preview is approximate. Add / Update writes project files; Build creates DAT copies.";reviewedSignature=signature;apply.IsEnabled=true;
    }
    private async Task Apply()
    {
        if(reviewedSignature==null||reviewedSignature!=Signature())await Preview();if(setups.SelectedItem is not SetupChoice setup)return;
        if(reviewedSignature!=Signature())throw new IOException("The project changed after validation. Try again.");
        var options=Options();var previous=ParticleAttachments.GetAttachments(source,ProjectFolder,setup.Id).Select(a=>a.Id).ToHashSet();GuidedChangeResult? result=null;await Busy(()=>result=ParticleAttachments.Attach(source,ProjectFolder,setup.Id,options));
        var applied=ParticleAttachments.GetAttachments(source,ProjectFolder,setup.Id).Single(a=>options.AttachmentId!=null?a.Id==options.AttachmentId:!previous.Contains(a.Id));
        await LoadEmitters();await LoadSetup();loading=true;owned.SelectedItem=owned.Items.Cast<OwnedChoice>().Single(c=>c.Data.Id==applied.Id);loading=false;LoadOwned();
        report.Text="SAVED TO PROJECT\n\n"+result!.Message+"\n\n"+string.Join("\n",result.Warnings.Select(w=>"• "+w))+"\n\nThe live view has reloaded the saved private binding. Undo restores the previous project state.";
    }
    private async Task Remove()
    {
        if(setups.SelectedItem is not SetupChoice setup||owned.SelectedItem is not OwnedChoice choice)throw new InvalidOperationException("Choose an owned attachment to remove.");GuidedChangeResult? result=null;await Busy(()=>result=ParticleAttachments.Remove(source,ProjectFolder,setup.Id,choice.Data.Id));await LoadSetup();ShowSavedScene();report.Text="REMOVED FROM PROJECT\n\n"+result!.Message+"\n\nThe viewport shows saved FX only, with no extra draft. Existing unrelated script events are preserved. Undo is available for the last guided change.";
    }
    private async Task Undo(){GuidedChangeResult? result=null;await Busy(()=>result=GuidedAssets.UndoLastChange(ProjectFolder));await LoadEmitters();await LoadSetup();ShowSavedScene();report.Text="GUIDED CHANGE UNDONE\n\n"+result!.Message+"\n\nThe viewport shows the restored saved FX without an extra draft.";}
    private async Task PreviewEmitter()
    {
        if(emitters.SelectedItem is not EmitterChoice)throw new InvalidOperationException("Choose an emitter first.");
        // This action explicitly saves the binding first so the editor always tunes its private copy.
        await Apply();if(owned.SelectedItem is not OwnedChoice choice)return;
        var candidate=Options();var editor=new ParticleEditorWindow(source,ProjectFolder,setupId:SelectedSetupId,emitterId:choice.Data.EmitterRecordId,pending:candidate){Owner=this};
        editor.LivePreviewChanged+=(id,value)=>scene.SetEmitterOverride(id,value);
        editor.ProjectSaved+=()=>caption.Text="Private emitter settings saved. Both model + FX views use the live form values; Undo is available.";
        editor.ShowDialog();await LoadEmitters();Invalidate();DrawAnchor();
        report.Text="Private emitter editor closed. Explicitly saved settings are retained; unsaved values were discarded. Add / Update saves anchor edits.";
    }
    private uint? ReplacedRuntimeHandle()=>editingId==null?null:previewProject?.Records.SelectMany(r=>r.GuidedParticleScript?.Attachments??[]).FirstOrDefault(a=>a.SetupId==SelectedSetupId&&a.Id==editingId)?.EmitterId;
    private void DrawAnchor(ParticleAttachmentOptions? chosen=null)
    {
        if(setups.SelectedItem is not SetupChoice choice)return;
        using var engine=new Engine(source);previewObjects=engine.PreviewObjects(ProjectFolder);previewProject=JsonFiles.Read<AssetProject>(Path.Combine(ProjectFolder,"project.json"));
        scene.Configure(engine,previewObjects,choice.Id);previewSetup=choice.Id;
        if(previewProject.Records.Any(r=>JsonFiles.Id(r.Id)==choice.Id&&r.GeneratedTopology!=null))scene.UseGeneratedMotionPlayback();
        if(chosen!=null||emitters.SelectedItem is EmitterChoice)RefreshDraft(chosen);
    }
    private void RefreshDraft(ParticleAttachmentOptions? chosen=null)
    {
        if(setups.SelectedItem is not SetupChoice choice)return;var options=chosen??Options();ParticleAttachments.ValidateOptions(options,choice.PartCount);
        if(previewObjects==null||previewSetup!=choice.Id){DrawAnchor(options);return;}
        if(draftPreview.IsChecked!=true){ShowSavedScene();return;}
        scene.SetPendingAttachment(options,ReplacedRuntimeHandle());
        var offset=ParticleAttachments.Offset(options.Position,options.RotationDegrees);var transform=Matrix4x4.CreateFromQuaternion(offset.Orientation)*Matrix4x4.CreateTranslation(offset.Origin);
        scene.SetSceneOverlay("particle-anchor",Axes(.08),options.PartIndex,transform);
        lastValidDraft=new(){AttachmentId=options.AttachmentId,EmitterId=options.EmitterId,PartIndex=options.PartIndex,Delay=options.Delay,Position=(float[])options.Position.Clone(),RotationDegrees=(float[])options.RotationDegrees.Clone()};
        caption.Text=$"Live unsaved draft · {(options.PartIndex<0?"whole object":"part "+options.PartIndex)} · emitter {options.EmitterId:X8} · start {options.Delay:0.###}s. "+(editingId==null?"Existing FX stay visible.":"This draft replaces the selected owned hook.")+" Approximate sprites; validate the final effect in-game.";
    }
    private void ShowSavedScene()
    {
        debounce.Stop();if(draftPreview.IsChecked==true){draftPreview.IsChecked=false;return;}
        if(previewObjects==null)return;scene.SetPendingAttachment(null);scene.SetSceneOverlay("particle-anchor",null);caption.Text="Saved project FX only · Unsaved draft and anchor marker are hidden. Edit a field or enable Preview unsaved draft to see it again.";
    }
    private static Model3DGroup Axes(double size)
    {
        var group=new Model3DGroup();double t=size*.045;
        group.Children.Add(Box(new Point3D(size/2,0,0),new Vector3D(size,t,t),Colors.Red));group.Children.Add(Box(new Point3D(0,size/2,0),new Vector3D(t,size,t),Colors.LimeGreen));group.Children.Add(Box(new Point3D(0,0,size/2),new Vector3D(t,t,size),Colors.DodgerBlue));group.Children.Add(Box(new Point3D(),new Vector3D(t*2,t*2,t*2),Colors.Yellow));return group;
    }
    private static GeometryModel3D Box(Point3D center,Vector3D dimensions,Color color)
    {
        var mesh=new MeshGeometry3D();double x=dimensions.X/2,y=dimensions.Y/2,z=dimensions.Z/2;foreach(var p in new[]{new Point3D(-x,-y,-z),new Point3D(x,-y,-z),new Point3D(x,y,-z),new Point3D(-x,y,-z),new Point3D(-x,-y,z),new Point3D(x,-y,z),new Point3D(x,y,z),new Point3D(-x,y,z)})mesh.Positions.Add(new Point3D(p.X+center.X,p.Y+center.Y,p.Z+center.Z));foreach(int i in new[]{0,2,1,0,3,2,4,5,6,4,6,7,0,1,5,0,5,4,1,2,6,1,6,5,2,3,7,2,7,6,3,0,4,3,4,7})mesh.TriangleIndices.Add(i);var material=new EmissiveMaterial(new SolidColorBrush(color));return new GeometryModel3D(mesh,material){BackMaterial=material};
    }
    private static ParticleAttachmentWindow VerificationWindow(string source,string folder,uint setupId,uint emitterId,int partIndex)
    {
        var window=new ParticleAttachmentWindow(source,folder,setupId){initialized=true,loading=true};using var engine=new Engine(source);
        var slots=GuidedAssets.GetSetupParts(source,folder,setupId);var setup=new SetupChoice(setupId,slots.Count,$"Setup with {slots.Count} rigid parts · {JsonFiles.Hex(setupId)}");window.setups.ItemsSource=new[]{setup};window.setups.SelectedItem=setup;
        var anchors=slots.Select(s=>new PartChoice(s.Index,s.Label)).Prepend(new PartChoice(-1,"Whole object · root anchor")).ToArray();window.parts.ItemsSource=anchors;window.parts.SelectedItem=anchors.Single(a=>a.Index==partIndex);
        var staged=engine.PreviewObjects(folder);var emitter=staged.GetValueOrDefault(emitterId) as ParticleEmitter??(ParticleEmitter)engine.Read(emitterId);var choice=new EmitterChoice(emitterId,staged.ContainsKey(emitterId),DescribeEmitter(emitterId,emitter,staged.ContainsKey(emitterId)));window.emitterChoices=[choice];window.emitters.ItemsSource=window.emitterChoices;window.emitters.SelectedItem=choice;
        window.owned.ItemsSource=ParticleAttachments.GetAttachments(source,folder,setupId).Select((a,i)=>new OwnedChoice(a,$"{i+1}. {(a.PartIndex<0?"Whole object":"Part "+a.PartIndex)} · emitter {a.EmitterRecordId:X8} · delay {a.Delay:0.###}s")).ToArray();window.loading=false;window.DrawAnchor();return window;
    }
    /// <summary>Renders this view against a real project without opening a desktop window or applying changes.</summary>
    public static void CaptureForVerification(string source,string projectFolder,uint setupId,uint emitterId,int partIndex,string outputPng,int width=1240,int height=920)
    {
        var window=VerificationWindow(source,projectFolder,setupId,emitterId,partIndex);
        try
        {
            window.delay.Text="0.5";window.position[2].Text="0.2";window.debounce.Stop();var options=window.Options();var preview=ParticleAttachments.Preview(source,projectFolder,setupId,options);window.RefreshDraft(options);
            window.report.Text="VALID UNSAVED DRAFT\n\n"+preview.Summary+"\n\n"+string.Join("\n",preview.Warnings.Select(w=>"• "+w))+"\n\nLive animation + particle approximation. Add / Update saves project files; Build creates DAT copies.";window.reviewedSignature=window.Signature();window.apply.IsEnabled=true;
            var content=(FrameworkElement)window.Content;window.Content=null;var surface=new Border{Background=window.Background,Child=content,Width=width,Height=height};StudioTheme.ApplyTo(surface);surface.SetValue(System.Windows.Documents.TextElement.ForegroundProperty,window.Foreground);surface.Measure(new Size(width,height));surface.Arrange(new Rect(0,0,width,height));surface.UpdateLayout();if((window.setups.SelectedItem as SetupChoice)?.PartCount>1)window.scene.SelectFirstSourceClipForVerification();window.scene.SetPreviewMovement(1);window.scene.AdvanceForVerification(1.5);surface.UpdateLayout();
            var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(outputPng);encoder.Save(stream);
        }
        finally{window.debounce.Stop();window.scene.Dispose();}
    }
    /// <summary>STA/offscreen draft regression. No attachment/project save is performed.</summary>
    public static IReadOnlyList<string> VerifyLiveAttachmentEditing(string source,string folder,uint setupId,uint emitterId)
    {
        var manifest=Path.Combine(folder,"project.json");var before=Engine.Hash(manifest);var checks=new List<string>();var window=VerificationWindow(source,folder,setupId,emitterId,0);
        void Check(bool ok,string text){if(!ok)throw new InvalidDataException("Live attachment verification: "+text);checks.Add(text);}
        void Pump(){var frame=new DispatcherFrame();var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(350)};timer.Tick+=(_,_)=>{timer.Stop();frame.Continue=false;};timer.Start();Dispatcher.PushFrame(frame);}
        try
        {
            Check(window.scene.DisplayedSetupId==setupId&&window.scene.HasVisualAsset&&window.scene.HasPendingAttachment,"The attachment guide shows the actual model and an unsaved live FX binding together");
            int revision=window.scene.ConfigurationRevision;uint? clip=window.scene.SelectFirstSourceClipForVerification();int frames=window.scene.AnimationFrameCount;
            window.position[0].Text="0.125";window.rotation[2].Text="45";window.delay.Text="0.75";Pump();
            Check(window.lastValidDraft is{Delay:.75}&&window.lastValidDraft.Position[0]==.125f&&window.lastValidDraft.RotationDegrees[2]==45,"Offset, rotation and delay automatically reach the live draft after debounce");
            Check(window.scene.ConfigurationRevision==revision&&window.scene.SelectedAnimationId==clip&&window.scene.AnimationFrameCount==frames,"Draft changes preserve the loaded model and selected animation without Configure");
            window.parts.SelectedIndex=0;Pump();Check(window.lastValidDraft?.PartIndex==-1,"Changing anchor part updates the running pending binding");
            var last=window.lastValidDraft;int count=window.scene.EmitterCount;window.position[0].Text="-";Pump();
            Check(ReferenceEquals(last,window.lastValidDraft)&&window.scene.EmitterCount==count&&window.caption.Text.Contains("last valid"),"Incomplete numeric input keeps the last valid FX/model scene and reports inline");
            window.position[0].Text="0.25";Pump();Check(window.lastValidDraft?.Position[0]==.25f&&window.apply.IsEnabled,"A corrected value resumes live preview and enables Add / Update");
            using(var engine=new Engine(source))
            {
                uint other=engine.List("particle").First(id=>id!=emitterId);var emitter=(ParticleEmitter)engine.Read(other);var choice=new EmitterChoice(other,false,DescribeEmitter(other,emitter,false));window.emitterChoices.Add(choice);window.emitters.ItemsSource=window.emitterChoices.ToArray();window.emitters.SelectedItem=choice;Pump();
                Check(window.lastValidDraft?.EmitterId==other&&window.scene.HasPendingAttachment,"Switching source emitter updates the pending FX without saving or closing the guide");
            }
            Check(window.scene.ConfigurationRevision==revision&&window.scene.SelectedAnimationId==clip,"Emitter changes keep the selected model animation");
            Check(window.scene.SceneOverlayCount==1,"The animated anchor marker is updated in place without accumulating overlays");
            window.ShowSavedScene();Check(!window.scene.HasPendingAttachment&&window.scene.SceneOverlayCount==0,"Saved-only mode removes the unsaved binding and marker without reloading the model");
            window.position[0].Text="0.3";Pump();Check(window.scene.HasPendingAttachment&&window.lastValidDraft?.Position[0]==.3f,"Editing again restores the unsaved draft after saved-only mode");
            Check(Engine.Hash(manifest)==before,"Every unsaved draft edit leaves project.json byte-exact");
            return checks;
        }
        finally{window.debounce.Stop();window.scene.Dispose();}
    }
}
