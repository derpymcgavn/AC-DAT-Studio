using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Types;
using Animation=DatReaderWriter.DBObjs.Animation;
using DBObj=DatReaderWriter.Types.DBObj;
using Frame=DatReaderWriter.Types.Frame;
using Quaternion=System.Numerics.Quaternion;

namespace ACAssetTool;

/// <summary>Bounded, read-only scene playback. One viewport gives model geometry and textured sprites shared depth.</summary>
public sealed class AnimatedParticlePreview:UserControl,IDisposable
{
    private const int Budget=600,BindingLimit=24;
    private readonly Viewport3D viewport=new();
    private readonly Border sceneSurface=new();
    private readonly Model3DGroup particleModels=new();
    private readonly ParticleRenderCache renderCache;
    private readonly PerspectiveCamera camera=new(){FieldOfView=45};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(5)};
    private readonly ComboBox clips=new(){MinWidth=190,MaxWidth=350};
    private readonly Button findClips=new(){Content="Find source clips",Padding=new Thickness(7,4,7,4),Margin=new Thickness(4,0,0,0)};
    private readonly CheckBox loop=new(){Content="Loop scene",IsChecked=true,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,0,0)};
    private readonly CheckBox effects=new(){Content="Show FX",IsChecked=true,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,0,0)};
    private readonly CheckBox collision=new(){Content="Collision",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,0,0),ToolTip="Show native setup spheres/cylinders and active physics-mesh edges. This displays collision geometry; it does not simulate collision responses."};
    private readonly HashSet<string> collisionOverlayKeys=[];
    private readonly TextBox fps=new(){Text="20",Width=54};
    private readonly TextBox movement=new(){Text="0",Width=70};
    private readonly Slider timeline=new(){Minimum=0,Maximum=10,IsSnapToTickEnabled=false,MinWidth=100};
    private readonly TextBlock timeLabel=new(){Width=100,VerticalAlignment=VerticalAlignment.Center};
    private readonly Button play=new(){Content="Pause"};
    private readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(16)};
    private readonly TranslateTransform3D modelMotion=new();
    private readonly Stopwatch clock=Stopwatch.StartNew();
    private readonly Dictionary<uint,ParticleEmitter> originalEmitters=[];
    private readonly Dictionary<uint,ParticleEmitter> overrides=[];
    private readonly Dictionary<uint,ParticleSprite> sprites=[];
    private readonly List<Binding> bindings=[];
    private readonly List<Binding> sourceBindings=[];
    private readonly Dictionary<string,SceneOverlay> sceneOverlays=[];
    private readonly List<Model3D> modelParts=[];
    private readonly Dictionary<int,Matrix4x4[]> poseCache=[];
    private readonly List<string> warnings=[];
    private IReadOnlyDictionary<uint,DBObj> staged=new Dictionary<uint,DBObj>();
    private string? sourceDirectory;
    private Setup? setup;
    private GfxObj? standaloneMesh;
    private SetupCollisionEdit? collisionDraft;
    private bool showSelectionBound,showSortingBound;
    private int selectedCollisionSphere=-1,selectedCollisionCylinder=-1;
    private Animation? animation;
    private Model3DGroup? setupModel;
    private double currentTime,lastTick,angle=-205,zoom=0.72,elevation=22;
    private Point dragStart;
    private bool dragging,panning;
    private Vector3D pan;
    private float previewSpeed;
    private double framesPerSecond=20;
    private double manualFramesPerSecond=20;
    private readonly Dictionary<uint,float> generatedRates=[];
    private readonly Dictionary<uint,uint> generatedCommands=[];
    private bool generatedMotion;
    private Rect3D initialBounds=new(-0.5,-0.5,-0.5,1,1,1);
    private bool updating,playing=true,disposed;
    private int configuration;
    private bool soloMode;
    public int LiveParticleCount=>bindings.Sum(b=>b.Simulation?.Particles.Count??0);
    public int EmitterCount=>bindings.Count;
    public long TotalEmitted=>bindings.Sum(b=>b.Simulation?.TotalEmitted??0);
    public int AnimationFrameCount=>animation?.PartFrames.Count??1;
    public uint? DisplayedSetupId=>setup?.Id;
    public uint? DisplayedAssetId {get;private set;}
    public bool HasVisualAsset=>setupModel!=null||bindings.Count>0;
    public bool IsDisposed=>disposed;
    public int ConfigurationRevision=>configuration;
    public long SceneRevision {get;private set;}
    public double PlaybackFramesPerSecond=>framesPerSecond;
    public int CurrentAnimationFrame=>FrameAt(currentTime);
    public bool IsGeneratedMotionPlayback=>generatedMotion&&animation!=null&&generatedRates.ContainsKey(animation.Id);
    public uint? SelectedAnimationId=>animation?.Id;
    public double PreviewTime=>currentTime;
    public bool IsPlaying=>playing;
    public bool HasPendingAttachment {get;private set;}
    public int SceneOverlayCount=>sceneOverlays.Count;
    public bool ShowCollision {get=>collision.IsChecked==true;set=>collision.IsChecked=value;}
    private sealed record ClipChoice(Animation? Clip,string Label){public override string ToString()=>Label;}
    private sealed class Binding
    {
        public uint EmitterId;
        public uint RuntimeHandle;
        public int Part;
        public Matrix4x4 Offset;
        public double Delay;
        public ParticleSimulation? Simulation;
    }
    private sealed class SceneOverlay
    {
        public ModelVisual3D Visual=new();
        public int Part=-1;
        public Matrix4x4 Local=Matrix4x4.Identity;
        public Rect3D InitialBounds;
        public bool IncludeInCamera;
    }

    public AnimatedParticlePreview()
    {
        StudioTheme.ApplyTo(this);Foreground=StudioTheme.Brush("Text");Background=StudioTheme.Brush("Panel");
        renderCache=new(particleModels);viewport.Camera=camera;
        var root=new DockPanel();Content=root;
        var toolbar=new WrapPanel{Margin=new Thickness(0,0,0,5)};DockPanel.SetDock(toolbar,Dock.Top);root.Children.Add(toolbar);
        play.Padding=new Thickness(9,4,9,4);play.Margin=new Thickness(2);play.Click+=(_,_)=>SetPlaying(!playing);toolbar.Children.Add(play);
        toolbar.Children.Add(Button("Reset",()=>Seek(0)));toolbar.Children.Add(loop);toolbar.Children.Add(effects);toolbar.Children.Add(collision);toolbar.Children.Add(Button("Rotate",()=>{angle+=25;Draw();}));toolbar.Children.Add(Button("Zoom +",()=>{zoom=Math.Clamp(zoom*0.85,0.05,15);Draw();}));toolbar.Children.Add(Button("Zoom −",()=>{zoom=Math.Clamp(zoom*1.18,0.05,15);Draw();}));
        var clipRow=new WrapPanel{Margin=new Thickness(0,0,0,5)};DockPanel.SetDock(clipRow,Dock.Top);root.Children.Add(clipRow);
        var clipGroup=new StackPanel{Orientation=Orientation.Horizontal};clipGroup.Children.Add(new TextBlock{Text="Animation ",VerticalAlignment=VerticalAlignment.Center});clipGroup.Children.Add(clips);clipGroup.Children.Add(findClips);clipRow.Children.Add(clipGroup);
        var fpsGroup=new StackPanel{Orientation=Orientation.Horizontal};fpsGroup.Children.Add(new TextBlock{Text=" FPS ",VerticalAlignment=VerticalAlignment.Center});fpsGroup.Children.Add(fps);clipRow.Children.Add(fpsGroup);
        var movementGroup=new StackPanel{Orientation=Orientation.Horizontal};movementGroup.Children.Add(new TextBlock{Text=" Preview movement m/s ",VerticalAlignment=VerticalAlignment.Center});movementGroup.Children.Add(movement);clipRow.Children.Add(movementGroup);
        var scrub=new DockPanel{Margin=new Thickness(3,5,3,2)};DockPanel.SetDock(scrub,Dock.Bottom);root.Children.Add(scrub);DockPanel.SetDock(timeLabel,Dock.Left);scrub.Children.Add(timeLabel);scrub.Children.Add(timeline);
        var hint=new TextBlock{Text="Drag to orbit · Shift-drag to pan · Wheel to zoom · Double-click to fit",TextWrapping=TextWrapping.Wrap,Foreground=StudioTheme.Brush("Muted"),Margin=new Thickness(5),FontSize=11,ToolTip="Approximate textured billboards and stored animation. CreateParticle events only; other hooks, additive blending, collision and exact client rendering are not simulated."};DockPanel.SetDock(hint,Dock.Bottom);root.Children.Add(hint);DockPanel.SetDock(status,Dock.Bottom);root.Children.Add(status);
        status.Foreground=StudioTheme.Brush("Muted");status.FontSize=11;
        sceneSurface.Background=new SolidColorBrush(Color.FromRgb(13,20,32));sceneSurface.CornerRadius=new CornerRadius(10);sceneSurface.Child=viewport;sceneSurface.MinHeight=160;sceneSurface.ClipToBounds=true;root.Children.Add(sceneSurface);
        sceneSurface.SizeChanged+=(_,_)=>Draw();
        timer.Tick+=(_,_)=>Tick();Loaded+=(_,_)=>SetPlaying(playing);Unloaded+=(_,_)=>timer.Stop();
        timeline.ValueChanged+=(_,_)=>{if(!updating)Try(()=>Seek(timeline.Value));};clips.SelectionChanged+=(_,_)=>{if(updating)return;animation=(clips.SelectedItem as ClipChoice)?.Clip;ApplyGeneratedTiming();poseCache.Clear();Try(()=>Seek(IsGeneratedMotionPlayback?0:currentTime));SetPlaying(playing);};
        loop.Checked+=(_,_)=>{if(!updating){poseCache.Clear();Try(()=>Seek(currentTime));}};loop.Unchecked+=(_,_)=>{if(!updating){poseCache.Clear();Try(()=>Seek(currentTime));}};
        effects.Checked+=(_,_)=>Draw();effects.Unchecked+=(_,_)=>Draw();fps.TextChanged+=(_,_)=>UpdatePlaybackOptions();movement.TextChanged+=(_,_)=>UpdatePlaybackOptions();sceneSurface.MouseWheel+=(_,e)=>{zoom=Math.Clamp(zoom*(e.Delta>0?0.85:1.18),0.05,15);Draw();e.Handled=true;};
        collision.Checked+=(_,_)=>Try(RefreshCollisionOverlay);collision.Unchecked+=(_,_)=>Try(RefreshCollisionOverlay);
        sceneSurface.MouseLeftButtonDown+=(_,e)=>
        {
            if(e.ClickCount==2){zoom=0.72;pan=new();elevation=22;Draw();return;}
            dragging=true;panning=Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);dragStart=e.GetPosition(sceneSurface);sceneSurface.CaptureMouse();e.Handled=true;
        };
        sceneSurface.MouseLeftButtonUp+=(_,_)=>{dragging=false;sceneSurface.ReleaseMouseCapture();};
        sceneSurface.LostMouseCapture+=(_,_)=>dragging=false;
        sceneSurface.MouseMove+=(_,e)=>
        {
            if(!dragging)return;var point=e.GetPosition(sceneSurface);double dx=point.X-dragStart.X,dy=point.Y-dragStart.Y;dragStart=point;
            if(panning){var look=camera.LookDirection;look.Normalize();var right=Vector3D.CrossProduct(look,camera.UpDirection);right.Normalize();var up=Vector3D.CrossProduct(right,look);up.Normalize();double unit=Math.Max(0.1,Math.Max(initialBounds.SizeX,Math.Max(initialBounds.SizeY,initialBounds.SizeZ)))*zoom/Math.Max(100,viewport.ActualHeight)*3;pan+=(-right*dx+up*dy)*unit;}
            else{angle+=dx*0.4;elevation=Math.Clamp(elevation+dy*0.25,-75,80);}
            Draw();e.Handled=true;
        };
        findClips.Click+=async(_,_)=>{try{await FindSourceClipsAsync();}catch(Exception e){status.Text="Source clip search failed · "+e.GetBaseException().Message;}};
    }
    private static Button Button(string text,Action action){var b=new Button{Content=text,Padding=new Thickness(9,4,9,4),Margin=new Thickness(2)};b.Click+=(_,_)=>action();return b;}
    private void Try(Action action){try{action();}catch(Exception e){Pause();status.Text="Preview paused · "+e.GetBaseException().Message;}}

    /// <summary>The caller may dispose engine after this call. Pending edits affect the preview only.</summary>
    public void Configure(Engine engine,IReadOnlyDictionary<uint,DBObj> staged,uint? setupId,uint? soloEmitterId=null,ParticleAttachmentOptions? pending=null,uint? replacedRuntimeHandle=null)
    {
        ObjectDisposedException.ThrowIf(disposed,this);configuration++;SceneRevision++;DisplayedAssetId=setupId??soloEmitterId;sourceDirectory=engine.Source;this.staged=staged;bindings.Clear();sourceBindings.Clear();sceneOverlays.Clear();collisionOverlayKeys.Clear();collisionDraft=null;showSelectionBound=showSortingBound=false;selectedCollisionSphere=selectedCollisionCylinder=-1;HasPendingAttachment=pending!=null;sprites.Clear();overrides.Clear();originalEmitters.Clear();modelParts.Clear();poseCache.Clear();warnings.Clear();viewport.Children.Clear();renderCache.Clear();setup=null;standaloneMesh=null;setupModel=null;animation=null;currentTime=0;soloMode=!setupId.HasValue;pan=new();generatedMotion=false;generatedRates.Clear();generatedCommands.Clear();framesPerSecond=manualFramesPerSecond;updating=true;fps.IsReadOnly=false;fps.Width=54;fps.Foreground=StudioTheme.Brush("Text");fps.ToolTip="Preview animation frames per second";fps.Text=manualFramesPerSecond.ToString("0.###",CultureInfo.InvariantCulture);updating=false;
        T? Resolve<T>(uint id)where T:DBObj{if(id==0)return null;if(staged.TryGetValue(id,out var value))return value as T;try{return engine.Read(id) as T;}catch(Exception e)when(e is not OutOfMemoryException){return null;}}
        var clipChoices=new List<ClipChoice>{new(null,"Placement pose")};
        if(setupId.HasValue)
        {
            setup=Resolve<Setup>(setupId.Value)??throw new InvalidDataException("The preview setup could not be resolved.");var display=StudioPreview.Load(engine,setup,null,staged);setupModel=display.Model;modelParts.AddRange(setupModel.Children.OfType<Model3DGroup>());viewport.Children.Add(new ModelVisual3D{Content=setupModel});initialBounds=setupModel.Bounds;if(initialBounds.IsEmpty)initialBounds=new(-0.5,-0.5,0,1,1,2);
            var defaultClip=Resolve<Animation>(setup.DefaultAnimation);if(defaultClip?.NumParts==setup.Parts.Count&&defaultClip.PartFrames.Count>0){animation=defaultClip;clipChoices.Add(new(defaultClip,$"Default clip {defaultClip.Id:X8} · {defaultClip.PartFrames.Count} frames"));}
            foreach(var clip in staged.Values.OfType<Animation>().Where(a=>a.NumParts==setup.Parts.Count&&a.PartFrames.Count>0&&a.Id!=animation?.Id).OrderBy(a=>a.Id))clipChoices.Add(new(clip,$"Project clip {clip.Id:X8} · {clip.PartFrames.Count} frames"));
            var script=Resolve<PhysicsScript>(setup.DefaultScript);
            if(script!=null)foreach(var data in script.ScriptData)
            {
                if(data.Hook is not CreateParticleHook hook){warnings.Add("Non-CreateParticle script hooks are skipped.");continue;}
                bool suppressed=replacedRuntimeHandle.GetValueOrDefault()>0&&hook.EmitterId==replacedRuntimeHandle.GetValueOrDefault();
                bool capped=pending!=null&&bindings.Count>=BindingLimit-1;
                if(capped)warnings.Add($"Only the first {BindingLimit-1} script emitters plus the pending binding are previewed.");
                AddBinding(hook.EmitterInfoId,unchecked((int)hook.PartIndex),data.StartTime,hook.Offset,true,hook.EmitterId,!suppressed&&!capped);
            }
        }
        else{initialBounds=new(-0.5,-0.5,-0.5,1,1,1);viewport.Children.Add(new ModelVisual3D{Content=new AmbientLight(Colors.White)});}
        if(pending!=null)AddBinding(pending.EmitterId,pending.PartIndex,pending.Delay,ParticleAttachments.Offset(pending.Position,pending.RotationDegrees));
        else if(soloEmitterId.HasValue&&!bindings.Any(b=>b.EmitterId==soloEmitterId.Value))AddBinding(soloEmitterId.Value,-1,0,new Frame{Origin=Vector3.Zero,Orientation=Quaternion.Identity},true);
        foreach(uint id in bindings.Select(b=>b.EmitterId).Distinct())
        {
            var emitter=Resolve<ParticleEmitter>(id);if(emitter==null){warnings.Add($"Emitter {id:X8} is unavailable.");continue;}originalEmitters[id]=ParticleEditing.Copy(emitter);sprites[id]=ParticlePreviewAssets.GetSprite(engine,staged,emitter);
        }
        bindings.RemoveAll(b=>!originalEmitters.ContainsKey(b.EmitterId));viewport.Children.Add(new ModelVisual3D{Content=particleModels});
        updating=true;clips.ItemsSource=clipChoices;clips.SelectedItem=clipChoices.FirstOrDefault(c=>c.Clip==animation)??clipChoices[0];timeline.Maximum=Math.Clamp(Math.Max(10,bindings.Count==0?10:bindings.Max(b=>b.Delay)+5),10,120);previewSpeed=soloMode&&originalEmitters.Values.Any(e=>e.EmitterType==EmitterType.BirthratePerMeter)?1:0;movement.Text=previewSpeed.ToString(CultureInfo.InvariantCulture);findClips.IsEnabled=setup!=null;updating=false;
        RebuildSimulations();Seek(0);lastTick=clock.Elapsed.TotalSeconds;collision.IsEnabled=setup!=null;RefreshCollisionOverlay();SetPlaying(playing);

        void AddBinding(uint emitterId,int part,double start,Frame offset,bool remember=false,uint runtimeHandle=0,bool include=true)
        {
            if(!double.IsFinite(start)||start<0||start>86400||part< -1||(setup!=null&&part>=setup.Parts.Count)){warnings.Add("A script emitter has an invalid time or part anchor and is skipped.");return;}
            var binding=new Binding{EmitterId=emitterId,RuntimeHandle=runtimeHandle,Part=part,Delay=start,Offset=Matrix4x4.CreateFromQuaternion(offset.Orientation)*Matrix4x4.CreateTranslation(offset.Origin)};
            if(remember)sourceBindings.Add(CopyBinding(binding));
            if(!include)return;
            if(bindings.Count>=BindingLimit){warnings.Add($"Only the first {BindingLimit} emitter bindings are previewed.");return;}
            bindings.Add(binding);
        }
    }
    private static Binding CopyBinding(Binding value)=>new(){EmitterId=value.EmitterId,RuntimeHandle=value.RuntimeHandle,Part=value.Part,Delay=value.Delay,Offset=value.Offset};
    /// <summary>Replaces only the draft binding. Geometry, animation selection and camera are retained; playback clocks restart together.</summary>
    public void SetPendingAttachment(ParticleAttachmentOptions? pending,uint? replacedRuntimeHandle=null)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        if(sourceDirectory==null)throw new InvalidOperationException("Load a model or emitter before editing an attachment.");
        if(pending!=null)ParticleAttachments.ValidateOptions(pending,setup?.Parts.Count??1);
        var next=sourceBindings.Where(b=>replacedRuntimeHandle.GetValueOrDefault()==0||b.RuntimeHandle!=replacedRuntimeHandle.GetValueOrDefault()).Take(pending==null?BindingLimit:BindingLimit-1).Select(CopyBinding).ToList();
        if(pending!=null){var offset=ParticleAttachments.Offset(pending.Position,pending.RotationDegrees);next.Add(new(){EmitterId=pending.EmitterId,Part=pending.PartIndex,Delay=pending.Delay,Offset=Matrix4x4.CreateFromQuaternion(offset.Orientation)*Matrix4x4.CreateTranslation(offset.Origin)});}
        using var engine=new Engine(sourceDirectory);
        var newlyLoaded=new Dictionary<uint,(ParticleEmitter Emitter,ParticleSprite Sprite)>();
        foreach(uint id in next.Select(b=>b.EmitterId).Distinct().Where(id=>!originalEmitters.ContainsKey(id)))
        {
            try
            {
                var emitter=staged.GetValueOrDefault(id) as ParticleEmitter??engine.Read(id) as ParticleEmitter??throw new InvalidDataException($"Emitter {id:X8} is unavailable.");
                newlyLoaded[id]=(ParticleEditing.Copy(emitter),ParticlePreviewAssets.GetSprite(engine,staged,emitter));
            }
            catch(Exception e)when(e is not OutOfMemoryException&&id!=pending?.EmitterId){warnings.Add($"Source emitter {id:X8} is unavailable and is skipped.");}
        }
        foreach(var pair in newlyLoaded){originalEmitters[pair.Key]=pair.Value.Emitter;sprites[pair.Key]=pair.Value.Sprite;}
        next.RemoveAll(b=>!originalEmitters.ContainsKey(b.EmitterId));
        bindings.Clear();bindings.AddRange(next);HasPendingAttachment=pending!=null;SceneRevision++;
        updating=true;timeline.Maximum=Math.Clamp(Math.Max(10,bindings.Count==0?10:bindings.Max(b=>b.Delay)+5),10,120);updating=false;
        RebuildSimulations();Seek(0);SetPlaying(playing);
    }
    /// <summary>Adds read-only geometry in setup coordinates, or anchored to one animated part.</summary>
    public void SetSceneOverlay(string key,Model3D? geometry,int partIndex=-1,Matrix4x4? localTransform=null,bool includeInCamera=false)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        if(string.IsNullOrWhiteSpace(key))throw new ArgumentException("An overlay name is required.",nameof(key));
        if(partIndex< -1||(partIndex>=0&&(setup==null||partIndex>=setup.Parts.Count)))throw new ArgumentOutOfRangeException(nameof(partIndex));
        if(sceneOverlays.Remove(key,out var old))viewport.Children.Remove(old.Visual);
        if(geometry!=null)
        {
            var local=localTransform??Matrix4x4.Identity;var basis=partIndex>=0?PoseAt(0)[partIndex]:RootAt(0);
            var overlay=new SceneOverlay{Visual=new ModelVisual3D{Content=geometry},Part=partIndex,Local=local,IncludeInCamera=includeInCamera,InitialBounds=new MatrixTransform3D(ToMatrix(local*basis)).TransformBounds(geometry.Bounds)};
            sceneOverlays[key]=overlay;viewport.Children.Add(overlay.Visual);
        }
        Draw();
    }
    public void FitView(){zoom=0.72;pan=new();elevation=22;Draw();}
    public void SetCollisionDraft(SetupCollisionEdit? edit,bool showSelection=false,bool showSorting=false,int selectedSphere=-1,int selectedCylinder=-1)
    {
        if(edit!=null)SetupCollisionEditing.ValidateEdit(edit);
        collisionDraft=edit==null?null:SetupCollisionEditing.Copy(edit);showSelectionBound=showSelection;showSortingBound=showSorting;selectedCollisionSphere=selectedSphere;selectedCollisionCylinder=selectedCylinder;
        RefreshCollisionOverlay();
    }
    private void RefreshCollisionOverlay()
    {
        foreach(string key in collisionOverlayKeys.ToArray())SetSceneOverlay(key,null);
        collisionOverlayKeys.Clear();
        if(collision.IsChecked!=true||sourceDirectory==null)return;
        using var engine=new Engine(sourceDirectory);
        if(setup!=null)
        {
            Add("collision-primitives",CollisionPreviewGeometry.Build(collisionDraft??SetupCollisionEditing.Capture(setup),showSelectionBound,showSortingBound,selectedCollisionSphere,selectedCollisionCylinder),-1);
            if(setup.Flags.HasFlag(SetupFlags.HasPhysicsBSP)&&collisionDraft?.ReplacePhysicsBsp!=true)foreach(var part in CollisionPreviewGeometry.BuildPhysicsParts(engine,staged,setup))Add("collision-physics-"+part.PartIndex,part.Geometry,part.PartIndex);
        }
        else if(standaloneMesh!=null)Add("collision-mesh",CollisionPreviewGeometry.BuildMeshPhysics(standaloneMesh),-1);
        void Add(string key,Model3D geometry,int part){SetSceneOverlay(key,geometry,part,includeInCamera:true);collisionOverlayKeys.Add(key);}
    }
    /// <summary>Uses the permanent viewport for all supported visual asset families.</summary>
    public void ConfigureAsset(Engine engine,IReadOnlyDictionary<uint,DBObj> objects,DBObj asset,uint? bindSetup=null)
    {
        if(asset is Setup){Configure(engine,objects,asset.Id);return;}
        if(asset is ParticleEmitter){Configure(engine,objects,string.Equals(sourceDirectory,engine.Source,StringComparison.OrdinalIgnoreCase)?setup?.Id:null,asset.Id);return;}
        if(asset is not (GfxObj or ClothingTable or Animation))return;
        uint? binding=bindSetup;
        if(asset is Animation clip)
        {
            binding??=string.Equals(sourceDirectory,engine.Source,StringComparison.OrdinalIgnoreCase)&&setup?.Parts.Count==clip.NumParts?setup.Id:null;
            if(!binding.HasValue)throw new InvalidDataException("Choose a setup with the animation's part count, then select this clip again. The current preview is kept.");
        }
        var display=StudioPreview.Load(engine,asset,binding,objects);
        if(display.Rig!=null)Configure(engine,objects,display.Rig.Id);else Configure(engine,objects,null);
        foreach(var visual in viewport.Children.OfType<ModelVisual3D>().Where(v=>!ReferenceEquals(v.Content,particleModels)).ToArray())viewport.Children.Remove(visual);
        setupModel=display.Model;setup=display.Rig;modelParts.Clear();modelParts.AddRange(setupModel.Children.OfType<Model3DGroup>());initialBounds=setupModel.Bounds;
        if(initialBounds.IsEmpty)initialBounds=new(-0.5,-0.5,-0.5,1,1,1);
        viewport.Children.Insert(0,new ModelVisual3D{Content=setupModel});DisplayedAssetId=asset.Id;
        if(asset is Animation chosen)
        {
            animation=chosen;var choices=clips.Items.Cast<ClipChoice>().ToList();var choice=choices.FirstOrDefault(c=>c.Clip?.Id==chosen.Id);
            if(choice==null){choice=new(chosen,$"Selected clip {chosen.Id:X8} · {chosen.PartFrames.Count} frames");choices.Add(choice);}
            updating=true;clips.ItemsSource=choices;clips.SelectedItem=choice;updating=false;
        }
        poseCache.Clear();Seek(0);SetPlaying(playing);
        standaloneMesh=asset as GfxObj;collision.IsEnabled=setup!=null||standaloneMesh?.PhysicsPolygons.Count>0;RefreshCollisionOverlay();
    }
    public void SetEmitterOverride(uint emitterId,ParticleEmitter value)
    {
        ObjectDisposedException.ThrowIf(disposed,this);if(!originalEmitters.TryGetValue(emitterId,out var original))return;
        var copy=ParticleEditing.Copy(value);copy.Id=emitterId;var previous=overrides.GetValueOrDefault(emitterId)??original;ParticleSprite? changed=null;
        if(previous.GfxObjId.DataId!=copy.GfxObjId.DataId||previous.HwGfxObjId.DataId!=copy.HwGfxObjId.DataId){using var engine=new Engine(sourceDirectory!);changed=ParticlePreviewAssets.GetSprite(engine,staged,copy);}
        overrides[emitterId]=copy;if(changed!=null)sprites[emitterId]=changed;if(soloMode&&copy.EmitterType==EmitterType.BirthratePerMeter&&previewSpeed==0){updating=true;previewSpeed=1;movement.Text="1";updating=false;}RebuildSimulations();Seek(0);
    }
    /// <summary>Opt-in only for validated generated mount roots. Retail clips retain hold-at-end semantics.</summary>
    public bool UseGeneratedMotionPlayback()
    {
        if(setup==null||!staged.TryGetValue(setup.DefaultMotionTable,out var obj)||obj is not MotionTable table)return false;
        generatedRates.Clear();generatedCommands.Clear();
        foreach(var cycle in table.Cycles)
        {
            if(cycle.Value.Anims.Count!=1)continue;var segment=cycle.Value.Anims[0];uint id=segment.AnimId;
            if(segment.LowFrame!=0||!float.IsFinite(segment.Framerate)||segment.Framerate<=0||segment.Framerate>120||!staged.TryGetValue(id,out var value)||value is not Animation clip||clip.NumParts!=setup.Parts.Count||clip.PartFrames.Count<2||segment.HighFrame!=-1&&segment.HighFrame!=clip.PartFrames.Count-1)continue;
            generatedRates[id]=segment.Framerate;uint command=((uint)cycle.Key&0xffff) switch{3=>0x41000003u,5=>0x45000005u,7=>0x44000007u,_=>0};if(command!=0)generatedCommands[command]=id;
        }
        generatedMotion=generatedRates.Count>0;if(!generatedMotion)return false;
        var choices=clips.Items.Cast<ClipChoice>().Where(c=>c.Clip==null||generatedRates.ContainsKey(c.Clip.Id)).Select(c=>c.Clip!=null&&generatedRates.TryGetValue(c.Clip.Id,out var rate)?new ClipChoice(c.Clip,$"{GeneratedName(c.Clip.Id)} · {c.Clip.PartFrames.Count} frames · {rate:0.###} FPS"):c).ToArray();if(animation!=null&&!generatedRates.ContainsKey(animation.Id))animation=choices.FirstOrDefault(c=>c.Clip?.Id==setup.DefaultAnimation.DataId)?.Clip??choices.FirstOrDefault(c=>c.Clip!=null)?.Clip;updating=true;clips.ItemsSource=choices;clips.SelectedItem=choices.FirstOrDefault(c=>c.Clip?.Id==animation?.Id)??choices[0];updating=false;ApplyGeneratedTiming();poseCache.Clear();Seek(0);SetPlaying(playing);return true;
    }
    public bool SelectGeneratedMotion(uint command)
    {
        if(!generatedMotion||!generatedCommands.TryGetValue(command,out var id))return false;var choice=clips.Items.Cast<ClipChoice>().FirstOrDefault(c=>c.Clip?.Id==id);if(choice==null)return false;clips.SelectedItem=choice;animation=choice.Clip;ApplyGeneratedTiming();poseCache.Clear();Seek(0);SetPlaying(playing);return true;
    }
    private string GeneratedName(uint id)=>generatedCommands.FirstOrDefault(p=>p.Value==id).Key switch{0x41000003=>"Idle",0x45000005=>"Walk",0x44000007=>"Run",_=>"Generated clip"};
    private void ApplyGeneratedTiming()
    {
        bool known=IsGeneratedMotionPlayback;framesPerSecond=known?generatedRates[animation!.Id]:manualFramesPerSecond;updating=true;fps.IsReadOnly=known;fps.Width=known?82:54;fps.Foreground=StudioTheme.Brush(known?"Accent":"Text");fps.Text=framesPerSecond.ToString("0.###",CultureInfo.InvariantCulture);fps.ToolTip=known?"Motion table FPS · generated clip · read only":"Preview animation frames per second";
        double span=Math.Clamp(Math.Max(10,bindings.Count==0?10:bindings.Max(b=>b.Delay)+5),10,120);
        if(known){double period=animation!.PartFrames.Count/framesPerSecond;double cycles=Math.Max(1,Math.Ceiling(span/period));if(cycles*period>120)cycles=Math.Max(1,Math.Floor(120/period));span=Math.Min(120,cycles*period);}timeline.Maximum=span;updating=false;
    }
    public void ClearOverride(uint emitterId)
    {
        if(!overrides.Remove(emitterId))return;using var engine=new Engine(sourceDirectory!);sprites[emitterId]=ParticlePreviewAssets.GetSprite(engine,staged,originalEmitters[emitterId]);RebuildSimulations();Seek(0);
    }
    private bool HasDynamicScene=>bindings.Count>0||AnimationFrameCount>1||previewSpeed!=0;
    public void SetPlaying(bool value){playing=value;play.IsEnabled=HasDynamicScene;play.Content=value&&HasDynamicScene?"Pause":"Play";lastTick=clock.Elapsed.TotalSeconds;if(value&&HasDynamicScene&&IsLoaded&&!disposed)timer.Start();else timer.Stop();}
    public void Pause()=>SetPlaying(false);
    public void Dispose(){if(disposed)return;disposed=true;timer.Stop();bindings.Clear();renderCache.Clear();}
    public void AdvanceForVerification(double seconds){Pause();Seek(seconds);}
    /// <summary>Adjusts the current camera without reloading the scene or changing playback.</summary>
    public void SetCameraView(double angleDegrees,double zoom)
    {
        Dispatcher.VerifyAccess();ObjectDisposedException.ThrowIf(disposed,this);
        if(!double.IsFinite(angleDegrees))throw new ArgumentOutOfRangeException(nameof(angleDegrees));
        if(!double.IsFinite(zoom))throw new ArgumentOutOfRangeException(nameof(zoom));
        angle=angleDegrees%360;this.zoom=Math.Clamp(zoom,0.05,15);Draw();
    }
    public async Task FindSourceClipsAsync()
    {
        if(setup==null||sourceDirectory==null)return;int generation=configuration,parts=setup.Parts.Count;string path=sourceDirectory;bool resume=playing;Pause();findClips.IsEnabled=false;status.Text="Finding compatible source animations…";
        try{var found=await Task.Run(()=>ReadSourceClips(path,parts,256));if(disposed||generation!=configuration)return;AddSourceClips(found);if(found.Length==0)status.Text="No compatible multi-frame source animation was found.";}
        finally{if(!disposed&&generation==configuration){findClips.IsEnabled=true;SetPlaying(resume);}}
    }
    private static Animation[] ReadSourceClips(string path,int parts,int limit)
    {
        using var engine=new Engine(path);var found=new List<Animation>();foreach(uint id in engine.List("animation").Order())try{if(engine.Read(id) is Animation a&&a.NumParts==parts&&a.PartFrames.Count>1){found.Add(a);if(found.Count>=limit)break;}}catch(Exception e)when(e is not OutOfMemoryException){ }return found.ToArray();
    }
    private void AddSourceClips(Animation[] found)
    {
        var list=clips.Items.Cast<ClipChoice>().ToList();foreach(var a in found)if(list.All(c=>c.Clip?.Id!=a.Id))list.Add(new(a,$"Source clip {a.Id:X8} · {a.PartFrames.Count} frames"));
        if(animation==null||animation.PartFrames.Count<=1)animation=found.FirstOrDefault()??animation;updating=true;clips.ItemsSource=list;clips.SelectedItem=list.FirstOrDefault(c=>c.Clip==animation)??list[0];updating=false;ApplyGeneratedTiming();poseCache.Clear();Seek(0);
    }
    public uint? SelectFirstSourceClipForVerification(){if(setup==null||sourceDirectory==null)return null;var found=ReadSourceClips(sourceDirectory,setup.Parts.Count,1);AddSourceClips(found);return animation?.Id;}
    public void SetPreviewMovement(float metersPerSecond){if(!float.IsFinite(metersPerSecond)||Math.Abs(metersPerSecond)>100)throw new ArgumentOutOfRangeException(nameof(metersPerSecond));updating=true;previewSpeed=metersPerSecond;movement.Text=metersPerSecond.ToString(CultureInfo.InvariantCulture);updating=false;Seek(0);}
    public static IReadOnlyList<string> VerifyBindings(string source)
    {
        using var engine=new Engine(source);var checks=new List<string>();var emitter=ParticleEditing.Copy((ParticleEmitter)engine.Read(0x32000004));emitter.Id=0x3200FFFD;emitter.EmitterType=EmitterType.BirthratePerMeter;emitter.ParticleType=ParticleType.Still;emitter.InitialParticles=0;emitter.TotalParticles=0;emitter.TotalSeconds=0;emitter.MaxParticles=10000;emitter.Birthrate=0.1;emitter.Lifespan=10;emitter.LifespanRand=0;emitter.MinOffset=emitter.MaxOffset=0;emitter.StartScale=emitter.FinalScale=0.1f;
        var model=new Setup{Id=0x0200FFFD,Parts=[0x01000051],DefaultAnimation=0x0300FFFD,DefaultScript=0x3300FFFD};
        var clip=new Animation{Id=0x0300FFFD,NumParts=1,PartFrames=[new AnimationFrame(1){Frames=[new Frame{Origin=Vector3.Zero,Orientation=Quaternion.Identity}]},new AnimationFrame(1){Frames=[new Frame{Origin=Vector3.UnitX,Orientation=Quaternion.Identity}]}]};
        var script=new PhysicsScript{Id=0x3300FFFD,ScriptData=[new PhysicsScriptData{StartTime=0,Hook=new CreateParticleHook{EmitterInfoId=emitter.Id,EmitterId=7,PartIndex=0,Offset=new Frame{Orientation=Quaternion.Identity}}},new PhysicsScriptData{StartTime=0,Hook=new CreateParticleHook{EmitterInfoId=emitter.Id,EmitterId=8,PartIndex=uint.MaxValue,Offset=new Frame{Orientation=Quaternion.Identity}}}]};
        var objects=new DBObj[]{model,clip,script,emitter}.ToDictionary(o=>o.Id);using var view=new AnimatedParticlePreview();view.Configure(engine,objects,model.Id);Check(view.EmitterCount==2,"Combined control resolves two staged CreateParticle bindings");view.AdvanceForVerification(0.1);Check(view.AnimationFrameCount==2&&view.TotalEmitted>0,"Animated part movement drives distance emission in the combined control");long emitted=view.TotalEmitted;view.AdvanceForVerification(0.1);Check(view.TotalEmitted==emitted,"Scene scrubbing deterministically replays the same animated anchor path");
        clip.Flags|=AnimationFlags.PosFrames;clip.PosFrames=[new Frame{Orientation=Quaternion.Identity},new Frame{Origin=new Vector3(0,2,0),Orientation=Quaternion.CreateFromAxisAngle(Vector3.UnitZ,MathF.PI/2)}];((CreateParticleHook)script.ScriptData[1].Hook).Offset.Origin=Vector3.UnitX;view.Configure(engine,objects,model.Id);Check(Vector3.Distance(view.Anchor(view.bindings[1],0.1).Translation,new Vector3(0,3,0))<0.0001f,"Whole-object anchors include the animation root translation and rotation");
        var pending=new ParticleAttachmentOptions{AttachmentId="owned-test",EmitterId=emitter.Id,PartIndex=0};view.Configure(engine,objects,model.Id,emitter.Id,pending,7);Check(view.EmitterCount==2,"Pending owned edits replace the matching runtime hook without duplicating unrelated bindings");((CreateParticleHook)script.ScriptData[0].Hook).EmitterId=0;view.Configure(engine,objects,model.Id,emitter.Id,pending,0);Check(view.EmitterCount==3,"A zero runtime handle never suppresses unrelated automatic particle hooks");emitter.InitialParticles=10000;emitter.Birthrate=0;view.SetEmitterOverride(emitter.Id,emitter);Check(view.LiveParticleCount>0&&view.LiveParticleCount<=Budget,"The combined control shares one 600-sprite budget across all emitter bindings");Check(view.currentTime==0&&view.bindings.All(b=>b.Simulation!.Elapsed==0),"Live overrides reset model time and all effect clocks together");Check(view.viewport.Children.Count==2,"Model geometry and particle billboards share one depth-tested viewport");return checks;
        void Check(bool passed,string text){if(!passed)throw new InvalidDataException("Combined preview verification failed: "+text);checks.Add(text);}
    }
    public static IReadOnlyList<string> VerifyGeneratedMotionPlayback(string source,string projectFolder)
    {
        using var engine=new Engine(source);var project=JsonFiles.Read<AssetProject>(Path.Combine(projectFolder,"project.json"));var root=project.Records.First(r=>r.Kind==nameof(Setup)&&r.GeneratedTopology?.ProfileKey=="gromnie");uint id=JsonFiles.Id(root.Id);var objects=engine.PreviewObjects(projectFolder);var rig=(Setup)objects[id];var table=(MotionTable)objects[rig.DefaultMotionTable];var run=table.Cycles.Single(c=>((uint)c.Key&0xffff)==7).Value.Anims.Single();var clip=(Animation)objects[run.AnimId];double period=clip.PartFrames.Count/(double)run.Framerate;var checks=new List<string>();using var view=new AnimatedParticlePreview();view.ConfigureAsset(engine,objects,rig);Check(view.UseGeneratedMotionPlayback(),"Generated setup explicitly enables motion-table playback");Check(view.clips.Items.Cast<ClipChoice>().Count(c=>c.Clip!=null)==3&&view.clips.Items.Cast<ClipChoice>().All(c=>c.Clip==null||view.generatedRates.ContainsKey(c.Clip.Id)),"Generated dropdown offers only the current mount's three motion-table clips");Check(view.SelectGeneratedMotion(0x44000007)&&view.animation?.Id==clip.Id,"Selecting Run chooses the generated motion-table animation");Check(Math.Abs(view.PlaybackFramesPerSecond-run.Framerate)<1e-8&&view.fps.IsReadOnly,"Generated Run uses its exact motion-table FPS instead of the generic20FPS default");view.movement.Text="0.25";Check(Math.Abs(view.PlaybackFramesPerSecond-run.Framerate)<1e-8,"Preview movement edits retain the exact generated cycle rate");view.SetPreviewMovement(0);int expected=Math.Min(5,clip.PartFrames.Count-2);double at=period*2+(expected+.25)/run.Framerate;view.AdvanceForVerification(at);Check(view.CurrentAnimationFrame==expected&&view.CurrentAnimationFrame<clip.PartFrames.Count-1,"A generated gait keeps advancing beyond two full animation cycles");Check(view.FrameAt(at+period)==view.CurrentAnimationFrame&&view.PoseAt(at)[0].Equals(view.PoseAt(at+period)[0]),"Generated anchors repeat at the baked cycle period");view.loop.IsChecked=false;view.AdvanceForVerification(at);Check(view.CurrentAnimationFrame==clip.PartFrames.Count-1,"Disabling looping still holds the generated clip's final frame");view.loop.IsChecked=true;
        const uint emitterId=0x32FFFFFD;var stagedWithEmitter=objects.ToDictionary(p=>p.Key,p=>p.Value);stagedWithEmitter[emitterId]=new ParticleEmitter{Id=emitterId,EmitterType=EmitterType.BirthratePerSec,ParticleType=ParticleType.Still,Birthrate=.1,MaxParticles=100,Lifespan=10,InitialParticles=1,StartScale=.1f,FinalScale=.1f};view.Configure(engine,stagedWithEmitter,id,emitterId,new ParticleAttachmentOptions{PartIndex=0,EmitterId=emitterId});view.UseGeneratedMotionPlayback();view.SelectGeneratedMotion(0x44000007);view.AdvanceForVerification(at);Check(view.bindings.Count==1&&Math.Abs(view.bindings[0].Simulation!.Elapsed-at)<1e-8&&view.TotalEmitted>at/.1,"Particle time and emission remain continuous across generated gait seams");
        var ordinary=new Setup{Id=0x0200FFFC,Parts=[0x01000051],DefaultAnimation=0x0300FFFC};var ordinaryClip=new Animation{Id=0x0300FFFC,NumParts=1,PartFrames=[new AnimationFrame(1){Frames=[new Frame{Orientation=Quaternion.Identity}]},new AnimationFrame(1){Frames=[new Frame{Origin=Vector3.UnitX,Orientation=Quaternion.Identity}]}]};var ordinaryObjects=new DBObj[]{ordinary,ordinaryClip}.ToDictionary(o=>o.Id);view.ConfigureAsset(engine,ordinaryObjects,ordinary);view.AdvanceForVerification(3);Check(!view.IsGeneratedMotionPlayback&&view.PlaybackFramesPerSecond==20&&view.CurrentAnimationFrame==1,"Ordinary clips restore manual FPS and retain the existing hold-at-end behavior");return checks;
        void Check(bool passed,string message){if(!passed)throw new InvalidDataException("Generated playback verification failed: "+message);checks.Add(message);}
    }
    private void RebuildSimulations()
    {
        int share=Budget/Math.Max(1,bindings.Count);for(int i=0;i<bindings.Count;i++){var b=bindings[i];b.Simulation=new ParticleSimulation(overrides.GetValueOrDefault(b.EmitterId)??originalEmitters[b.EmitterId],2417+i,share){Delay=b.Delay};}
    }
    private void UpdatePlaybackOptions()
    {
        if(updating)return;if(!double.TryParse(fps.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out var rate)||!double.IsFinite(rate)||rate<=0||rate>120||!float.TryParse(movement.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out var speed)||!float.IsFinite(speed)||Math.Abs(speed)>100){status.Text="Enter FPS from 0 to 120 and preview movement from −100 to 100 m/s. The last valid settings remain active.";return;}
        framesPerSecond=IsGeneratedMotionPlayback?generatedRates[animation!.Id]:rate;if(!IsGeneratedMotionPlayback)manualFramesPerSecond=rate;previewSpeed=speed;poseCache.Clear();Try(()=>Seek(currentTime));SetPlaying(playing);
    }
    private int FrameAt(double time)
    {
        if(animation==null)return 0;int count=animation.PartFrames.Count;if(IsGeneratedMotionPlayback&&loop.IsChecked==true){double cycleFrames=time*framesPerSecond;return (int)(Math.Floor(cycleFrames+1e-8)%count);}int frame=(int)Math.Floor(time*framesPerSecond);return Math.Clamp(frame,0,count-1);
    }
    private Matrix4x4[] PoseAt(double time)
    {
        if(setup==null)return [];int frame=FrameAt(time);if(!poseCache.TryGetValue(frame,out var pose)){pose=RigAnimationEditing.BuildPose(setup,animation,frame);poseCache[frame]=pose;}return pose;
    }
    private Matrix4x4 Anchor(Binding binding,double time)
    {
        var part=binding.Part>=0&&setup!=null?PoseAt(time)[binding.Part]:RootAt(time);return binding.Offset*part*Matrix4x4.CreateTranslation(previewSpeed*(float)time,0,0);
    }
    private Matrix4x4 RootAt(double time){if(animation==null||!animation.Flags.HasFlag(AnimationFlags.PosFrames))return Matrix4x4.Identity;var frame=animation.PosFrames[FrameAt(time)];return Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(frame.Orientation))*Matrix4x4.CreateTranslation(frame.Origin);}
    private void Seek(double time)
    {
        if(disposed)return;currentTime=Math.Clamp(time,0,120);foreach(var b in bindings)b.Simulation!.Seek(currentTime,t=>Anchor(b,t));Draw();lastTick=clock.Elapsed.TotalSeconds;
    }
    private void Tick()
    {
        double now=clock.Elapsed.TotalSeconds,dt=Math.Clamp(now-lastTick,0,0.1);lastTick=now;if(!playing||disposed)return;
        Try(()=>{if(currentTime+dt>timeline.Maximum){if(loop.IsChecked==true)Seek(0);else{Seek(timeline.Maximum);Pause();}return;}foreach(var b in bindings)b.Simulation!.Step(dt,t=>Anchor(b,t));currentTime+=dt;Draw();});
    }
    private void Draw()
    {
        if(disposed)return;
        var pose=PoseAt(currentTime);
        for(int i=0;i<modelParts.Count&&i<pose.Length;i++)
        {
            var matrix=ToMatrix(pose[i]);if(modelParts[i].Transform is MatrixTransform3D transform&&!transform.IsFrozen)transform.Matrix=matrix;else modelParts[i].Transform=new MatrixTransform3D(matrix);
        }
        if(setupModel!=null){modelMotion.OffsetX=previewSpeed*currentTime;if(!ReferenceEquals(setupModel.Transform,modelMotion))setupModel.Transform=modelMotion;}
        foreach(var overlay in sceneOverlays.Values)
        {
            var basis=overlay.Part>=0&&overlay.Part<pose.Length?pose[overlay.Part]:RootAt(currentTime);
            overlay.Visual.Transform=new MatrixTransform3D(ToMatrix(overlay.Local*basis*Matrix4x4.CreateTranslation(previewSpeed*(float)currentTime,0,0)));
        }
        var b=initialBounds;double size=Math.Max(0.1,Math.Max(b.SizeX,Math.Max(b.SizeY,b.SizeZ)));var currentBounds=setupModel?.Bounds??Rect3D.Empty;
        foreach(var overlay in sceneOverlays.Values.Where(o=>o.IncludeInCamera)){b.Union(overlay.InitialBounds);currentBounds.Union(overlay.Visual.Transform.TransformBounds(overlay.Visual.Content.Bounds));}
        size=Math.Max(0.1,Math.Max(b.SizeX,Math.Max(b.SizeY,b.SizeZ)));
        var center=currentBounds.IsEmpty?new Point3D(b.X+b.SizeX/2+previewSpeed*currentTime,b.Y+b.SizeY/2,b.Z+b.SizeZ/2):new Point3D(currentBounds.X+currentBounds.SizeX/2,currentBounds.Y+currentBounds.SizeY/2,currentBounds.Z+currentBounds.SizeZ/2);
        center+=pan;double yaw=angle*Math.PI/180;double aspect=viewport.ActualHeight>0?viewport.ActualWidth/viewport.ActualHeight:1.3;double fit=Math.Max(1,aspect/1.3);
        var baseEye=new Vector3D(size*1.8*zoom*fit,-size*2.7*zoom*fit,size*3.245*zoom*fit*Math.Tan(elevation*Math.PI/180));var eye=new Point3D(center.X+baseEye.X*Math.Cos(yaw)-baseEye.Y*Math.Sin(yaw),center.Y+baseEye.X*Math.Sin(yaw)+baseEye.Y*Math.Cos(yaw),center.Z+baseEye.Z);
        camera.Position=eye;camera.LookDirection=center-eye;camera.UpDirection=new Vector3D(0,0,1);camera.NearPlaneDistance=size/1000;camera.FarPlaneDistance=Math.Max(size*300,500);
        if(effects.IsChecked==true)
        {
            var toward=center-eye;toward.Normalize();var right=Vector3D.CrossProduct(toward,new Vector3D(0,0,1));right.Normalize();var up=Vector3D.CrossProduct(right,toward);up.Normalize();
            var draw=bindings.SelectMany(binding=>binding.Simulation!.Particles.Select(p=>(Particle:p,Sprite:sprites[binding.EmitterId]))).OrderByDescending(p=>DistanceSquared(p.Particle.Position,eye));
            renderCache.Render(draw,right,up);
        }
        else renderCache.Hide();
        updating=true;if(currentTime>timeline.Maximum)timeline.Maximum=currentTime;timeline.Value=currentTime;updating=false;timeLabel.Text=$"{currentTime:0.00} / {timeline.Maximum:0}s";
        int share=Budget/Math.Max(1,bindings.Count);status.Text=$"{bindings.Count} emitter binding(s) · {LiveParticleCount} live sprites · global preview budget {Budget} ({share} per binding; source limits retained)"+(setup==null?" · emitter only":$" · {(animation==null?"placement pose":$"frame {FrameAt(currentTime)+1}/{animation.PartFrames.Count}")}")+(warnings.Count>0?"\n"+string.Join(" ",warnings.Distinct()):"")+(sprites.Values.Any(s=>s.Image==null)?"\nA sprite image is unavailable; its source solid material or a fallback marker is shown.":"")+(bindings.Count==0?"\nNo CreateParticle binding was found. Choose an emitter or a pending attachment to preview.":"");
        if(bindings.Any(b=>b.Simulation!.IsRateLimited))status.Text+="\nExtreme birth rates use bounded sampling in the preview.";
        if(IsGeneratedMotionPlayback)status.Text+=$"\nGenerated {GeneratedName(animation!.Id).ToLowerInvariant()} · motion-table rate {framesPerSecond:0.###} FPS"+(loop.IsChecked==true?" · gait repeats continuously inside the scene loop.":" · looping disabled; holds final frame.");
        if(previewSpeed==0&&bindings.Any(b=>(overrides.GetValueOrDefault(b.EmitterId)??originalEmitters[b.EmitterId]).EmitterType==EmitterType.BirthratePerMeter))status.Text+="\nDistance emission needs a moving animated anchor or a nonzero preview movement speed.";
        ToolTip=string.Join("\n",sprites.Select(s=>$"{s.Key:X8}: {s.Value.Description}"));
    }
    private static double DistanceSquared(Vector3 p,Point3D eye){double x=p.X-eye.X,y=p.Y-eye.Y,z=p.Z-eye.Z;return x*x+y*y+z*z;}
    private static Matrix3D ToMatrix(Matrix4x4 m)=>new(m.M11,m.M12,m.M13,m.M14,m.M21,m.M22,m.M23,m.M24,m.M31,m.M32,m.M33,m.M34,m.M41,m.M42,m.M43,m.M44);
}
