using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DatReaderWriter.DBObjs;
using DBObj=DatReaderWriter.Types.DBObj;

namespace ACAssetTool;

/// <summary>Guided native-color and tint variants, staged in the current project only.</summary>
public sealed class MountLooksWindow:Window
{
    public string ProjectFolder {get;}
    public uint? SelectedSetupId {get;private set;}
    private readonly string source;
    private readonly ComboBox riderBodies=new(),mounts=new(),looks=new();
    private readonly Border swatch=new(){Width=56,Height=56,CornerRadius=new CornerRadius(9),BorderThickness=new Thickness(1),BorderBrush=StudioTheme.Brush("Border"),Margin=new Thickness(0,0,12,0)};
    private readonly TextBlock lookName=new(){FontSize=16,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock colorKind=new(){TextWrapping=TextWrapping.Wrap,Foreground=StudioTheme.Brush("Accent"),Margin=new Thickness(0,5,0,0)};
    private readonly TextBlock details=new(){TextWrapping=TextWrapping.Wrap,Foreground=StudioTheme.Brush("Muted")};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock previewCaption=new(){TextWrapping=TextWrapping.Wrap,Foreground=StudioTheme.Brush("Muted"),Margin=new Thickness(0,5,0,9)};
    private readonly TextBlock resultDetails=new(){TextWrapping=TextWrapping.Wrap,Foreground=StudioTheme.Brush("Muted")};
    private readonly AnimatedParticlePreview preview=new();
    private readonly Button add,recommended,open,reload;
    private IReadOnlyList<MountLookOption> options=[];
    private IReadOnlyList<RootInfo> roots=[];
    private IReadOnlyDictionary<uint,DBObj> objects=new Dictionary<uint,DBObj>();
    private bool busy,loading,initialized;
    private sealed record MountChoice(string Key,string Label){public override string ToString()=>Label;}
    private sealed record RiderChoice(string Key,string Label){public override string ToString()=>Label;}
    private sealed record LookChoice(MountLookOption Look){public override string ToString()=>Look.Name+(Look.IsTint?" · tint":" · native");}
    private sealed record RootInfo(uint Id,string ProfileKey,string BaseKey,string Name,string Variant,bool IsBase,string RiderKey,string RiderName,string LookKey);
    private sealed record Workspace(IReadOnlyList<MountLookOption> Options,IReadOnlyList<RootInfo> Roots,IReadOnlyDictionary<uint,DBObj> Objects);

    public MountLooksWindow(string sourceDirectory,string projectFolder)
    {
        StudioTheme.Apply(this);source=Path.GetFullPath(sourceDirectory);ProjectFolder=Path.GetFullPath(projectFolder);
        Title="AC DAT Studio — Mount colors & looks";Width=1320;Height=920;MinWidth=1060;MinHeight=740;
        var root=new DockPanel{Margin=new Thickness(18)};Content=root;
        var header=new StackPanel{Margin=new Thickness(0,0,0,14)};DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        header.Children.Add(new TextBlock{Text="Mount colors & looks",FontSize=26,FontWeight=FontWeights.SemiBold});
        header.Children.Add(Hint("Choose a mount and a native palette or labeled tint. Add it to the project, then review its actual textures in 3D."));
        var footer=new Border{Background=StudioTheme.Brush("PanelRaised"),CornerRadius=new CornerRadius(8),Padding=new Thickness(12),Margin=new Thickness(0,12,0,0),Child=status};DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        var body=new Grid();body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(350)});body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});root.Children.Add(body);
        var left=new DockPanel{Margin=new Thickness(0,0,15,0)};body.Children.Add(left);
        var actions=new StackPanel{Margin=new Thickness(0,8,0,0)};DockPanel.SetDock(actions,Dock.Bottom);left.Children.Add(actions);
        add=Button("Add chosen look to project",AddChosen);add.Style=StudioTheme.PrimaryButton;actions.Children.Add(add);
        recommended=Button("Add recommended looks",AddRecommended);actions.Children.Add(recommended);
        open=Button("Open selected setup in Studio",()=>{DialogResult=true;return Task.CompletedTask;});actions.Children.Add(open);
        var form=new StackPanel{Margin=new Thickness(14)};left.Children.Add(new Border{Background=StudioTheme.Brush("Panel"),BorderBrush=StudioTheme.Brush("Border"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(12),Child=new ScrollViewer{Content=form,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled}});
        form.Children.Add(Heading("1. Preview rider body"));form.Children.Add(riderBodies);
        form.Children.Add(Heading("2. Choose a mount"));form.Children.Add(mounts);
        form.Children.Add(Heading("3. Choose a look"));form.Children.Add(looks);
        var colorRow=new DockPanel{Margin=new Thickness(0,14,0,9)};DockPanel.SetDock(swatch,Dock.Left);colorRow.Children.Add(swatch);var colorText=new StackPanel{VerticalAlignment=VerticalAlignment.Center};colorText.Children.Add(lookName);colorText.Children.Add(colorKind);colorRow.Children.Add(colorText);form.Children.Add(colorRow);
        form.Children.Add(new Expander{Header="Color source details",Content=details,Margin=new Thickness(0,4,0,6)});
        form.Children.Add(Heading("Review before building"));
        form.Children.Add(Hint("The swatch identifies the chosen look. Add chosen look stages its real texture and palette changes for the preview."));
        form.Children.Add(Hint("Adding a look applies it to every matching rider body in this project. The rider selector changes the preview only."));
        form.Children.Add(Hint("Recommended looks adds up to two extra looks per base mount and rider body. Already-added looks are reused."));
        form.Children.Add(Hint("The rider keeps their face, hair, clothing and dyes. New looks use the same seating and animation as their base mount."));
        form.Children.Add(Hint("Changes are saved to this project. Build separate DAT copies in Studio when the result is ready."));
        reload=Button("Reload project",Reload);form.Children.Add(reload);
        var right=new DockPanel();Grid.SetColumn(right,1);body.Children.Add(right);
        var previewHeader=new StackPanel();DockPanel.SetDock(previewHeader,Dock.Top);right.Children.Add(previewHeader);
        previewHeader.Children.Add(new TextBlock{Text="Staged model & animation",FontSize=17,FontWeight=FontWeights.SemiBold});previewHeader.Children.Add(previewCaption);
        var result=new Expander{Header="Last change details",Content=new ScrollViewer{Content=resultDetails,MaxHeight=140,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},Margin=new Thickness(0,9,0,0)};DockPanel.SetDock(result,Dock.Bottom);right.Children.Add(result);right.Children.Add(preview);
        riderBodies.SelectionChanged+=(_,_)=>{if(!loading)SelectLook();};mounts.SelectionChanged+=(_,_)=>{if(!loading)SelectMount();};looks.SelectionChanged+=(_,_)=>{if(!loading)SelectLook();};
        Loaded+=async(_,_)=>{if(initialized)return;initialized=true;await Guard(Reload);};Closing+=(_,e)=>{if(busy)e.Cancel=true;};Closed+=(_,_)=>preview.Dispose();
        status.Text="Loading mount looks from the current project…";SetBusy(true);
    }
    private static TextBlock Hint(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Foreground=StudioTheme.Brush("Muted"),Margin=new Thickness(0,6,0,5)};
    private static TextBlock Heading(string text)=>new(){Text=text,FontSize=15,FontWeight=FontWeights.SemiBold,Foreground=StudioTheme.Brush("Accent"),Margin=new Thickness(0,9,0,8)};
    private Button Button(string text,Func<Task> action){var button=new Button{Content=text,Margin=new Thickness(0,7,0,0)};button.Click+=async(_,_)=>await Guard(action);return button;}
    private async Task Guard(Func<Task> action){try{await action();}catch(Exception e){status.Text=e.GetBaseException().Message;SetBusy(false);}}
    private void SetBusy(bool value)
    {
        busy=value;Cursor=value?System.Windows.Input.Cursors.Wait:null;riderBodies.IsEnabled=mounts.IsEnabled=looks.IsEnabled=!value;
        add.IsEnabled=!value&&looks.SelectedItem is LookChoice;recommended.IsEnabled=!value&&options.Count>0;open.IsEnabled=!value&&SelectedSetupId.HasValue;reload.IsEnabled=!value;
    }
    private Workspace ReadWorkspace()
    {
        var metadata=ReadRoots();var available=MountPaletteVariants.GetLooks(source,ProjectFolder);using var engine=new Engine(source);return new(available,metadata,engine.PreviewObjects(ProjectFolder));
    }
    private RootInfo[] ReadRoots()
    {
        var project=JsonFiles.Read<AssetProject>(Path.Combine(ProjectFolder,"project.json"));if(project.RecordWorkspace)throw new InvalidDataException("Open a generated mount asset project to add mount looks.");
        return project.Records.Where(r=>r.Kind==nameof(Setup)&&r.GeneratedTopology!=null).Select(r=>{var t=r.GeneratedTopology!;string bodyKey=string.IsNullOrWhiteSpace(t.RiderKey)?t.RiderSetupId switch{0x02000001=>"human-male",0x0200004E=>"human-female",_=>$"setup-{t.RiderSetupId:x8}"}:t.RiderKey;string bodyName=string.IsNullOrWhiteSpace(t.RiderName)?t.RiderSetupId switch{0x02000001=>"Human male",0x0200004E=>"Human female",_=>$"Native rider {t.RiderSetupId:X8}"}:t.RiderName;return new RootInfo(JsonFiles.Id(r.Id),t.ProfileKey,CommonKey(string.IsNullOrWhiteSpace(t.BaseProfileKey)?t.ProfileKey:t.BaseProfileKey),t.ProfileName,t.VariantName,string.IsNullOrWhiteSpace(t.SharedFromSetupId),bodyKey,bodyName,r.MountLook?.Key??"");}).ToArray();
    }
    private static string CommonKey(string key)=>key.EndsWith("-female",StringComparison.OrdinalIgnoreCase)?key[..^7]:key;
    private async Task Reload()
    {
        string? baseKey=(mounts.SelectedItem as MountChoice)?.Key,lookKey=(looks.SelectedItem as LookChoice)?.Look.Key,bodyKey=(riderBodies.SelectedItem as RiderChoice)?.Key;
        SetBusy(true);status.Text="Reading available native palettes and staged mount models…";
        try{var workspace=await Task.Run(ReadWorkspace);ApplyWorkspace(workspace,baseKey,lookKey,preferredRider:bodyKey);status.Text=options.Count==0?"This project has no supported generated mount looks. Import a mount project first.":"Choose a rider and look. Adding a look applies it to all matching body variants; the preview follows the selected rider.";}
        finally{SetBusy(false);}
    }
    private void ApplyWorkspace(Workspace workspace,string? baseKey,string? lookKey,uint? selectedSetup=null,string? preferredRider=null)
    {
        options=workspace.Options;roots=workspace.Roots;objects=workspace.Objects;
        var savedRoot=selectedSetup.HasValue?roots.FirstOrDefault(r=>r.Id==selectedSetup):null;preferredRider??=(riderBodies.SelectedItem as RiderChoice)?.Key??savedRoot?.RiderKey;
        var bodies=roots.GroupBy(r=>r.RiderKey).Select(g=>new RiderChoice(g.Key,g.First().RiderName)).ToArray();
        loading=true;riderBodies.ItemsSource=bodies;riderBodies.SelectedItem=bodies.FirstOrDefault(b=>b.Key==preferredRider)??bodies.FirstOrDefault();loading=false;
        var choices=options.Select(o=>o.BaseProfileKey).Distinct(StringComparer.OrdinalIgnoreCase).Select(key=>new MountChoice(key,MountName(key))).OrderBy(c=>c.Label).ToArray();
        if(savedRoot is { } saved){baseKey=saved.BaseKey;lookKey=!string.IsNullOrWhiteSpace(saved.LookKey)?saved.LookKey:options.FirstOrDefault(o=>o.BaseProfileKey.Equals(baseKey,StringComparison.OrdinalIgnoreCase)&&(o.Key.Equals(saved.Variant,StringComparison.OrdinalIgnoreCase)||o.Name.Equals(saved.Variant,StringComparison.OrdinalIgnoreCase)))?.Key??lookKey;}
        loading=true;mounts.ItemsSource=choices;mounts.SelectedItem=choices.FirstOrDefault(c=>c.Key.Equals(baseKey,StringComparison.OrdinalIgnoreCase))??choices.FirstOrDefault();loading=false;
        SelectMount(lookKey);
    }
    private string MountName(string key)
    {
        var root=FindBase(key,false);if(string.IsNullOrWhiteSpace(root?.Name))return Humanize(key);return root.Name.Replace(root.RiderName,"",StringComparison.OrdinalIgnoreCase).Trim(' ','(',')','[',']','·','—','–','-','/');
    }
    private static string Humanize(string key)=>CultureInfo.CurrentCulture.TextInfo.ToTitleCase(key.Replace('-',' ').Replace('_',' '));
    private RootInfo? FindBase(string key,bool forSelectedBody=true)=>roots.Where(r=>(r.BaseKey.Equals(key,StringComparison.OrdinalIgnoreCase)||r.ProfileKey.Equals(key,StringComparison.OrdinalIgnoreCase))&&(!forSelectedBody||(riderBodies.SelectedItem is RiderChoice body&&r.RiderKey==body.Key))).OrderBy(r=>r.IsBase?0:1).FirstOrDefault();
    private void SelectMount(string? preferredLook=null)
    {
        if(mounts.SelectedItem is not MountChoice choice){looks.ItemsSource=null;SelectedSetupId=null;previewCaption.Text="Import a generated mount project to begin.";SetBusy(busy);return;}
        var list=options.Where(o=>o.BaseProfileKey.Equals(choice.Key,StringComparison.OrdinalIgnoreCase)).Select(o=>new LookChoice(o)).ToArray();
        loading=true;looks.ItemsSource=list;looks.SelectedItem=list.FirstOrDefault(c=>c.Look.Key.Equals(preferredLook,StringComparison.OrdinalIgnoreCase))??list.FirstOrDefault();loading=false;SelectLook();
        SetBusy(busy);
    }
    private void SelectLook()
    {
        if(looks.SelectedItem is not LookChoice choice){lookName.Text="No look selected";colorKind.Text=details.Text="";swatch.Background=StudioTheme.Brush("PanelRaised");SetBusy(busy);return;}
        var look=choice.Look;lookName.Text=look.Name;colorKind.Text=look.IsTint?"Tint · an authored color treatment":"Native · an AC palette or source appearance";
        details.Text=$"Color reference: {look.Hex}\n{look.NativeSource}";
        try{var brush=new SolidColorBrush(SwatchColor(look.Hex));brush.Freeze();swatch.Background=brush;}catch(Exception e) when(e is FormatException or ArgumentException or NotSupportedException){swatch.Background=StudioTheme.Brush("PanelRaised");colorKind.Text+=" · swatch unavailable";}
        SetBusy(busy);
        ShowSelectionPreview();
    }
    private void ShowSelectionPreview()
    {
        if(mounts.SelectedItem is not MountChoice mount||riderBodies.SelectedItem is not RiderChoice body||looks.SelectedItem is not LookChoice look)return;
        var selected=roots.FirstOrDefault(r=>r.BaseKey.Equals(mount.Key,StringComparison.OrdinalIgnoreCase)&&r.RiderKey==body.Key&&r.LookKey==look.Look.Key)??FindBase(mount.Key);
        if(selected==null){SelectedSetupId=null;previewCaption.Text="This mount has no staged setup for the selected rider body.";SetBusy(busy);return;}
        SelectedSetupId=selected.Id;ShowSetup(selected.Id,selected.LookKey==look.Look.Key);SetBusy(busy);
    }
    private static Color SwatchColor(string hex)
    {
        string text=hex.Trim();if(text.StartsWith("0x",StringComparison.OrdinalIgnoreCase))text=text[2..];if(!text.StartsWith('#'))text="#"+text;return (Color)ColorConverter.ConvertFromString(text);
    }
    private void ShowSetup(uint id,bool added)
    {
        if(!objects.TryGetValue(id,out var asset)||asset is not Setup)return;
        try{using var engine=new Engine(source);preview.ConfigureAsset(engine,objects,asset);preview.UseGeneratedMotionPlayback();preview.SelectGeneratedMotion(MountAssets.Run);preview.SetCameraView(-135,0.65);
            var name=roots.FirstOrDefault(r=>r.Id==id);previewCaption.Text=added?$"Actual staged result: {name?.Name??Humanize(name?.ProfileKey??"mount look")}. Build DAT copies in Studio to use it.":$"Current staged base: {MountName((mounts.SelectedItem as MountChoice)?.Key??"")}. Add the chosen look to preview its actual texture changes.";}
        catch(Exception e){previewCaption.Text="Staged preview needs attention: "+e.GetBaseException().Message;}
    }
    private async Task AddChosen()
    {
        if(mounts.SelectedItem is not MountChoice mount||looks.SelectedItem is not LookChoice look)return;
        await ApplyChange(()=>MountPaletteVariants.Add(source,ProjectFolder,mount.Key,look.Look.Key),mount.Key,look.Look.Key);
    }
    private Task AddRecommended()=>ApplyChange(()=>MountPaletteVariants.AddRecommended(source,ProjectFolder),(mounts.SelectedItem as MountChoice)?.Key,(looks.SelectedItem as LookChoice)?.Look.Key);
    private async Task ApplyChange(Func<MountLookResult> change,string? baseKey,string? lookKey)
    {
        string? bodyKey=(riderBodies.SelectedItem as RiderChoice)?.Key;SetBusy(true);status.Text="Adding mount looks to the project and preparing their actual preview…";
        try
        {
            var result=await Task.Run(change);uint selected=JsonFiles.Id(result.SelectedSetupId);SelectedSetupId=selected;
            string summary=$"Project ready · {result.AddedSetups} setups, {result.AddedMeshes} meshes, {result.AddedImages} images added. Already-added looks are reused.";
            resultDetails.Text=summary+"\n\n"+string.Join("\n\n",result.Warnings);
            try
            {
                var workspace=await Task.Run(ReadWorkspace);ApplyWorkspace(workspace,baseKey,lookKey,selected,bodyKey);
                status.Text=summary+(result.Warnings.Count>0?$" {result.Warnings.Count} notes are available in Last change details.":" Review the result, then open it in Studio.");
            }
            catch(Exception e){preview.Pause();previewCaption.Text="The project change was saved. Reload the preview or open the selected setup in Studio to review it.";status.Text=summary+" Preview unavailable: "+e.GetBaseException().Message;}
        }
        finally{SetBusy(false);}
    }
    public static string CaptureForVerification(string source,string projectFolder,string outputPng,string? baseProfileKey=null,string? lookKey=null,uint? selectedSetupId=null,int width=1320,int height=920)
    {
        var window=new MountLooksWindow(source,projectFolder){initialized=true};
        try
        {
            window.ApplyWorkspace(window.ReadWorkspace(),baseProfileKey,lookKey,selectedSetupId);window.status.Text=selectedSetupId.HasValue?"Actual saved look preview · generated Run motion · original DATs remain read-only.":"Choose a look, then add it to preview the saved texture changes.";window.SetBusy(false);
            var content=(FrameworkElement)window.Content;window.Content=null;var surface=new Border{Background=window.Background,Child=content,Width=width,Height=height};StudioTheme.ApplyTo(surface);surface.Measure(new Size(width,height));surface.Arrange(new Rect(0,0,width,height));surface.UpdateLayout();window.preview.AdvanceForVerification(1.5);surface.UpdateLayout();var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using(var file=File.Create(outputPng))encoder.Save(file);
            return $"{window.riderBodies.Items.Count} rider bodies; {window.mounts.Items.Count} base mounts; {window.looks.Items.Count} choices for the selected mount; setup {window.SelectedSetupId:X8}; staged visual {window.preview.HasVisualAsset}; FX bindings {window.preview.EmitterCount}; live sprites {window.preview.LiveParticleCount}.";
        }
        finally{window.preview.Dispose();}
    }
    public static IReadOnlyList<string> VerifySwatches()
    {
        var window=new MountLooksWindow(System.Environment.CurrentDirectory,System.Environment.CurrentDirectory){initialized=true};var checks=new List<string>();
        try
        {
            foreach(var (hex,expected) in new[]{("336699",Color.FromRgb(0x33,0x66,0x99)),("#336699",Color.FromRgb(0x33,0x66,0x99)),("80336699",Color.FromArgb(0x80,0x33,0x66,0x99))})
            {
                window.looks.ItemsSource=new[]{new LookChoice(new MountLookOption{BaseProfileKey="swatch-check",Key=hex,Name="Swatch check",Hex=hex})};window.looks.SelectedIndex=0;
                if(window.swatch.Background is not SolidColorBrush brush||brush.Color!=expected||window.colorKind.Text.Contains("unavailable",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("The actual look picker did not display color "+hex);
                checks.Add("Actual mount look swatch displays "+hex+" with the expected RGB/alpha");
            }
            return checks;
        }
        finally{window.preview.Dispose();}
    }
    public static IReadOnlyList<string> VerifyRiderPreview(string source,string projectFolder,int expectedBodies=0)
    {
        var window=new MountLooksWindow(source,projectFolder){initialized=true};var checks=new List<string>();void Check(bool pass,string text){if(!pass)throw new InvalidDataException(text);checks.Add(text);}
        try
        {
            var workspace=window.ReadWorkspace();window.ApplyWorkspace(workspace,null,"native");
            Check(window.riderBodies.Items.Count>0&&(expectedBodies==0||window.riderBodies.Items.Count==expectedBodies),"Mount look picker lists the exact expected native rider body count");
            string key=((MountChoice)window.mounts.SelectedItem).Key;var bodies=window.riderBodies.Items.Cast<RiderChoice>().ToArray();
            foreach(var body in bodies)
            {
                window.riderBodies.SelectedItem=body;var selected=workspace.Roots.SingleOrDefault(r=>r.Id==window.SelectedSetupId);
                Check(selected!=null&&selected.RiderKey==body.Key&&window.preview.DisplayedSetupId==selected.Id,$"Actual look preview selects {body.Label}'s matching setup rather than a human fallback");
            }
            if(bodies.Length>1)
            {
                var selected=bodies[^1];var first=workspace.Roots.First(r=>r.BaseKey==key&&r.RiderKey==bodies[0].Key&&r.IsBase);
                window.ApplyWorkspace(workspace,key,"native",first.Id,selected.Key);
                Check(workspace.Roots.Single(r=>r.Id==window.SelectedSetupId).RiderKey==selected.Key,"Post-add reload honors the selected preview body even when the backend result names another body first");
            }
            return checks;
        }
        finally{window.preview.Dispose();}
    }
}
