using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DatReaderWriter.DBObjs;
using DBObj=DatReaderWriter.Types.DBObj;
using Animation=DatReaderWriter.DBObjs.Animation;
using Palette=DatReaderWriter.DBObjs.Palette;

namespace ACAssetTool;

/// <summary>Inspector and editor navigation never owns or replaces the permanent scene.</summary>
public sealed class MainWindow:Window
{
    private sealed record CatalogKind(string Key,string Label){public override string ToString()=>Label;}
    private sealed class ProjectUiIndex{public bool RecordWorkspace{get;set;}public string RootId{get;set;}="";public List<string> RootIds{get;set;}=[];public List<ProjectUiRecord> Records{get;set;}=[];}
    private sealed class ProjectUiRecord{public string Id{get;set;}="";public string Kind{get;set;}="";public PaletteEdit? Palette{get;set;}public GeneratedTopologyEdit? GeneratedTopology{get;set;}}
    private static readonly CatalogKind[] CatalogKinds=[new("setup","Setups & models"),new("clothing","Clothing"),new("mesh","Rigid meshes"),new("texture","Texture images"),new("material","Materials"),new("palette","Color palettes"),new("paletteset","Palette sets"),new("animation","Animation clips"),new("motion","Motion tables"),new("skill","Skill table"),new("particle","Particle emitters"),new("fx-script","Effect scripts"),new("fx-table","Effect tables"),new("all","All portal records"),new("all-cell","World / cell records"),new("all-local","Language records"),new("all-highres","High-res records")];
    private readonly TextBox source=new(){Text=Engine.DefaultDats,IsReadOnly=true};
    private readonly TextBox project=new(){IsReadOnly=true};
    private readonly ComboBox kind=new(){ItemsSource=CatalogKinds,DisplayMemberPath="Label",SelectedValuePath="Key",SelectedValue="setup"};
    private readonly TextBox filter=new(){ToolTip="Filter records by hexadecimal ID"};
    private readonly ListBox catalog=new(){SelectionMode=SelectionMode.Extended,FontFamily=new FontFamily("Cascadia Mono, Consolas"),FontSize=12};
    private readonly TextBlock catalogCount=new();
    private readonly TextBox details=TextArea(true),logs=TextArea(true),editor=TextArea(false);
    private readonly ComboBox documents=new(){MinWidth=160,MaxWidth=340};
    private readonly ComboBox buildMode=new(){ItemsSource=new[]{"Clone to unused IDs","Edit existing IDs in DAT copies"},SelectedIndex=0,MinWidth=220};
    private readonly TextBlock editStatus=new(){Margin=new Thickness(5,4,0,4)};
    private readonly TextBlock projectStatus=new(){Text="No project open",TextTrimming=TextTrimming.CharacterEllipsis};
    private readonly TextBlock status=new(){Text="Ready",TextTrimming=TextTrimming.CharacterEllipsis};
    private readonly TextBlock sceneTitle=new(){Text="Scene preview",FontSize=17,FontWeight=FontWeights.SemiBold};
    private readonly TextBlock sceneCaption=new(){Text="Select a setup, clothing or mesh to begin.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,0)};
    private readonly TextBlock sceneOrigin=new(){Text="SOURCE",FontSize=10,FontWeight=FontWeights.Bold,Margin=new Thickness(9,0,0,0),VerticalAlignment=VerticalAlignment.Center};
    private readonly AnimatedParticlePreview renderer=new();
    private readonly TabControl tabs=new();
    private readonly TabItem toolsTab=new(){Header="Tools"},inspectorTab=new(){Header="Inspect"},projectTab=new(){Header="Project"},paletteTab=new(){Header="Palette"},textureTab=new(){Header="Texture"};
    private readonly Image texturePreview=new(){Stretch=Stretch.Uniform};
    private readonly TextBox clipSetup=new(){Width=135,ToolTip="Optional compatible setup ID for an animation clip"};
    private readonly ComboBox paletteChoice=new(){MinWidth=170},palettePage=new(){MinWidth=90};
    private readonly WrapPanel swatches=new();
    private readonly TextBox colorValue=new(){Text="#FFFFFFFF",Width=124,MaxLength=9};
    private readonly TextBlock paletteCaption=new(){Text="Open a palette project to edit indexed colors.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,8)};
    private readonly Expander settings=new(){Header="Source & project settings",IsExpanded=false},advancedEditor=new(){Header="Advanced record editor · JSON",IsExpanded=false};
    private readonly ProgressBar progress=new(){Height=2,IsIndeterminate=true,Visibility=Visibility.Collapsed};
    private readonly Grid workspace=new();
    private readonly ColumnDefinition catalogColumn=new(){Width=new GridLength(210),MinWidth=175,MaxWidth=300},taskColumn=new(){Width=new GridLength(370),MinWidth=300,MaxWidth=580};
    private readonly Border previewHost=new();
    private readonly List<Button> actions=[];
    private readonly DispatcherTimer selectionDelay=new(){Interval=TimeSpan.FromMilliseconds(160)};
    private string[] allIds=[];
    private string activeKind="setup",activeDocument="",loadedText="",loadedFileHash="";
    private bool settingDocument,captureMode,paletteEditable,compact,workspaceDisposed;
    private string? paletteId;
    private string[] paletteColors=[];
    private int paletteIndex,inspectGeneration,previewGeneration;
    private uint? preferredProjectAsset,lastVisualId,currentSetupId;
    private DBObj? lastVisualAsset;
    private IReadOnlyDictionary<uint,DBObj>? projectObjects;
    private IReadOnlyDictionary<uint,DBObj> shownObjects=new Dictionary<uint,DBObj>();
    private HashSet<uint> generatedSetups=[];
    private Dictionary<string,PaletteEdit> cachedProjectPalettes=new(StringComparer.OrdinalIgnoreCase);
    private bool recordWorkspace;
    private uint[] projectRootIds=[];
    private int busyDepth;
    private Func<MessageBoxResult>? unsavedDecision;

    public MainWindow()
    {
        Title=$"AC DAT Studio {Program.StudioVersion}";Width=1440;Height=1000;MinWidth=1120;MinHeight=720;StudioTheme.Apply(this);
        var root=new DockPanel{Margin=new Thickness(12)};Content=root;var header=CreateHeader();DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);var footer=CreateFooter();DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        workspace.ColumnDefinitions.Add(catalogColumn);workspace.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(7)});workspace.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star),MinWidth=430});workspace.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(7)});workspace.ColumnDefinitions.Add(taskColumn);root.Children.Add(workspace);
        workspace.Children.Add(CreateCatalog());var leftSplit=Splitter();Grid.SetColumn(leftSplit,1);workspace.Children.Add(leftSplit);previewHost.Child=CreatePreview();previewHost.Background=StudioTheme.Brush("Panel");previewHost.BorderBrush=StudioTheme.Brush("Border");previewHost.BorderThickness=new Thickness(1);previewHost.CornerRadius=new CornerRadius(10);previewHost.Padding=new Thickness(12);Grid.SetColumn(previewHost,2);workspace.Children.Add(previewHost);var rightSplit=Splitter();Grid.SetColumn(rightSplit,3);workspace.Children.Add(rightSplit);Grid.SetColumn(tabs,4);workspace.Children.Add(tabs);
        toolsTab.Content=CreateGuidedTools();inspectorTab.Content=details;projectTab.Content=CreateEditor();paletteTab.Content=CreatePaletteEditor();textureTab.Content=CreateTexturePanel();foreach(var tab in new[]{toolsTab,inspectorTab,projectTab,paletteTab,textureTab})tabs.Items.Add(tab);
        filter.TextChanged+=(_,_)=>ApplyFilter();catalog.SelectionChanged+=(_,_)=>{if(captureMode||workspaceDisposed)return;inspectGeneration++;selectionDelay.Stop();selectionDelay.Start();};selectionDelay.Tick+=async(_,_)=>{selectionDelay.Stop();await ShowSelection();};
        editor.TextChanged+=(_,_)=>{if(!settingDocument)UpdateDirty();};documents.SelectionChanged+=async(_,_)=>{if(!settingDocument&&documents.SelectedItem is string name)await Safe(()=>ChangeDocument(name));};paletteChoice.SelectionChanged+=(_,_)=>{if(paletteChoice.SelectedItem is string id)ShowProjectPalette(id);};palettePage.SelectionChanged+=(_,_)=>DrawPalettePage();SizeChanged+=(_,_)=>ApplyResponsiveColumns(ActualWidth);
        Closing+=(_,e)=>{try{if(!SaveBeforeSwitch())e.Cancel=true;}catch(Exception ex){e.Cancel=true;MessageBox.Show(this,ex.Message,"Cannot save project",MessageBoxButton.OK,MessageBoxImage.Error);}};Closed+=(_,_)=>DisposeWorkspace();Loaded+=async(_,_)=>{if(captureMode)return;try{await LoadCatalog();if(catalog.Items.Count>0)catalog.SelectedIndex=0;}catch(Exception e){settings.IsExpanded=true;Log(e.GetBaseException().Message);}};
        PreviewKeyDown+=async(_,e)=>{if(Keyboard.Modifiers!=ModifierKeys.Control)return;if(e.Key==Key.F){e.Handled=true;filter.Focus();filter.SelectAll();}else if(e.Key==Key.O){e.Handled=true;await Safe(PickProject);}else if(e.Key==Key.S){e.Handled=true;await Safe(SaveEditor);}};filter.ToolTip="Find a record ID · Ctrl+F";
        details.Text="Select a record to inspect its fields. The scene stays visible while you work in Tools, Project, Palette or Texture.\n\nExport selected records to create a project. Build always writes separate DAT copies.";Log("Ready · Source DATs are read-only.");
    }
    private FrameworkElement CreateHeader()
    {
        var panel=new StackPanel{Margin=new Thickness(0,0,0,10)};var top=new DockPanel{LastChildFill=true,Margin=new Thickness(1,0,1,8)};panel.Children.Add(top);var bar=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};DockPanel.SetDock(bar,Dock.Right);top.Children.Add(bar);bar.Children.Add(Button("Open project",PickProject));bar.Children.Add(Button("Export selected",ExportSelected));var build=Button("Build DAT copies",Build);build.Background=StudioTheme.Brush("Accent");build.Foreground=StudioTheme.Brush("AccentText");build.FontWeight=FontWeights.SemiBold;bar.Children.Add(build);var identity=new StackPanel();top.Children.Add(identity);identity.Children.Add(new TextBlock{Text="AC DAT STUDIO",FontSize=23,FontWeight=FontWeights.Bold});projectStatus.Foreground=StudioTheme.Brush("Muted");projectStatus.Margin=new Thickness(0,3,0,0);identity.Children.Add(projectStatus);
        var paths=new StackPanel{Margin=new Thickness(8,7,8,8)};paths.Children.Add(PathRow("Source DATs · read only",source,Button("Browse",PickSource)));paths.Children.Add(PathRow("Project",project,Button("Open",PickProject)));var mode=new WrapPanel();mode.Children.Add(new TextBlock{Text="Build mode",Width=155,VerticalAlignment=VerticalAlignment.Center});mode.Children.Add(buildMode);mode.Children.Add(Button("Project files",OpenProject));mode.Children.Add(Button("Texture map",ViewTextureMap));paths.Children.Add(mode);settings.Content=paths;panel.Children.Add(settings);panel.Children.Add(progress);return panel;
    }
    private FrameworkElement CreateFooter()
    {
        var panel=new StackPanel{Margin=new Thickness(0,8,0,0)};var row=new DockPanel();var label=new TextBlock{Text="SOURCE DATs PROTECTED",FontSize=10,FontWeight=FontWeights.SemiBold,Foreground=StudioTheme.Brush("Accent"),Margin=new Thickness(15,0,0,0),VerticalAlignment=VerticalAlignment.Center};DockPanel.SetDock(label,Dock.Right);row.Children.Add(label);status.Foreground=StudioTheme.Brush("Muted");row.Children.Add(status);panel.Children.Add(row);logs.Height=125;logs.FontSize=11;panel.Children.Add(new Expander{Header="Activity log",Content=logs,IsExpanded=false,Margin=new Thickness(0,5,0,0)});return panel;
    }
    private FrameworkElement CreateCatalog()
    {
        var panel=new DockPanel{Margin=new Thickness(0,0,3,0)};var top=new StackPanel{Margin=new Thickness(0,0,0,8)};DockPanel.SetDock(top,Dock.Top);panel.Children.Add(top);top.Children.Add(new TextBlock{Text="ASSET LIBRARY",FontSize=11,FontWeight=FontWeights.Bold,Foreground=StudioTheme.Brush("Muted"),Margin=new Thickness(2,1,0,8)});kind.Margin=new Thickness(0,0,0,7);top.Children.Add(kind);var search=new Grid();search.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});search.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});search.Children.Add(filter);var reload=Button("↻",LoadCatalog);reload.ToolTip="Reload this catalog";Grid.SetColumn(reload,1);search.Children.Add(reload);top.Children.Add(search);catalogCount.Foreground=StudioTheme.Brush("Muted");catalogCount.FontSize=11;catalogCount.Margin=new Thickness(2,6,0,0);top.Children.Add(catalogCount);var hint=new TextBlock{Text="Ctrl / Shift selects multiple records",TextWrapping=TextWrapping.Wrap,FontSize=10,Foreground=StudioTheme.Brush("Muted"),Margin=new Thickness(2,7,0,0)};DockPanel.SetDock(hint,Dock.Bottom);panel.Children.Add(hint);panel.Children.Add(catalog);VirtualizingPanel.SetIsVirtualizing(catalog,true);VirtualizingPanel.SetVirtualizationMode(catalog,VirtualizationMode.Recycling);ScrollViewer.SetCanContentScroll(catalog,true);kind.SelectionChanged+=async(_,_)=>{if(!captureMode&&IsLoaded)await Safe(LoadCatalog);};return panel;
    }
    private FrameworkElement CreatePreview()
    {
        var panel=new DockPanel();var heading=new DockPanel{Margin=new Thickness(1,0,0,8)};DockPanel.SetDock(heading,Dock.Top);panel.Children.Add(heading);var refresh=Button("Preview saved project",PreviewProject);refresh.ToolTip="Refresh project files; unsaved JSON stays in the editor";DockPanel.SetDock(refresh,Dock.Right);heading.Children.Add(refresh);var paint=Button("Paint item",OpenItemPainter);paint.ToolTip="Paint the selected setup or rigid mesh in 3D";DockPanel.SetDock(paint,Dock.Right);heading.Children.Add(paint);var title=new StackPanel{Orientation=Orientation.Horizontal};title.Children.Add(sceneTitle);sceneOrigin.Foreground=StudioTheme.Brush("Accent");title.Children.Add(sceneOrigin);heading.Children.Add(title);sceneCaption.Foreground=StudioTheme.Brush("Muted");sceneCaption.FontSize=11;sceneCaption.Margin=new Thickness(2,0,2,8);DockPanel.SetDock(sceneCaption,Dock.Top);panel.Children.Add(sceneCaption);panel.Children.Add(renderer);return panel;
    }
    private FrameworkElement CreateEditor()
    {
        var panel=new DockPanel{Margin=new Thickness(8)};var summary=new StackPanel();DockPanel.SetDock(summary,Dock.Top);panel.Children.Add(summary);summary.Children.Add(Heading("Project workspace"));summary.Children.Add(Help("Guided tools stage changes in this project. Save edits, preview the result, then build a separate DAT set."));var row=new WrapPanel{Margin=new Thickness(0,7,0,6)};row.Children.Add(Button("Open folder",OpenProject));row.Children.Add(Button("Refresh scene",PreviewProject));summary.Children.Add(row);editStatus.Foreground=StudioTheme.Brush("Accent");summary.Children.Add(editStatus);var editPanel=new DockPanel();var toolbar=new StackPanel();documents.Margin=new Thickness(0,7,0,7);toolbar.Children.Add(documents);var buttons=new WrapPanel();buttons.Children.Add(Button("Reload",ReloadEditor));buttons.Children.Add(Button("Validate",ValidateEditor));buttons.Children.Add(Button("Save",SaveEditor));toolbar.Children.Add(buttons);DockPanel.SetDock(toolbar,Dock.Top);editPanel.Children.Add(toolbar);editPanel.Children.Add(editor);advancedEditor.Content=editPanel;advancedEditor.VerticalAlignment=VerticalAlignment.Stretch;panel.Children.Add(advancedEditor);return panel;
    }
    private FrameworkElement CreatePaletteEditor()
    {
        var panel=new DockPanel{Margin=new Thickness(8)};var bar=new StackPanel();bar.Children.Add(Heading("Indexed colors"));bar.Children.Add(paletteChoice);var row=new WrapPanel{Margin=new Thickness(0,8,0,5)};row.Children.Add(palettePage);row.Children.Add(colorValue);bar.Children.Add(row);bar.Children.Add(Button("Apply color to preview",ApplyPaletteColor));bar.Children.Add(Button("Save project colors",SaveEditor));bar.Children.Add(paletteCaption);DockPanel.SetDock(bar,Dock.Top);panel.Children.Add(bar);panel.Children.Add(new ScrollViewer{Content=swatches,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});return panel;
    }
    private FrameworkElement CreateTexturePanel(){var p=new DockPanel{Margin=new Thickness(8)};var hint=Help("Selected source image. Export its asset graph to edit PNGs and linked material variants.");DockPanel.SetDock(hint,Dock.Top);p.Children.Add(hint);p.Children.Add(new ScrollViewer{Content=texturePreview,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});return p;}
    private FrameworkElement CreateGuidedTools()
    {
        var p=new StackPanel{Margin=new Thickness(9)};p.Children.Add(Heading("Create & customize"));p.Children.Add(Help("Choose a source template in the library, then use a guide. Your scene stays in view."));Card("Content Patcher","Choose items with previews, review their IDs and build a shareable DAT pack.",("Browse content",OpenContentPatcher));Card("Import a model","Replace one rigid setup part with a Wavefront OBJ and its PNG textures.",("OBJ → setup",()=>OpenGuided("obj")));Card("Armor Builder","Fit an OBJ or Meshy ZIP to one native body, assign rigid pieces and check movement.",("Build armor",OpenArmorBuilder),("Place armor",OpenArmorPlacement));Card("Item Painter","Paint the selected setup or rigid mesh in 3D and save editable layers.",("Paint item",OpenItemPainter));Card("Attach an accessory","Add an OBJ, existing AC mesh or setup part. It follows the selected body part.",("Attach accessory",()=>OpenGuided("attach")));Card("Collision fitting","See native collision over the model. Fit spheres, cylinders or capsules, or resize a rigid model to an existing shape.",("Match model & collision",OpenCollisionEditor));Card("Retexture clothing","Preview PNG changes, body variants and dye-compatible colors.",("Clothing textures",()=>OpenGuided("clothing")));Card("Native palette adapter","Assign PNG regions to Amuli coat color bands and preview Pal / Shade choices.",("Adapt texture to palettes",OpenPaletteAdapter));Card("Particle effects","Tune emitters live or attach default-script FX to a setup.",("Edit emitter",OpenParticleEditor),("Attach FX",OpenParticleAttachment),("Scene window",OpenParticleScene));Card("Mounted rider assets","Import sampled Gromnie Grand Prix rider poses and native mounts into a separate project.",("Import mount profiles",OpenMountImport),("Mount colors",OpenMountLooks));Card("Zefir flight","Prepare flight motions and a separate supported client copy for the matching experimental ACE server.",("Prepare flight",OpenMountFlight));Card("Keyframe animation","Pose rigid parts on a timeline, save your keys, and bake a native animation.",("Open keyframe editor",OpenKeyframes));Card("Riding skill","Add Riding to the actual DAT skill table. Set its attribute divisor and training costs.",("Configure Riding",OpenRidingSkill));var binding=new StackPanel();binding.Children.Add(Help("Animation clips need a setup with the same rigid-part count. The current setup is used automatically."));var row=new WrapPanel();row.Children.Add(clipSetup);row.Children.Add(Button("Bind setup",BindSetup));binding.Children.Add(row);p.Children.Add(new Expander{Header="Animation binding",Content=binding,IsExpanded=false,Margin=new Thickness(0,8,0,0)});p.Children.Add(new Expander{Header="Capabilities & preview limits",Content=Help("Meshes, textures, palettes, clothing, rigs, clips and structured record edits are available. Rigs retain compatible part counts. The scene approximates stored animation and particles; collision responses, non-particle hooks and exact rendering need client testing."),Margin=new Thickness(0,7,0,0)});return new ScrollViewer{Content=p,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        void Card(string title,string text,params (string Label,Func<Task> Run)[] commands){var card=new StackPanel();card.Children.Add(new TextBlock{Text=title,FontSize=14,FontWeight=FontWeights.SemiBold});card.Children.Add(Help(text));var buttons=new WrapPanel{Margin=new Thickness(0,6,0,0)};foreach(var c in commands)buttons.Children.Add(Button(c.Label,c.Run));card.Children.Add(buttons);p.Children.Add(new Border{Child=card,Padding=new Thickness(11),Margin=new Thickness(0,9,0,0),Background=StudioTheme.Brush("PanelRaised"),BorderBrush=StudioTheme.Brush("Border"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(8)});}
    }
    private static TextBlock Heading(string text)=>new(){Text=text,FontSize=17,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,8)};
    private static TextBlock Help(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Foreground=StudioTheme.Brush("Muted"),FontSize=12,Margin=new Thickness(0,5,0,0)};
    private static TextBox TextArea(bool readOnly)=>new(){IsReadOnly=readOnly,AcceptsReturn=true,AcceptsTab=!readOnly,TextWrapping=TextWrapping.NoWrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,FontFamily=new FontFamily("Cascadia Mono, Consolas"),FontSize=11,Padding=new Thickness(8)};
    private static GridSplitter Splitter()=>new(){Width=5,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Stretch,Background=StudioTheme.Brush("Border"),ResizeDirection=GridResizeDirection.Columns};
    private static FrameworkElement PathRow(string label,FrameworkElement field,Button button){var p=new Grid{Margin=new Thickness(0,0,0,6)};p.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(155)});p.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});p.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});p.Children.Add(new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center});Grid.SetColumn(field,1);p.Children.Add(field);Grid.SetColumn(button,2);p.Children.Add(button);return p;}
    private Button Button(string text,Func<Task> action){var b=new Button{Content=text,Margin=new Thickness(3,2,0,2),Padding=new Thickness(10,6,10,6)};actions.Add(b);b.Click+=async(_,_)=>await Safe(action);return b;}
    private async Task Safe(Func<Task> action){try{await action();}catch(Exception e){Log(e.GetBaseException().Message);MessageBox.Show(this,e.GetBaseException().Message,"AC DAT Studio",MessageBoxButton.OK,MessageBoxImage.Error);}}
    private void Log(string message)=>Dispatcher.Invoke(()=>{logs.AppendText(message+System.Environment.NewLine);logs.ScrollToEnd();status.Text=message;});
    private void ApplyResponsiveColumns(double width){bool next=width<1360;if(next==compact)return;compact=next;catalogColumn.Width=new GridLength(next?190:210);taskColumn.Width=new GridLength(next?330:370);}
    private async Task Busy(Action action)
    {
        busyDepth++;foreach(var b in actions)b.IsEnabled=false;catalog.IsEnabled=false;progress.Visibility=Visibility.Visible;
        try{await Task.Run(action);}finally{busyDepth--;if(busyDepth==0){foreach(var b in actions)b.IsEnabled=true;catalog.IsEnabled=true;progress.Visibility=Visibility.Collapsed;}}
    }
    private string? Folder(string title){var d=new Microsoft.Win32.OpenFolderDialog{Title=title};return d.ShowDialog(this)==true?d.FolderName:null;}
    private void SelectKind(string key){bool prior=captureMode;captureMode=true;kind.SelectedValue=key;captureMode=prior;}
    private async Task PickSource(){var path=Folder("Select the folder containing all four source DATs");if(path==null)return;await Busy(()=>{using var e=new Engine(path);});source.Text=path;projectObjects=null;currentSetupId=null;await LoadCatalog();if(catalog.Items.Count>0)catalog.SelectedIndex=0;}
    private async Task PickProject(){var path=Folder("Open an exported project folder");if(path==null||!SaveBeforeSwitch())return;project.Text=path;await LoadProjectDocuments();}
    private async Task LoadCatalog()
    {
        var path=source.Text;activeKind=(kind.SelectedItem as CatalogKind)?.Key??"setup";var selected=activeKind;string[] ids=[];await Busy(()=>{using var e=new Engine(path);ids=e.List(selected).Order().Select(JsonFiles.Hex).ToArray();});if(workspaceDisposed||activeKind!=selected)return;inspectGeneration++;allIds=ids;ApplyFilter();Log($"Loaded {ids.Length:N0} {(kind.SelectedItem as CatalogKind)?.Label.ToLowerInvariant()}.");
    }
    private void ApplyFilter(){var query=filter.Text.Trim();var matches=allIds.Where(s=>s.Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray();catalog.ItemsSource=matches;catalogCount.Text=$"{matches.Length:N0} / {allIds.Length:N0} records";}
    private async Task ShowSelection()
    {
        if(catalog.SelectedItem is not string id)return;int generation=inspectGeneration;var path=source.Text;var database=Engine.CatalogDatabase(activeKind);
        try
        {
            string text="";DBObj? obj=null;BitmapSource? image=null;
            await Task.Run(()=>{using var e=new Engine(path);var physical=database=="client_portal.dat"&&!e.Dats.Portal.Tree.HasFile(JsonFiles.Id(id))&&e.Dats.HighRes.Tree.HasFile(JsonFiles.Id(id))?"client_highres.dat":database;text=e.Inspect(physical,JsonFiles.Id(id));if(database is "client_portal.dat" or "client_highres.dat")try{obj=e.Read(JsonFiles.Id(id));}catch(NotSupportedException){ }if(obj is RenderSurface rt)image=StudioPreview.TextureBitmap(e,rt);});
            if(workspaceDisposed||generation!=inspectGeneration||catalog.SelectedItem as string!=id)return;using var engine=new Engine(path);ApplyInspection(engine,obj,id,text,image);
        }
        catch(Exception ex){if(generation!=inspectGeneration)return;Log(ex.GetBaseException().Message);details.Text=$"Record {id}\n\n{ex.GetBaseException().Message}";}
    }
    private static bool Visual(DBObj? obj)=>obj is Setup or GfxObj or ClothingTable or Animation or ParticleEmitter;
    private void ApplyInspection(Engine engine,DBObj? obj,string id,string text,BitmapSource? image)
    {
        details.Text=text;texturePreview.Source=image;
        if(Visual(obj))
        {
            uint? bind=currentSetupId;if(obj is Animation&&!string.IsNullOrWhiteSpace(clipSetup.Text))bind=JsonFiles.Id(clipSetup.Text);
            var context=obj is ParticleEmitter&&currentSetupId.HasValue?shownObjects:new Dictionary<uint,DBObj>();SetScene(engine,obj!,context,context.Count>0?"PROJECT + SOURCE FX":"SOURCE",bind);
        }
        if(obj is Palette p){paletteId=null;paletteChoice.SelectedIndex=-1;DrawPalette(p.Colors.Select(c=>$"#{c.Alpha:X2}{c.Red:X2}{c.Green:X2}{c.Blue:X2}").ToArray(),false);paletteCaption.Text=$"Source palette {id} · {p.Colors.Count} indexed colors. Export to edit.";}
        status.Text=$"Selected {id} · {(Visual(obj)?"Scene updated":"Inspector updated · scene retained")}";
    }
    private void SetScene(Engine engine,DBObj asset,IReadOnlyDictionary<uint,DBObj> staged,string origin,uint? binding=null)
    {
        renderer.ConfigureAsset(engine,staged,asset,binding);if(!renderer.HasVisualAsset)return;if(renderer.DisplayedSetupId is uint root&&generatedSetups.Contains(root))renderer.UseGeneratedMotionPlayback();lastVisualId=asset.Id;lastVisualAsset=asset;shownObjects=staged;currentSetupId=renderer.DisplayedSetupId;if(currentSetupId.HasValue)clipSetup.Text=JsonFiles.Hex(currentSetupId.Value);sceneOrigin.Text=origin;
        sceneTitle.Text=asset switch{Setup=>"Setup",ClothingTable=>"Clothing",GfxObj=>"Rigid mesh",Animation=>"Animation",ParticleEmitter=>"Particle scene",_=>"Scene preview"};sceneCaption.Text=$"{asset.Id:X8}"+(currentSetupId.HasValue&&currentSetupId!=asset.Id?$" · Setup {currentSetupId:X8}":"")+(origin=="SOURCE"?" · Read-only source DATs":" · Editable project preview");renderer.SetPlaying(true);
    }
    private async Task PreviewProject()
    {
        var manifest=Path.Combine(project.Text,"project.json");if(!File.Exists(manifest))throw new FileNotFoundException("Open or export a project first.");await RefreshProjectPreview();RefreshPaletteChoices();if(recordWorkspace){Log("Record workspace ready · previous 3D scene retained.");return;}Log(editor.Text==loadedText?"Saved project preview refreshed.":"Saved project preview refreshed. Unsaved document edits stay in the editor.");
    }
    private async Task RefreshProjectPreview()
    {
        if(string.IsNullOrWhiteSpace(project.Text)||!File.Exists(Path.Combine(project.Text,"project.json")))return;int generation=++previewGeneration;var folder=project.Text;var path=source.Text;IReadOnlyDictionary<uint,DBObj>? objects=null;var metadata=(RecordWorkspace:false,Generated:new HashSet<uint>(),Palettes:new Dictionary<string,PaletteEdit>(),Roots:Array.Empty<uint>());
        await Busy(()=>{metadata=ReadProjectMetadata(Path.Combine(folder,"project.json"));if(!metadata.RecordWorkspace){using var e=new Engine(path);objects=e.PreviewObjects(folder);}});if(workspaceDisposed||generation!=previewGeneration||project.Text!=folder)return;generatedSetups=metadata.Generated;cachedProjectPalettes=metadata.Palettes;recordWorkspace=metadata.RecordWorkspace;projectRootIds=metadata.Roots;projectObjects=objects;
        if(recordWorkspace){sceneOrigin.Text="SCENE RETAINED";sceneCaption.Text=renderer.HasVisualAsset?$"{lastVisualId:X8} · Structured record workspace open; previous asset scene retained.":"Structured record workspace · choose a source model to preview alongside the documents.";Log("Structured record documents ready · previous 3D scene retained.");return;}
        var declaredRoot=projectRootIds.Select(id=>objects!.GetValueOrDefault(id)).FirstOrDefault(Visual);var asset=preferredProjectAsset.HasValue&&objects!.TryGetValue(preferredProjectAsset.Value,out var preferred)&&Visual(preferred)?preferred:lastVisualId.HasValue&&projectRootIds.Contains(lastVisualId.Value)&&objects!.TryGetValue(lastVisualId.Value,out var existingRoot)&&Visual(existingRoot)?existingRoot:declaredRoot??(lastVisualId.HasValue&&objects!.TryGetValue(lastVisualId.Value,out var previous)&&Visual(previous)?previous:null)??objects!.Values.FirstOrDefault(o=>o is Setup)??objects.Values.FirstOrDefault(o=>o is ClothingTable)??objects.Values.FirstOrDefault(Visual)??lastVisualAsset;if(asset==null)return;using var engine=new Engine(path);SetScene(engine,asset,objects!,"PROJECT",currentSetupId);
    }
    private async Task BindSetup(){if(string.IsNullOrWhiteSpace(clipSetup.Text))throw new InvalidDataException("Choose a compatible setup ID.");currentSetupId=JsonFiles.Id(clipSetup.Text);await ShowSelection();}
    private async Task OpenMountLooks()
    {
        if(generatedSetups.Count==0||!File.Exists(Path.Combine(project.Text,"project.json")))
        {
            await OpenMountImport();if(generatedSetups.Count==0)return;
        }
        else if(!SaveBeforeSwitch())return;
        var guide=new MountLooksWindow(source.Text,project.Text){Owner=this};guide.ShowDialog();
        preferredProjectAsset=guide.SelectedSetupId;await LoadProjectDocuments();
        Log("Mount looks loaded into the project preview. Build DAT copies to use the staged colors in game.");
    }
    private Task OpenKeyframes()
    {
        if (currentSetupId.HasValue && shownObjects.ContainsKey(currentSetupId.Value)
            || lastVisualAsset is Animation && shownObjects.ContainsKey(lastVisualAsset.Id))
            throw new InvalidOperationException("Choose a setup or animation in the source library before opening the keyframe editor. For assets from a project, build DAT copies and open those copies as the source.");
        renderer.Pause();
        try
        {
            uint? clip = lastVisualAsset is Animation && currentSetupId.HasValue ? lastVisualAsset.Id : null;
            new KeyframeWindow(source.Text, currentSetupId, clip) { Owner = this }.ShowDialog();
        }
        finally { renderer.SetPlaying(true); }
        return Task.CompletedTask;
    }
    private Task OpenContentPatcher()
    {
        new ContentPatcherWindow(source.Text){Owner=this}.ShowDialog();return Task.CompletedTask;
    }
    private async Task OpenArmorBuilder()
    {
        if(!SaveBeforeSwitch())return;
        renderer.Pause();
        var builder=new ArmorBuilderWindow(source.Text,preferredSetup:currentSetupId){Owner=this};builder.ShowDialog();
        if(!string.IsNullOrWhiteSpace(builder.ProjectFolder)&&File.Exists(Path.Combine(builder.ProjectFolder,"project.json"))){project.Text=builder.ProjectFolder;await LoadProjectDocuments();Log("Armor project opened. Review the selected body and build separate DAT copies.");}
    }
    private Task OpenArmorPlacement()
    {
        if (!SaveBeforeSwitch()) return Task.CompletedTask;
        uint? clothingId = activeKind == "clothing" && catalog.SelectedItem is string selected
            ? JsonFiles.Id(selected) : (lastVisualAsset as ClothingTable)?.Id;
        string? file = string.IsNullOrWhiteSpace(project.Text) ? null : Path.Combine(project.Text, "armor-placement.json");
        if (!File.Exists(file) || clothingId.HasValue && ArmorPlacementConfig.Load(file!).ClothingTableId != clothingId)
            file = null;
        renderer.Pause();
        try
        {
            new ArmorPlacementWindow(source.Text, file, clothingId) { Owner = this }.ShowDialog();
        }
        finally { renderer.SetPlaying(true); }
        return Task.CompletedTask;
    }

    private int itemPainterUndoLevels = 30;

    private async Task OpenItemPainter()
    {
        if (!SaveBeforeSwitch()) return;
        uint? selected = catalog.SelectedItem is string id ? JsonFiles.Id(id) : null;
        bool projectScene = sceneOrigin.Text == "PROJECT" && lastVisualAsset is Setup or GfxObj;
        bool pendingSourceSelection = !projectScene && selected.HasValue && selected != lastVisualId && selected.Value >> 24 is 1 or 2;
        uint? displayed = lastVisualAsset is Setup or GfxObj ? lastVisualAsset.Id : null;
        uint? target = pendingSourceSelection ? selected : displayed ?? selected;
        if (!target.HasValue || target.Value >> 24 is not (1 or 2))
        {
            SelectKind("setup");
            await LoadCatalog();
            tabs.SelectedItem = inspectorTab;
            details.Text = "Select the item's Setup ID under Setups & models, or its GfxObj under Rigid meshes. Then choose Paint item.";
            return;
        }

        uint assetId = target.Value;
        string path = source.Text;
        bool useProject = projectScene && projectObjects?.ContainsKey(assetId) == true;
        string? existingFolder = useProject ? project.Text : null;
        string? destinationParent = useProject ? null : Folder("Choose a parent folder for the new item-paint project");
        if (!useProject && destinationParent == null) return;

        bool wasPlaying = renderer.IsPlaying;
        renderer.Pause();
        try
        {
            uint? animation = renderer.DisplayedAssetId == assetId ? renderer.SelectedAnimationId : null;
            int frame = renderer.DisplayedAssetId == assetId ? renderer.CurrentAnimationFrame : 0;
            string? destination = existingFolder;
            string? openedHash = existingFolder == null ? null : Engine.Hash(Path.Combine(existingFolder, "project.json"));
            using var engine = new Engine(path, Log);
            var staged = existingFolder == null ? null : engine.PreviewObjects(existingFolder);
            var model = new ItemPainterModel(engine, assetId, animation, frame, existingFolder, staged);
            var painter = new ArmorPainterWindow(engine, model.Document, model.Preview, new HashSet<int> { 0 }, itemPainterUndoLevels,
                itemName: model.Name, itemTextureBasis: model.Basis, paintableMaterials: model.PaintableMaterials,
                applyEdits: edits =>
                {
                    if (edits.Count == 0) return;
                    string folder = existingFolder ?? Path.Combine(destinationParent!, $"AC-Item-Paint-{assetId:X8}-{DateTime.Now:yyyyMMdd-HHmmssfff}");
                    if (existingFolder == null) engine.Export(assetId, folder);
                    string before = openedHash ?? Engine.Hash(Path.Combine(folder, "project.json"));
                    GuidedAssets.StageItemPaint(path, folder, model, edits, before);
                    destination = folder;
                }) { Owner = this };
            bool applied = painter.ShowDialog() == true;
            itemPainterUndoLevels = painter.UndoLevels;
            if (!applied || painter.Edits.Count == 0 || destination == null) return;
            project.Text = destination;
            preferredProjectAsset = assetId;
            if (!useProject) buildMode.SelectedIndex = 0;
            await LoadProjectDocuments();
            Log($"Saved the painted textures and editable layers for {assetId:X8} in {destination}.");
        }
        finally { renderer.SetPlaying(wasPlaying); }
    }
    private async Task OpenPaletteAdapter()
    {
        if(!SaveBeforeSwitch())return;
        renderer.Pause();
        try
        {
            uint? imageId=catalog.SelectedItem is string chosen&&JsonFiles.Id(chosen)>>24==6?JsonFiles.Id(chosen):null;
            var guide=new PaletteAdapterWindow(source.Text,imageId:imageId){Owner=this};guide.ShowDialog();
            if(guide.ProjectFolder==null)return;
            project.Text=guide.ProjectFolder;var definition=JsonFiles.Read<AssetProject>(Path.Combine(project.Text,"project.json"));
            buildMode.SelectedIndex=definition.RecordWorkspace?1:0;
            await LoadProjectDocuments();tabs.SelectedItem=projectTab;
            Log("Palette adaptation exported to an isolated project. Review it, then build separate DAT copies.");
        }
        finally{renderer.SetPlaying(true);}
    }
    private async Task OpenRidingSkill()
    {
        if(!SaveBeforeSwitch())return;
        var guide=new RidingSkillWindow(source.Text,File.Exists(Path.Combine(project.Text,"project.json"))?project.Text:null){Owner=this};
        if(guide.ShowDialog()!=true||guide.ProjectFolder==null)return;
        project.Text=guide.ProjectFolder;var definition=JsonFiles.Read<AssetProject>(Path.Combine(project.Text,"project.json"));
        buildMode.SelectedIndex=definition.RecordWorkspace?1:0;
        await LoadProjectDocuments();tabs.SelectedItem=projectTab;Log("Riding staged in the project. Build DAT copies to write the actual skill table.");
    }
    private async Task OpenMountFlight()
    {
        if(!SaveBeforeSwitch())return;
        var guide=new MountFlightWindow(source.Text,File.Exists(Path.Combine(project.Text,"project.json"))?project.Text:null){Owner=this};
        if(guide.ShowDialog()!=true||guide.ProjectFolder==null)return;
        project.Text=guide.ProjectFolder;await LoadProjectDocuments();tabs.SelectedItem=projectTab;
        Log("Zefir flight motions are staged. Build DAT copies and use the matching flight client and ACE server.");
    }
    private async Task OpenMountImport()
    {
        if(!SaveBeforeSwitch())return;renderer.Pause();var guide=new MountImportWindow(source.Text,project.Text){Owner=this};
        try{if(guide.ShowDialog()!=true||guide.ProjectFolder==null)return;project.Text=guide.ProjectFolder;preferredProjectAsset=guide.SelectedSetupId;buildMode.SelectedIndex=0;await LoadProjectDocuments();tabs.SelectedItem=projectTab;Log("New mount project loaded. Review its baked animations, then Build DAT copies.");}
        finally{renderer.SetPlaying(true);}
    }
    private async Task OpenGuided(string mode)
    {
        if(editor.Text!=loadedText)SaveCurrentDocument();renderer.Pause();uint? selected=catalog.SelectedItem is string id?JsonFiles.Id(id):null;var guide=new GuidedAssetWindow(source.Text,project.Text,selected,mode){Owner=this};guide.ShowDialog();if(!string.IsNullOrWhiteSpace(guide.ProjectFolder)&&File.Exists(Path.Combine(guide.ProjectFolder,"project.json"))){project.Text=guide.ProjectFolder;preferredProjectAsset=guide.SelectedAssetId;await LoadProjectDocuments();Log("Guided changes loaded into the permanent project preview.");}
    }
    private async Task OpenParticleEditor()
    {
        if(editor.Text!=loadedText)SaveCurrentDocument();renderer.Pause();bool ready=File.Exists(Path.Combine(project.Text,"project.json"))&&JsonFiles.Read<AssetProject>(Path.Combine(project.Text,"project.json")).Records.Any(r=>JsonFiles.Id(r.Id)>>24==0x32);
        if(!ready){uint? selected=catalog.SelectedItem is string id?JsonFiles.Id(id):null;if(selected==null||selected.Value>>24!=0x32){SelectKind("particle");await LoadCatalog();tabs.SelectedItem=inspectorTab;details.Text="Select an emitter in the library, then choose Edit emitter. Studio creates an editable project for you.";return;}var parent=Folder("Choose a parent folder for the NEW particle project");if(parent==null)return;var target=Path.Combine(parent,"AC-FX-"+DateTime.Now.ToString("yyyyMMdd-HHmmss"));var path=source.Text;await Busy(()=>{using var e=new Engine(path);e.Export(selected.Value,target);});project.Text=target;await LoadProjectDocuments();}
        new ParticleEditorWindow(source.Text,project.Text,setupId:currentSetupId,emitterId:catalog.SelectedItem is string chosen&&JsonFiles.Id(chosen)>>24==0x32?JsonFiles.Id(chosen):null){Owner=this}.ShowDialog();await LoadProjectDocuments();Log("Emitter settings refreshed in the project preview.");
    }
    private async Task OpenCollisionEditor()
    {
        if(!SaveBeforeSwitch())return;
        renderer.Pause();
        try
        {
            var manifest=Path.Combine(project.Text,"project.json");
            var existing=File.Exists(manifest)?JsonFiles.Read<AssetProject>(manifest):null;
            bool ready=existing!=null&&!existing.RecordWorkspace&&existing.Records.Any(r=>r.Kind==nameof(Setup)&&r.Setup!=null);
            uint? selected=catalog.SelectedItem is string chosen&&JsonFiles.Id(chosen)>>24==2?JsonFiles.Id(chosen):currentSetupId;
            if(!ready)
            {
                if(!selected.HasValue){SelectKind("setup");await LoadCatalog();tabs.SelectedItem=inspectorTab;details.Text="Select a setup, then open Collision fitting. Studio will create its editable project.";return;}
                var parent=Folder("Choose a parent folder for the NEW collision project");if(parent==null)return;
                var target=Path.Combine(parent,"AC-Collision-"+DateTime.Now.ToString("yyyyMMdd-HHmmss"));var path=source.Text;
                await Busy(()=>{using var engine=new Engine(path);engine.Export(selected.Value,target);});project.Text=target;await LoadProjectDocuments();
            }
            var guide=new CollisionWindow(source.Text,project.Text,selected){Owner=this};guide.ShowDialog();
            project.Text=guide.ProjectFolder;preferredProjectAsset=guide.SelectedSetupId;await LoadProjectDocuments();
            Log("Collision and model changes loaded into the project preview.");
        }
        finally{renderer.SetPlaying(true);}
    }
    private async Task OpenParticleAttachment()
    {
        if(editor.Text!=loadedText)SaveCurrentDocument();renderer.Pause();var manifest=Path.Combine(project.Text,"project.json");var current=File.Exists(manifest)?JsonFiles.Read<AssetProject>(manifest):null;bool ready=current!=null&&!current.RecordWorkspace&&current.Records.Any(r=>r.Kind==nameof(Setup)&&r.Setup!=null);uint? selected=catalog.SelectedItem is string id?JsonFiles.Id(id):null;
        if(!ready){if(!selected.HasValue||selected.Value>>24!=2){SelectKind("setup");await LoadCatalog();tabs.SelectedItem=inspectorTab;details.Text="Select the target setup, then choose Attach FX. Studio creates its editable asset project for you.";return;}var parent=Folder("Choose a parent folder for the NEW setup FX project");if(parent==null)return;var target=Path.Combine(parent,"AC-Setup-FX-"+DateTime.Now.ToString("yyyyMMdd-HHmmss"));var path=source.Text;await Busy(()=>{using var e=new Engine(path);e.Export(selected.Value,target);});project.Text=target;await LoadProjectDocuments();}
        var guide=new ParticleAttachmentWindow(source.Text,project.Text,selected){Owner=this};guide.ShowDialog();preferredProjectAsset=guide.SelectedSetupId;await LoadProjectDocuments();Log("Setup particle bindings refreshed in the project preview.");
    }
    private Task OpenParticleScene()
    {
        if(editor.Text!=loadedText)SaveCurrentDocument();renderer.Pause();uint? id=catalog.SelectedItem is string selected?JsonFiles.Id(selected):null;string? folder=File.Exists(Path.Combine(project.Text,"project.json"))?project.Text:null;uint? setup=id.HasValue&&id.Value>>24==2?id:currentSetupId;uint? emitter=id.HasValue&&id.Value>>24==0x32?id:null;if(folder==null&&!setup.HasValue&&!emitter.HasValue)throw new InvalidOperationException("Open a setup project or select a setup/emitter first.");new ParticleSceneWindow(source.Text,folder,setup,emitter){Owner=this}.ShowDialog();renderer.SetPlaying(true);return Task.CompletedTask;
    }
    private async Task ExportSelected()
    {
        var selected=catalog.SelectedItems.Cast<string>().Select(JsonFiles.Id).ToArray();if(selected.Length==0)throw new InvalidOperationException("Select one or more library records.");if(!SaveBeforeSwitch())return;var folder=Folder("Choose an EMPTY folder for the editable project");if(folder==null)return;var path=source.Text;var database=Engine.CatalogDatabase(activeKind);await Busy(()=>{using var e=new Engine(path);e.Export(selected,folder,database);});project.Text=folder;preferredProjectAsset=selected.FirstOrDefault(id=>id>>24==2);await LoadProjectDocuments();tabs.SelectedItem=projectTab;
    }
    private async Task LoadProjectDocuments()
    {
        var root=Path.GetFullPath(project.Text);var choices=ProjectDocumentChoices(root);settingDocument=true;documents.ItemsSource=choices.Files;documents.SelectedItem=choices.Default;settingDocument=false;cachedProjectPalettes.Clear();paletteChoice.ItemsSource=Array.Empty<string>();swatches.Children.Clear();await LoadDocument(choices.Default);projectStatus.Text=Path.GetFileName(root)+" · Project workspace";projectStatus.ToolTip=root;await RefreshProjectPreview();RefreshPaletteChoices();
    }
    private static (string[] Files,string Default) ProjectDocumentChoices(string root)
    {
        var main=Path.Combine(root,"project.json");if(!File.Exists(main))throw new FileNotFoundException("This folder has no project.json.");var files=new List<string>{"project.json"};var summary=Path.Combine(root,"mount-source.json");bool generatedSummary=false;if(File.Exists(summary)){files.Add("mount-source.json");if(new FileInfo(summary).Length<2*1024*1024){using var json=JsonDocument.Parse(File.ReadAllText(summary));generatedSummary=json.RootElement.TryGetProperty("Profiles",out var profiles)&&profiles.ValueKind==JsonValueKind.Array&&profiles.GetArrayLength()>0&&json.RootElement.TryGetProperty("PoseSourceHashes",out _);}}files.AddRange(Directory.EnumerateFiles(root,"*.record.json",SearchOption.AllDirectories).Concat(Directory.EnumerateFiles(root,"*.animation.json",SearchOption.AllDirectories)).Select(p=>Path.GetRelativePath(root,p)).Order());return(files.ToArray(),generatedSummary?"mount-source.json":"project.json");
    }
    private static (bool RecordWorkspace,HashSet<uint> Generated,Dictionary<string,PaletteEdit> Palettes,uint[] Roots) ReadProjectMetadata(string file)
    {
        using var stream=File.OpenRead(file);var metadata=JsonSerializer.Deserialize<ProjectUiIndex>(stream,JsonFiles.Options)??throw new InvalidDataException("Empty project metadata.");return(metadata.RecordWorkspace,metadata.Records.Where(r=>r.Kind==nameof(Setup)&&r.GeneratedTopology!=null).Select(r=>JsonFiles.Id(r.Id)).ToHashSet(),metadata.Records.Where(r=>r.Palette!=null).ToDictionary(r=>r.Id,r=>new PaletteEdit{Colors=r.Palette!.Colors.ToList(),PreviewFile=r.Palette.PreviewFile},StringComparer.OrdinalIgnoreCase),(metadata.RootIds.Count>0?metadata.RootIds:new List<string>{metadata.RootId}).Where(id=>!string.IsNullOrWhiteSpace(id)).Select(JsonFiles.Id).ToArray());
    }
    private bool SaveBeforeSwitch()
    {
        if(editor.Text==loadedText)return true;var answer=unsavedDecision?.Invoke()??MessageBox.Show(this,"Save the current document before changing projects?","Unsaved project edits",MessageBoxButton.YesNoCancel,MessageBoxImage.Question);if(answer==MessageBoxResult.Cancel)return false;if(answer==MessageBoxResult.Yes)SaveCurrentDocument();return true;
    }
    private async Task ChangeDocument(string name){if(activeDocument==name)return;if(!SaveBeforeSwitch()){settingDocument=true;documents.SelectedItem=activeDocument;settingDocument=false;return;}await LoadDocument(name);}
    private Task LoadDocument(string name){var path=Engine.SafePath(Path.GetFullPath(project.Text),name);var text=File.ReadAllText(path);JsonNode.Parse(text);settingDocument=true;activeDocument=name;editor.IsReadOnly=name=="mount-source.json";editor.Text=loadedText=text;loadedFileHash=Engine.Hash(path);settingDocument=false;UpdateDirty();return Task.CompletedTask;}
    private Task ReloadEditor(){if(!SaveBeforeSwitch())return Task.CompletedTask;return LoadDocument(activeDocument.Length==0?"project.json":activeDocument);}
    private Task ValidateEditor(){JsonNode.Parse(editor.Text);Log($"JSON syntax valid: {activeDocument}. Build checks references and serialization.");return Task.CompletedTask;}
    private async Task SaveEditor(){SaveCurrentDocument();await RefreshProjectPreview();RefreshPaletteChoices();}
    private void SaveCurrentDocument()
    {
        if(activeDocument.Length==0)throw new InvalidOperationException("Open a project document first.");if(editor.IsReadOnly){Log("Mount summary is read only. Select project.json for advanced edits.");return;}JsonNode.Parse(editor.Text);var path=Engine.SafePath(Path.GetFullPath(project.Text),activeDocument);if(File.Exists(path)&&Engine.Hash(path)!=loadedFileHash)throw new IOException("This document changed outside Studio. Copy your edits before reloading to avoid overwriting external changes.");var backup=path+".bak";if(File.Exists(path)&&!File.Exists(backup))File.Copy(path,backup);var temp=path+".save-"+Guid.NewGuid().ToString("N");File.WriteAllText(temp,editor.Text);File.Move(temp,path,true);loadedText=editor.Text;loadedFileHash=Engine.Hash(path);UpdateDirty();Log($"Saved {activeDocument}");
    }
    private void UpdateDirty()=>editStatus.Text=activeDocument.Length==0?"No project document open":editor.IsReadOnly?"Mount profile summary · read only":editor.Text==loadedText?"All document changes saved":"Unsaved document changes";
    private JsonObject ProjectForPalette(){var text=activeDocument=="project.json"?editor.Text:File.ReadAllText(Path.Combine(project.Text,"project.json"));return JsonNode.Parse(text)?.AsObject()??throw new InvalidDataException("Project JSON must be an object.");}
    private void RefreshPaletteChoices(){if(activeDocument=="project.json"&&editor.Text!=loadedText){var draft=JsonSerializer.Deserialize<ProjectUiIndex>(editor.Text,JsonFiles.Options)??throw new InvalidDataException("Empty project draft.");cachedProjectPalettes=draft.Records.Where(r=>r.Palette!=null).ToDictionary(r=>r.Id,r=>r.Palette!,StringComparer.OrdinalIgnoreCase);}var list=cachedProjectPalettes.Keys.ToArray();paletteChoice.ItemsSource=list;if(list.Length>0)paletteChoice.SelectedIndex=0;else{swatches.Children.Clear();paletteCaption.Text="No editable palettes in this project. Export a palette or an asset that uses one.";}}
    private void ShowProjectPalette(string id){try{var colors=cachedProjectPalettes[id].Colors.ToArray();paletteId=id;paletteIndex=0;DrawPalette(colors,true);paletteCaption.Text=$"Project palette {id} · {colors.Length} indexed colors. Select a swatch and apply. Save project colors to retain the edits.";}catch(Exception e){Log(e.Message);}}
    private void DrawPalette(string[] colors,bool editable){paletteColors=colors;paletteEditable=editable;palettePage.ItemsSource=Enumerable.Range(1,(colors.Length+255)/256).Select(i=>$"Page {i}").ToArray();palettePage.SelectedIndex=0;DrawPalettePage();if(colors.Length>0)colorValue.Text=colors[Math.Clamp(paletteIndex,0,colors.Length-1)];}
    private void DrawPalettePage()
    {
        int start=Math.Max(0,palettePage.SelectedIndex)*256;swatches.Children.Clear();for(int i=start;i<Math.Min(paletteColors.Length,start+256);i++){int index=i;var value=paletteColors[i];var color=(Color)ColorConverter.ConvertFromString(value)!;var b=new Button{Width=35,Height=35,Margin=new Thickness(2),Padding=new Thickness(0),Background=new SolidColorBrush(color),ToolTip=$"Index {i}: {value}",Content=i.ToString(),Foreground=(color.R+color.G+color.B)>380?Brushes.Black:Brushes.White};b.Click+=(_,_)=>{paletteIndex=index;colorValue.Text=value;if(!paletteEditable)paletteCaption.Text=$"Source index {index}: {value}. Export this palette to edit.";};swatches.Children.Add(b);}
    }
    private async Task ApplyPaletteColor()
    {
        if(paletteChoice.SelectedItem is not string id||paletteId!=id)throw new InvalidOperationException("Choose an editable project palette first.");var value=colorValue.Text.Trim().ToUpperInvariant();if(value.Length!=9||value[0]!='#'||!uint.TryParse(value[1..],System.Globalization.NumberStyles.HexNumber,null,out _))throw new InvalidDataException("Enter an exact ARGB color such as #FFFF8000.");
        if(activeDocument!="project.json"){if(!SaveBeforeSwitch())return;settingDocument=true;documents.SelectedItem="project.json";settingDocument=false;await LoadDocument("project.json");}var node=ProjectForPalette();var record=node["Records"]!.AsArray().Single(r=>r!["Id"]!.GetValue<string>()==id)!;record["Palette"]!["Colors"]!.AsArray()[paletteIndex]=value;editor.Text=node.ToJsonString(JsonFiles.Options);cachedProjectPalettes[id].Colors=record["Palette"]!["Colors"]!.AsArray().Select(c=>c!.GetValue<string>()).ToList();int index=paletteIndex;ShowProjectPalette(id);paletteIndex=index;palettePage.SelectedIndex=index/256;colorValue.Text=value;
        if(lastVisualAsset!=null&&projectObjects!=null&&projectObjects.TryGetValue(JsonFiles.Id(id),out var original)&&original is Palette palette){var overlay=projectObjects.ToDictionary(p=>p.Key,p=>p.Value);var clone=new Palette{Id=palette.Id,Colors=palette.Colors.ToList()};PaletteEditing.Apply(clone,new AssetRecord{Palette=new PaletteEdit{Colors=record["Palette"]!["Colors"]!.AsArray().Select(c=>c!.GetValue<string>()).ToList()}});overlay[clone.Id]=clone;using var engine=new Engine(source.Text);SetScene(engine,lastVisualAsset,overlay,"UNSAVED PALETTE",currentSetupId);}Log($"Palette {id} index {index} previewed. Save project colors to retain it.");
    }
    private Task OpenProject(){if(!Directory.Exists(project.Text))throw new DirectoryNotFoundException("Open a project folder first.");Process.Start(new ProcessStartInfo(project.Text){UseShellExecute=true});return Task.CompletedTask;}
    private Task ViewTextureMap(){var file=Path.Combine(project.Text,"texture-map.json");if(!File.Exists(file))throw new FileNotFoundException("This project has no texture-map.json.");Process.Start(new ProcessStartInfo("notepad.exe"){ArgumentList={file},UseShellExecute=false});return Task.CompletedTask;}
    private async Task Build()
    {
        if(string.IsNullOrWhiteSpace(project.Text))throw new InvalidOperationException("Open or export a project first.");if(editor.Text!=loadedText)SaveCurrentDocument();var parent=Folder("Choose a parent folder for a NEW DAT build");if(parent==null)return;var output=Path.Combine(parent,"AC-Studio-Build-"+DateTime.Now.ToString("yyyyMMdd-HHmmss"));var path=source.Text;var folder=project.Text;bool preserve=buildMode.SelectedIndex==1;await Busy(()=>{using var e=new Engine(path,Log);e.Build(folder,output,preserve);});MessageBox.Show(this,$"Verified DAT copies:\n{output}\n\nSee the ID map and build report. Test in a separate client/server installation.","Build complete");
    }
    private void DisposeWorkspace(){if(workspaceDisposed)return;workspaceDisposed=true;selectionDelay.Stop();inspectGeneration++;previewGeneration++;renderer.Dispose();}

    /// <summary>Renders this workspace without opening or automating a desktop window.</summary>
    public static void CaptureForVerification(string dats,uint setupId,string outputPng,bool guidedTools=false,int width=1440,int height=1000,string? projectFolder=null)
    {
        var window=new MainWindow{captureMode=true};window.source.Text=dats;using var engine=new Engine(dats);window.allIds=engine.List("setup").Order().Select(JsonFiles.Hex).ToArray();window.ApplyFilter();window.catalog.SelectedItem=JsonFiles.Hex(setupId);IReadOnlyDictionary<uint,DBObj> objects=new Dictionary<uint,DBObj>();string origin="SOURCE";
        if(projectFolder!=null){window.project.Text=projectFolder;window.preferredProjectAsset=setupId;CompleteUiVerification(window.LoadProjectDocuments,window.Dispatcher);objects=window.projectObjects??objects;origin="PROJECT";}
        var asset=objects.GetValueOrDefault(setupId)??engine.Read(setupId);window.SetScene(engine,asset,objects,origin);window.details.Text=objects.ContainsKey(setupId)?RecordCodec.Export(asset):engine.Inspect("client_portal.dat",setupId);window.tabs.SelectedItem=guidedTools?window.toolsTab:window.inspectorTab;if(window.renderer.IsGeneratedMotionPlayback)window.renderer.SelectGeneratedMotion(0x44000007);else window.renderer.SelectFirstSourceClipForVerification();var content=(FrameworkElement)window.Content;window.Content=null;var surface=new Border{Child=content,Width=width,Height=height};StudioTheme.ApplyTo(surface);surface.Background=StudioTheme.Brush("WindowBg");window.ApplyResponsiveColumns(width);surface.Measure(new Size(width,height));surface.Arrange(new Rect(0,0,width,height));surface.UpdateLayout();window.renderer.AdvanceForVerification(1.5);surface.UpdateLayout();var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using(var stream=File.Create(outputPng))encoder.Save(stream);window.DisposeWorkspace();
    }
    public static IReadOnlyList<string> VerifyWorkspace(string dats)
    {
        var checks=new List<string>();using var engine=new Engine(dats);var window=new MainWindow{captureMode=true};window.source.Text=dats;window.SetScene(engine,engine.Read(0x02000001),new Dictionary<uint,DBObj>(),"SOURCE");var renderer=window.renderer;long revision=renderer.SceneRevision;var host=window.previewHost.Child;
        foreach(var tab in window.tabs.Items.Cast<TabItem>()){window.tabs.SelectedItem=tab;Check(renderer.HasVisualAsset&&renderer.SceneRevision==revision&&ReferenceEquals(window.previewHost.Child,host),$"Switching to {tab.Header} keeps the permanent scene and renderer");}
        window.settingDocument=true;window.activeDocument="project.json";window.loadedText=window.editor.Text="{\"Records\":[{\"Id\":\"0x0400FFFC\",\"Palette\":{\"Colors\":[\"#FFFFFFFF\"]}}]}";window.settingDocument=false;window.cachedProjectPalettes["0x0400FFFC"]=new PaletteEdit{Colors=["#FFFFFFFF"]};window.paletteChoice.ItemsSource=new[]{"0x0400FFFC"};window.paletteChoice.SelectedIndex=0;window.colorValue.Text="#FF112233";window.ApplyPaletteColor().GetAwaiter().GetResult();Check(window.editor.Text.Contains("#FF112233")&&window.cachedProjectPalettes["0x0400FFFC"].Colors[0]=="#FF112233"&&window.paletteColors[0]=="#FF112233"&&window.editor.Text!=window.loadedText,"Palette Apply retains draft colors in the editor, palette cache and swatches without saving");
        var palette=new Palette{Id=0x0400FFFE,Colors=[new DatReaderWriter.Types.ColorARGB{Alpha=255}]};window.ApplyInspection(engine,palette,JsonFiles.Hex(palette.Id),"Palette inspection",null);Check(renderer.SceneRevision==revision&&renderer.DisplayedAssetId==0x02000001,"Inspecting a nonvisual palette retains the current 3D asset");Check(window.paletteChoice.SelectedIndex==-1&&!window.paletteEditable,"Source palette inspection clears the prior editable project selection");window.paletteChoice.SelectedIndex=0;Check(window.paletteEditable&&window.paletteId=="0x0400FFFC","The single project palette can be reselected after inspecting source colors");
        window.allIds=["0x02000001","0x02000003"];window.filter.Text="02000001";Check(window.catalog.Items.Count==1&&window.catalog.Items[0] as string=="0x02000001","Library filtering finds the selected record without rebuilding the scene");Check(((CatalogKind)window.kind.SelectedItem).Key=="setup"&&((CatalogKind)window.kind.SelectedItem).Label=="Setups & models","Human-readable catalog choices retain their backend keys");window.allIds=Enumerable.Range(0,250000).Select(i=>JsonFiles.Hex(0x02000000+(uint)i)).ToArray();var filtering=Stopwatch.StartNew();window.filter.Text="02000123";filtering.Stop();Check(window.catalog.Items.Count==1&&window.catalog.Items[0] as string=="0x02000123"&&renderer.SceneRevision==revision,$"Filtering 250,000 records retains the scene ({filtering.ElapsedMilliseconds} ms)");
        var recordFolder=Path.Combine(Path.GetTempPath(),"ac-record-workspace-check-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(recordFolder);var recordDocuments=Path.Combine(recordFolder,"records");Directory.CreateDirectory(recordDocuments);
        try{JsonFiles.Write(Path.Combine(recordFolder,"project.json"),new AssetProject{RecordWorkspace=true,Database="client_cell_1.dat"});File.WriteAllText(Path.Combine(recordDocuments,"example.record.json"),"{}");window.project.Text=recordFolder;CompleteUiVerification(window.LoadProjectDocuments,window.Dispatcher);Check(window.documents.Items.Count==2&&window.activeDocument=="project.json"&&window.projectObjects==null&&renderer.SceneRevision==revision&&window.sceneOrigin.Text=="SCENE RETAINED","Structured record workspaces load their documents without an asset preview or DAT copies");}
        finally{File.Delete(Path.Combine(recordDocuments,"example.record.json"));Directory.Delete(recordDocuments);File.Delete(Path.Combine(recordFolder,"project.json"));Directory.Delete(recordFolder);}
        window.settingDocument=true;window.documents.ItemsSource=new[]{"project.json","records/test.record.json"};window.activeDocument="project.json";window.documents.SelectedIndex=0;window.loadedText="{}";window.editor.Text="{\"draft\":true}";window.settingDocument=false;window.unsavedDecision=()=>MessageBoxResult.Cancel;window.ChangeDocument("records/test.record.json").GetAwaiter().GetResult();Check(window.activeDocument=="project.json"&&window.editor.Text=="{\"draft\":true}"&&window.documents.SelectedItem as string=="project.json","Cancel preserves the dirty document and restores its document selection");
        var content=(FrameworkElement)window.Content;window.Content=null;var surface=new Border{Child=content};StudioTheme.ApplyTo(surface);foreach(var size in new[]{new Size(1440,1000),new Size(1280,800)}){window.ApplyResponsiveColumns(size.Width);surface.Width=size.Width;surface.Height=size.Height;surface.Measure(size);surface.Arrange(new Rect(new Point(),size));surface.UpdateLayout();Check(window.previewHost.ActualWidth>=size.Width/2&&window.taskColumn.ActualWidth>=300,$"The permanent scene remains at least half-width at {(int)size.Width} × {(int)size.Height}");}
        window.editor.Text=window.loadedText;window.unsavedDecision=null;window.Close();Check(renderer.IsDisposed,"Closing the workspace disposes scene playback and render resources");return checks;
        void Check(bool passed,string label){if(!passed)throw new InvalidDataException("Workspace verification failed: "+label);checks.Add(label);}
    }
    private static void CompleteUiVerification(Func<Task> action,Dispatcher dispatcher)
    {
        var previous=SynchronizationContext.Current;SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));try{var task=action();if(!task.IsCompleted){var frame=new DispatcherFrame();task.GetAwaiter().OnCompleted(()=>frame.Continue=false);Dispatcher.PushFrame(frame);}task.GetAwaiter().GetResult();}finally{SynchronizationContext.SetSynchronizationContext(previous);}
    }
    public static string VerifyLargeProjectOpen(string dats,string folder)
    {
        var window=new MainWindow{captureMode=true};window.source.Text=dats;window.project.Text=folder;var process=Process.GetCurrentProcess();process.Refresh();long before=process.PrivateMemorySize64;var watch=Stopwatch.StartNew();CompleteUiVerification(window.LoadProjectDocuments,window.Dispatcher);watch.Stop();process.Refresh();var choices=ProjectDocumentChoices(folder);bool passed=window.activeDocument=="mount-source.json"&&window.editor.IsReadOnly&&window.editor.Text.Length<2*1024*1024&&choices.Files.Contains("project.json")&&window.renderer.HasVisualAsset&&window.renderer.IsGeneratedMotionPlayback;var report=new{Passed=passed,Milliseconds=watch.ElapsedMilliseconds,PrivateBytesBefore=before,PrivateBytesAfter=process.PrivateMemorySize64,PeakWorkingSetBytes=process.PeakWorkingSet64,DefaultDocument=window.activeDocument,EditorCharacters=window.editor.Text.Length,CachedPalettes=window.cachedProjectPalettes.Count,ExplicitProjectJsonAvailable=choices.Files.Contains("project.json"),GeneratedPreview=window.renderer.IsGeneratedMotionPlayback};window.DisposeWorkspace();if(!passed)throw new InvalidDataException("Large generated project defaults or preview failed.");return JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true});
    }
}


