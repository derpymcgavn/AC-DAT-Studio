using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DatReaderWriter.DBObjs;
using DBObj=DatReaderWriter.Types.DBObj;

namespace ACAssetTool;

/// <summary>A read-only scene viewer for staged or source setup/emitter data.</summary>
public sealed class ParticleSceneWindow:Window
{
    private readonly string source;
    private readonly string? folder;
    private readonly uint? preferredSetup,preferredEmitter;
    private readonly ParticleAttachmentOptions? pending;
    private readonly ComboBox setups=new(){MinWidth=230};
    private readonly ComboBox emitters=new(){MinWidth=220};
    private readonly AnimatedParticlePreview preview=new();
    private readonly TextBlock message=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,8)};
    private IReadOnlyDictionary<uint,DBObj> staged=new Dictionary<uint,DBObj>();
    private HashSet<uint> generatedSetups=[];
    private bool loading,initialized;
    private sealed record Choice(uint? Id,string Label){public override string ToString()=>Label;}

    public ParticleSceneWindow(string sourceDirectory,string? projectFolder,uint? setupId=null,uint? emitterId=null,ParticleAttachmentOptions? pending=null)
    {
        StudioTheme.Apply(this);
        source=sourceDirectory;folder=string.IsNullOrWhiteSpace(projectFolder)?null:Path.GetFullPath(projectFolder);preferredSetup=setupId;preferredEmitter=emitterId??pending?.EmitterId;this.pending=pending;
        Title="AC DAT Studio — Animated Model + Particle FX";Width=1320;Height=940;MinWidth=1040;MinHeight=740;
        var root=new DockPanel{Margin=new Thickness(18)};Content=root;var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        top.Children.Add(new TextBlock{Text="Animated model + particle FX",FontSize=26,FontWeight=FontWeights.SemiBold});
        top.Children.Add(new TextBlock{Text="Read-only playback of staged geometry, textures, compatible animation and default-script CreateParticle bindings. Pending guide settings can be previewed before applying.",Foreground=StudioTheme.Brush("Muted"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,5)});
        top.Children.Add(new TextBlock{Text="Approximate particles, not client emulation. Check the intended spawn, held-item and event path in ACE + the retail client after building DAT copies.",TextWrapping=TextWrapping.Wrap,Foreground=StudioTheme.Brush("Muted")});
        message.Foreground=StudioTheme.Brush("Muted");
        var row=new WrapPanel{Margin=new Thickness(0,9,0,0)};top.Children.Add(row);row.Children.Add(new TextBlock{Text="Setup ",VerticalAlignment=VerticalAlignment.Center});row.Children.Add(setups);row.Children.Add(new TextBlock{Text=" Emitter ",VerticalAlignment=VerticalAlignment.Center});row.Children.Add(emitters);var reload=new Button{Content="Reload project",Padding=new Thickness(10,5,10,5),Margin=new Thickness(8,0,0,0)};reload.Click+=(_,_)=>Guard(Reload);row.Children.Add(reload);top.Children.Add(message);root.Children.Add(preview);
        setups.IsEnabled=emitters.IsEnabled=pending==null;setups.SelectionChanged+=(_,_)=>{if(!loading)Guard(Configure);};emitters.SelectionChanged+=(_,_)=>{if(!loading)Guard(Configure);};Loaded+=(_,_)=>{if(initialized)return;initialized=true;Guard(Reload);};Closed+=(_,_)=>preview.Dispose();
    }
    private void Guard(Action action){try{action();}catch(Exception e){preview.Pause();message.Text=e.GetBaseException().Message;}}
    private void Reload()
    {
        using var engine=new Engine(source);staged=folder==null?new Dictionary<uint,DBObj>():engine.PreviewObjects(folder);generatedSetups=folder==null?[]:JsonFiles.Read<AssetProject>(Path.Combine(folder,"project.json")).Records.Where(r=>r.Kind==nameof(Setup)&&r.GeneratedTopology!=null).Select(r=>JsonFiles.Id(r.Id)).ToHashSet();
        var models=staged.Values.OfType<Setup>().Select(s=>new Choice(s.Id,$"Project setup {s.Id:X8} · {s.Parts.Count} parts")).ToList();
        if(preferredSetup.HasValue&&models.All(s=>s.Id!=preferredSetup.Value)){var setup=engine.Read(preferredSetup.Value) as Setup;if(setup!=null)models.Add(new(setup.Id,$"Source setup {setup.Id:X8} · {setup.Parts.Count} parts"));}
        var effects=staged.Values.OfType<ParticleEmitter>().Select(e=>new Choice(e.Id,$"Project emitter {e.Id:X8}")).ToList();if(preferredEmitter.HasValue&&effects.All(e=>e.Id!=preferredEmitter.Value))effects.Add(new(preferredEmitter,$"Source emitter {preferredEmitter:X8}"));
        loading=true;setups.ItemsSource=models.Prepend(new Choice(null,"Emitter only")).ToArray();setups.SelectedItem=models.FirstOrDefault(c=>c.Id==preferredSetup)??models.FirstOrDefault()??setups.Items[0];emitters.ItemsSource=effects.Prepend(new Choice(null,"Setup's existing bindings")).ToArray();emitters.SelectedItem=effects.FirstOrDefault(c=>c.Id==preferredEmitter)??emitters.Items[0];loading=false;Configure();
    }
    private void Configure()
    {
        var setup=(setups.SelectedItem as Choice)?.Id;var emitter=(emitters.SelectedItem as Choice)?.Id;uint? replace=null;var candidate=setup==preferredSetup?pending:null;
        if(candidate?.AttachmentId!=null&&setup.HasValue&&folder!=null)replace=ParticleAttachments.GetAttachments(source,folder,setup.Value).FirstOrDefault(a=>a.Id==candidate.AttachmentId)?.EmitterId;
        using var engine=new Engine(source);preview.Configure(engine,staged,setup,emitter,candidate,replace);if(setup.HasValue&&generatedSetups.Contains(setup.Value))preview.UseGeneratedMotionPlayback();message.Text=(folder==null?"Source DAT preview":$"Project: {folder}")+(candidate==null?"":" · Includes the pending attachment; no project changes are saved.");
    }
    public static string CaptureForVerification(string source,string folder,uint setupId,uint emitterId,ParticleAttachmentOptions? pending,double seconds,string outputPng,int width=1300,int height=920)
    {
        var window=new ParticleSceneWindow(source,folder,setupId,emitterId,pending){initialized=true};window.Reload();var clip=window.preview.SelectFirstSourceClipForVerification();window.preview.SetPreviewMovement(1);var content=(FrameworkElement)window.Content;window.Content=null;var surface=new Border{Background=window.Background,Child=content,Width=width,Height=height};StudioTheme.ApplyTo(surface);surface.SetValue(System.Windows.Documents.TextElement.ForegroundProperty,window.Foreground);surface.Measure(new Size(width,height));surface.Arrange(new Rect(0,0,width,height));surface.UpdateLayout();window.preview.AdvanceForVerification(seconds);surface.UpdateLayout();var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using(var stream=File.Create(outputPng))encoder.Save(stream);string result=$"Animation {clip:X8}, {window.preview.AnimationFrameCount} frames; {window.preview.EmitterCount} bindings; {window.preview.LiveParticleCount} live particles at {seconds:0.00}s.";window.preview.Dispose();return result;
    }
}
