using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DatReaderWriter.DBObjs;
using DBObj=DatReaderWriter.Types.DBObj;

namespace ACAssetTool;

/// <summary>Creates an isolated mount asset project; never installs or merges DAT records.</summary>
public sealed class MountImportWindow:Window
{
    public string? ProjectFolder {get;private set;}
    public uint? SelectedSetupId=>(createdRoots.SelectedItem as RootChoice)?.Id;
    private readonly string sourceDirectory;
    private readonly string? activeProjectFolder;
    private readonly TextBox bakeFile=new(){IsReadOnly=true};
    private readonly ComboBox riderBodies=new();
    private readonly ComboBox profiles=new();
    private readonly TextBlock profileInfo=new(){TextWrapping=TextWrapping.Wrap};
    private readonly TextBox destination=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock previewCaption=new(){Text="Choose a sampled profile to view its native mount reference.",TextWrapping=TextWrapping.Wrap};
    private readonly ComboBox createdRoots=new(){Visibility=Visibility.Collapsed};
    private readonly AnimatedParticlePreview preview=new();
    private readonly Button import,open,browseBake,browseParent;
    private readonly string stamp=DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..6];
    private IReadOnlyList<MountBakeProfile> available=[];
    private IReadOnlyDictionary<uint,DBObj> objects=new Dictionary<uint,DBObj>();
    private string? parentFolder;
    private bool loading,busy,initialized;
    private sealed record ProfileChoice(string Key,string Label,MountBakeProfile? Profile){public override string ToString()=>Label;}
    private sealed record RiderChoice(string Key,string Label){public override string ToString()=>Label;}
    private sealed record RootChoice(uint Id,string Label){public override string ToString()=>Label;}

    public MountImportWindow(string source,string? activeProjectFolder=null,string? bakePath=null)
    {
        StudioTheme.Apply(this);sourceDirectory=Path.GetFullPath(source);this.activeProjectFolder=activeProjectFolder;
        Title="AC DAT Studio — Import mount assets";Width=1320;Height=940;MinWidth=1080;MinHeight=760;
        var root=new DockPanel{Margin=new Thickness(18)};Content=root;
        var header=new StackPanel{Margin=new Thickness(0,0,0,14)};DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        header.Children.Add(new TextBlock{Text="Import mount assets",FontSize=26,FontWeight=FontWeights.SemiBold});
        header.Children.Add(Hint("Sampled Gromnie Grand Prix rider poses and native AC models → a new editable project → separate DAT copies."));
        var body=new Grid();body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(370)});body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});root.Children.Add(body);
        var left=new DockPanel{Margin=new Thickness(0,0,14,0)};body.Children.Add(left);
        var actions=new StackPanel{Margin=new Thickness(0,10,0,0)};DockPanel.SetDock(actions,Dock.Bottom);left.Children.Add(actions);
        import=ActionButton("Create NEW mount project",CreateProject);import.Style=StudioTheme.PrimaryButton;import.IsEnabled=false;actions.Children.Add(import);
        open=ActionButton("Open created project in Studio",()=>{DialogResult=true;return Task.CompletedTask;});open.IsEnabled=false;open.Margin=new Thickness(0,7,0,0);actions.Children.Add(open);
        var form=new StackPanel{Margin=new Thickness(14)};left.Children.Add(new Border{Background=StudioTheme.Brush("Panel"),BorderBrush=StudioTheme.Brush("Border"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(12),Child=new ScrollViewer{Content=form,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled}});
        form.Children.Add(Heading("1. Sampled pose pack"));form.Children.Add(bakeFile);browseBake=ActionButton("Choose bake JSON…",ChooseBake);form.Children.Add(browseBake);
        form.Children.Add(Heading("2. Rider body"));form.Children.Add(riderBodies);form.Children.Add(Hint("Choose all playable bodies or one native rider rig. Olthoi are excluded."));
        form.Children.Add(Heading("3. Mount profile"));form.Children.Add(profiles);profileInfo.Foreground=StudioTheme.Brush("Muted");profileInfo.Margin=new Thickness(0,9,0,0);form.Children.Add(profileInfo);
        form.Children.Add(Heading("4. New project location"));form.Children.Add(destination);browseParent=ActionButton("Choose parent folder…",ChooseParent);form.Children.Add(browseParent);
        form.Children.Add(Hint("A new child folder is created. The active project and original DAT files are never merged or replaced."));
        form.Children.Add(Heading("What this creates"));form.Children.Add(Hint("Rider and mount setups, looping animations, steering, grounded collision and private mount textures. Each profile uses its own native playable rider body and scale."));
        form.Children.Add(Hint("For riding in game, install the companion ACE-Mounts server package and use this build's DATs and mounts.json on your test shard. The server keeps the rider's current face, hair, clothing and dyes."));
        var right=new DockPanel();Grid.SetColumn(right,1);body.Children.Add(right);var title=new StackPanel{Margin=new Thickness(0,0,0,9)};DockPanel.SetDock(title,Dock.Top);right.Children.Add(title);
        title.Children.Add(new TextBlock{Text="Model & animation preview",FontSize=17,FontWeight=FontWeights.SemiBold});previewCaption.Foreground=StudioTheme.Brush("Muted");previewCaption.Margin=new Thickness(0,4,0,8);title.Children.Add(previewCaption);title.Children.Add(createdRoots);right.Children.Add(preview);
        var footer=new Border{Background=StudioTheme.Brush("PanelRaised"),CornerRadius=new CornerRadius(8),Padding=new Thickness(11),Margin=new Thickness(0,12,0,0),Child=status};DockPanel.SetDock(footer,Dock.Bottom);root.Children.Insert(1,footer);
        riderBodies.SelectionChanged+=(_,_)=>{if(!loading)SetProfileChoices();};profiles.SelectionChanged+=(_,_)=>{if(!loading)SelectProfile();};createdRoots.SelectionChanged+=(_,_)=>{if(!loading&&SelectedSetupId.HasValue)ShowCreatedPreview();};
        bakeFile.Text=bakePath??FindDefaultBake()??"";
        Loaded+=async(_,_)=>{if(initialized)return;initialized=true;if(File.Exists(bakeFile.Text))await Guard(LoadProfiles);else status.Text="Choose a portable mount-bake.json pack to begin.";};
        Closing+=(_,e)=>{if(busy)e.Cancel=true;};Closed+=(_,_)=>preview.Dispose();
    }
    private static TextBlock Heading(string text)=>new(){Text=text,FontSize=15,FontWeight=FontWeights.SemiBold,Foreground=StudioTheme.Brush("Accent"),Margin=new Thickness(0,10,0,8)};
    private static TextBlock Hint(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Foreground=StudioTheme.Brush("Muted"),Margin=new Thickness(0,6,0,5)};
    private Button ActionButton(string text,Func<Task> action){var b=new Button{Content=text,Margin=new Thickness(0,7,0,0)};b.Click+=async(_,_)=>await Guard(action);return b;}
    private async Task Guard(Func<Task> action){try{await action();}catch(Exception e){status.Text=e.GetBaseException().Message;}}
    private void SetBusy(bool value)
    {
        busy=value;Cursor=value?System.Windows.Input.Cursors.Wait:null;bool editable=!value&&ProjectFolder==null;
        browseBake.IsEnabled=browseParent.IsEnabled=profiles.IsEnabled=riderBodies.IsEnabled=editable;import.IsEnabled=editable&&profiles.SelectedItem!=null&&parentFolder!=null;open.IsEnabled=!value&&ProjectFolder!=null;createdRoots.IsEnabled=!value;
    }
    private async Task ChooseBake()
    {
        var dialog=new Microsoft.Win32.OpenFileDialog{Title="Choose sampled mount poses",Filter="Mount bake JSON (*.json)|*.json",CheckFileExists=true};if(dialog.ShowDialog(this)!=true)return;bakeFile.Text=dialog.FileName;await LoadProfiles();
    }
    private async Task LoadProfiles()
    {
        SetBusy(true);status.Text="Validating sampled profiles…";
        try{var path=bakeFile.Text;available=await Task.Run(()=>MountAssets.Profiles(path));SetRiderChoices();SetProfileChoices();status.Text=$"Loaded {available.Count} sampled profiles across {available.Select(BodyKey).Distinct().Count()} native rider bodies. Choose a body, mount and parent folder for a new project.";}
        finally{SetBusy(false);}
    }
    private void SetProfileChoices(string? selectedKey=null)
    {
        var body=(riderBodies.SelectedItem as RiderChoice)?.Key??"";var filtered=available.Where(p=>body.Length==0||BodyKey(p)==body).ToArray();
        var choices=filtered.Select(p=>new ProfileChoice(p.Key,p.Name,p)).Prepend(new ProfileChoice(body.Length==0?"all":"rider:"+body,$"All mounts · {filtered.Length} profiles",null)).ToArray();
        loading=true;profiles.ItemsSource=choices;profiles.SelectedItem=choices.FirstOrDefault(p=>p.Key==selectedKey)??choices[0];loading=false;SelectProfile();
    }
    private void SetRiderChoices()
    {
        var choices=available.GroupBy(BodyKey).Select(g=>new RiderChoice(g.Key,BodyName(g.First()))).ToArray();
        loading=true;riderBodies.ItemsSource=choices.Prepend(new RiderChoice("","All playable rider bodies")).ToArray();riderBodies.SelectedIndex=0;loading=false;
    }
    private static string BodyKey(MountBakeProfile profile)=>!string.IsNullOrWhiteSpace(profile.RiderKey)?profile.RiderKey:profile.RiderSetupId switch{0x02000001=>"human-male",0x0200004E=>"human-female",_=>$"setup-{profile.RiderSetupId:x8}"};
    private static string BodyName(MountBakeProfile profile)=>!string.IsNullOrWhiteSpace(profile.RiderName)?profile.RiderName:profile.RiderSetupId switch{0x02000001=>"Human male",0x0200004E=>"Human female",_=>$"Native rider {profile.RiderSetupId:X8}"};
    private static int Frames(MountBakeClip clip)=>clip.Frames.Count>0?clip.Frames.Count:clip.FrameCount;
    private void SelectProfile()
    {
        if(profiles.SelectedItem is not ProfileChoice choice)return;
        if(choice.Profile is { } p)profileInfo.Text=$"{p.Name}\nRider: {BodyName(p)}\nNative scale: {p.NativeRiderScale:0.###} · {p.RiderPartCount} rider parts\nCombined rig: {p.Parts.Count} rigid parts\n\n"+string.Join("\n",p.Clips.Select(c=>$"{c.Name} · {Frames(c)} frames · {c.Fps:0.##} FPS"));
        else{var body=(riderBodies.SelectedItem as RiderChoice)?.Key??"";var filtered=available.Where(p=>body.Length==0||BodyKey(p)==body).ToArray();profileInfo.Text=$"Creates one project containing {filtered.Length} mount profiles across {filtered.Select(BodyKey).Distinct().Count()} native rider bodies.\n\nChoose one body to import only its mounts. Appearance uses native source textures.";}
        UpdateDestination();if(ProjectFolder!=null)return;var selectedBody=(riderBodies.SelectedItem as RiderChoice)?.Key??"";var reference=choice.Profile??available.FirstOrDefault(p=>selectedBody.Length==0||BodyKey(p)==selectedBody);if(reference==null)return;
        try{using var engine=new Engine(sourceDirectory);preview.ConfigureAsset(engine,new Dictionary<uint,DBObj>(),engine.Read(reference.MountSetupId));previewCaption.Text=$"Native {reference.Name} reference. Create the project to preview its combined rider rig and baked motions.";}
        catch(Exception e){previewCaption.Text="Native reference unavailable: "+e.GetBaseException().Message;}
    }
    private Task ChooseParent()
    {
        var dialog=new Microsoft.Win32.OpenFolderDialog{Title="Choose a parent folder for a NEW mount project"};if(dialog.ShowDialog(this)!=true)return Task.CompletedTask;parentFolder=dialog.FolderName;UpdateDestination();SetBusy(false);return Task.CompletedTask;
    }
    private void UpdateDestination()
    {
        if(parentFolder==null){destination.Text="Choose a parent folder. A new project folder will be created inside it.";return;}
        string key=(profiles.SelectedItem as ProfileChoice)?.Key??"mount";key=new string(key.Where(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_').Take(40).ToArray());if(key.Length==0)key="mount";
        destination.Text=Path.Combine(parentFolder,$"AC-Mount-{key}-{stamp}");
    }
    internal static void ValidateDestination(string folder,string? activeProject)
    {
        if(string.IsNullOrWhiteSpace(folder))throw new InvalidDataException("Choose a new project location.");string full=Path.GetFullPath(folder);
        if(!string.IsNullOrWhiteSpace(activeProject)&&string.Equals(Path.TrimEndingDirectorySeparator(full),Path.TrimEndingDirectorySeparator(Path.GetFullPath(activeProject)),StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Mount import cannot merge into the active project.");
        if(Directory.Exists(full)||File.Exists(full))throw new IOException("Mount import requires a new folder. Choose another parent location or reopen the tool.");
    }
    private async Task CreateProject()
    {
        if(profiles.SelectedItem is not ProfileChoice choice||parentFolder==null)throw new InvalidOperationException("Choose a sampled profile and parent folder first.");
        string output=destination.Text,path=bakeFile.Text;ValidateDestination(output,activeProjectFolder);SetBusy(true);status.Text="Creating the new mount project…";
        try{var result=await Task.Run(()=>MountAssets.Import(sourceDirectory,path,choice.Key,output));ProjectFolder=output;LoadCreatedProject(result);status.Text=$"Created {Path.GetFileName(output)}. Review the combined preview, then Open created project in Studio and Build DAT copies.";}
        finally{SetBusy(false);}
    }
    private void LoadCreatedProject(AssetProject result)
    {
        if(ProjectFolder==null)return;using var engine=new Engine(sourceDirectory);objects=engine.PreviewObjects(ProjectFolder);
        var ids=(result.RootIds.Count>0?result.RootIds:[result.RootId]).Select(JsonFiles.Id).ToArray();
        var roots=ids.Select(id=>{var key=result.Records.FirstOrDefault(r=>JsonFiles.Id(r.Id)==id)?.GeneratedTopology?.ProfileKey;var name=available.FirstOrDefault(p=>p.Key==key)?.Name??$"Mount {id:X8}";return new RootChoice(id,name);}).ToArray();
        loading=true;createdRoots.ItemsSource=roots;createdRoots.SelectedIndex=0;createdRoots.Visibility=Visibility.Visible;loading=false;ShowCreatedPreview();
    }
    private void ShowCreatedPreview()
    {
        if(!SelectedSetupId.HasValue)return;try{using var engine=new Engine(sourceDirectory);preview.Configure(engine,objects,SelectedSetupId.Value);preview.UseGeneratedMotionPlayback();previewCaption.Text="Created project: combined rider + mount. Choose a baked clip from Animation; generated gaits repeat at their stored motion-table rate.";}
        catch(Exception e){previewCaption.Text="Created project preview needs attention: "+e.GetBaseException().Message;}
    }
    private static string? FindDefaultBake()
    {
        var roots=new[]{Path.Combine(AppContext.BaseDirectory,"..","mounts","GromnieGrandPrix"),Path.Combine(AppContext.BaseDirectory,"mounts","GromnieGrandPrix"),Path.Combine(System.Environment.CurrentDirectory,"outputs","ACAssetTool","mounts","GromnieGrandPrix")};
        foreach(string name in new[]{"mount-index.json","mount-bake.json"})foreach(string root in roots)
        {var file=Path.GetFullPath(Path.Combine(root,name));if(File.Exists(file))return file;}return null;
    }
    public static IReadOnlyList<string> VerifyDestinationConstraints(string existingProject)
    {
        var checks=new List<string>();bool rejected=false;try{ValidateDestination(existingProject,null);}catch(IOException){rejected=true;}if(!rejected)throw new InvalidDataException("Existing project was accepted.");checks.Add("Mount wizard rejects an existing destination folder");
        string future=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(existingProject))!,"mount-test-"+Guid.NewGuid().ToString("N"));rejected=false;try{ValidateDestination(future,future);}catch(InvalidDataException){rejected=true;}if(!rejected)throw new InvalidDataException("Active project merge was accepted.");checks.Add("Mount wizard rejects the active project even before it exists");ValidateDestination(future,null);checks.Add("Mount wizard accepts a separate new destination without creating it");return checks;
    }
    public static IReadOnlyList<string> VerifyRiderSelectors(string source,string bakePath,int expectedBodies=0)
    {
        var window=new MountImportWindow(source,bakePath:bakePath){initialized=true};var checks=new List<string>();void Check(bool pass,string text){if(!pass)throw new InvalidDataException(text);checks.Add(text);}
        try
        {
            window.available=MountAssets.Profiles(bakePath);window.SetRiderChoices();window.SetProfileChoices();var bodies=window.riderBodies.Items.Cast<RiderChoice>().Where(r=>r.Key.Length>0).ToArray();
            Check(bodies.Length>0&&(expectedBodies==0||bodies.Length==expectedBodies),"Import picker lists all expected native rider bodies plus All bodies");
            Check(((ProfileChoice)window.profiles.SelectedItem).Key=="all","Import defaults to all rider bodies without requiring a body ID");
            foreach(var body in bodies)
            {
                window.riderBodies.SelectedItem=body;var displayed=window.profiles.Items.Cast<ProfileChoice>().ToArray();
                Check(displayed.Length==window.available.Count(p=>BodyKey(p)==body.Key)+1&&displayed[0].Key=="rider:"+body.Key&&displayed.Skip(1).All(p=>p.Profile!=null&&BodyKey(p.Profile)==body.Key),$"Actual import selection filters profiles and selects rider:{body.Key}");
                var sample=displayed.Skip(1).FirstOrDefault();if(sample?.Profile is { } p){window.profiles.SelectedItem=sample;Check(p.Clips.All(c=>Frames(c)>0&&window.profileInfo.Text.Contains($"{Frames(c)} frames",StringComparison.Ordinal)),$"{body.Label}: lightweight clip summaries display their actual positive frame counts");}
            }
            return checks;
        }
        finally{window.preview.Dispose();}
    }
    public static void CaptureForVerification(string source,string bakePath,string profileKey,string projectFolder,string outputPng,int width=1320,int height=940)
    {
        var window=new MountImportWindow(source,bakePath:bakePath){initialized=true,loading=true};
        try
        {
            window.available=MountAssets.Profiles(bakePath);window.SetRiderChoices();var requested=window.available.FirstOrDefault(p=>p.Key==profileKey);
            string? bodyKey=requested!=null?BodyKey(requested):profileKey.StartsWith("rider:",StringComparison.OrdinalIgnoreCase)?profileKey[6..]:null;
            if(bodyKey!=null){window.loading=true;window.riderBodies.SelectedItem=window.riderBodies.Items.Cast<RiderChoice>().FirstOrDefault(r=>r.Key==bodyKey)??window.riderBodies.Items[0];window.loading=false;}
            window.SetProfileChoices(profileKey);window.ProjectFolder=projectFolder;window.destination.Text=projectFolder;var project=JsonFiles.Read<AssetProject>(Path.Combine(projectFolder,"project.json"));window.LoadCreatedProject(project);
            if(!profileKey.Equals("all",StringComparison.OrdinalIgnoreCase))
            {
                string key=requested?.Key??window.available.First(p=>BodyKey(p)==bodyKey).Key;var id=project.Records.Single(r=>r.Kind==nameof(Setup)&&r.GeneratedTopology?.ProfileKey==key).Id;
                window.createdRoots.SelectedItem=window.createdRoots.Items.Cast<RootChoice>().Single(r=>r.Id==JsonFiles.Id(id));
            }
            if(!window.preview.SelectGeneratedMotion(MountAssets.Run))throw new InvalidDataException("The selected generated mount has no run clip for capture.");
            window.status.Text="Created isolated mount project · generated Run playback at stored motion-table FPS · Build DAT copies in Studio.";window.SetBusy(false);
            var content=(FrameworkElement)window.Content;window.Content=null;var surface=new Border{Background=window.Background,Child=content,Width=width,Height=height};StudioTheme.ApplyTo(surface);surface.Measure(new Size(width,height));surface.Arrange(new Rect(0,0,width,height));surface.UpdateLayout();window.preview.AdvanceForVerification(1.5);surface.UpdateLayout();var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using(var file=File.Create(outputPng))encoder.Save(file);
        }
        finally{window.preview.Dispose();}
    }
}
