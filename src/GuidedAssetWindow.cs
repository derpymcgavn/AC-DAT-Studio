using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using DatReaderWriter.DBObjs;
using Animation = DatReaderWriter.DBObjs.Animation;

namespace ACAssetTool;

/// <summary>Guided project changes; never writes source DATs or builds without a review.</summary>
public sealed class GuidedAssetWindow : Window
{
    public string ProjectFolder { get; private set; }
    public uint? SelectedAssetId=>(roots.SelectedItem as RootChoice)?.Id;
    private readonly string sourceDirectory;
    private readonly uint? preferredRoot;
    private readonly TextBlock projectLabel=new(){TextWrapping=TextWrapping.Wrap};
    private readonly TabControl workflows=new();
    private readonly ComboBox roots=new(){MinWidth=300};
    private readonly ComboBox templates=new(){MinWidth=400};
    private readonly ComboBox templateKind=new(){ItemsSource=new[]{"Single / multipart setup","Clothing table"},SelectedIndex=0};
    private readonly Border creation=new();
    private readonly ComboBox parts=new();
    private readonly ComboBox clothingSlots=new();
    private readonly ComboBox objOperation=new(){ItemsSource=new[]{"Replace selected part","Attach accessory to selected part"},SelectedIndex=0};
    private readonly TextBlock operationHint=new(){Text="Replaces only the chosen rigid part; rig slots stay the same. Imported geometry uses the setup's collision shapes.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,5)};
    private readonly TextBox objPath=new();
    private readonly TextBox texturePath=new();
    private readonly TextBox clothingPng=new();
    private readonly CheckBox fit=new(){Content=new TextBlock{Text="Match the reference part's size and center",TextWrapping=TextWrapping.Wrap},IsChecked=true};
    private readonly CheckBox useMtl=new(){Content=new TextBlock{Text="Use PNG textures named by the OBJ's MTL file",TextWrapping=TextWrapping.Wrap},IsChecked=true};
    private readonly CheckBox allBodies=new(){Content=new TextBlock{Text="Update matching substitutions across all body variants",TextWrapping=TextWrapping.Wrap},IsChecked=true};
    private readonly CheckBox keepDye=new(){Content=new TextBlock{Text="Keep clothing dye palettes (colors are matched to the existing dye palette)",TextWrapping=TextWrapping.Wrap},IsChecked=true};
    private readonly TextBox scale=Number("1");
    private readonly TextBox[] rotation=[Number("0"),Number("0"),Number("0")];
    private readonly TextBox[] offset=[Number("0"),Number("0"),Number("0")];
    private readonly TextBox objReport=ReportBox();
    private readonly TextBox clothingReport=ReportBox();
    private readonly Viewport3D objView=new();
    private readonly Image oldTexture=new(){Stretch=Stretch.Uniform};
    private readonly Image newTexture=new(){Stretch=Stretch.Uniform};
    private readonly TextBlock referenceLabel=new(){TextWrapping=TextWrapping.Wrap};
    private readonly List<Button> buttons=[];
    private readonly Button applyObj;
    private readonly Button applyClothing;
    private GuidedObjPreview? preview;
    private string? clothingPreviewSignature;
    private string? objFileHash;
    private string? objPngHash;
    private string? previewProjectHash;
    private Dictionary<string,string> reviewedFiles=[];
    private bool loading;
    private bool initialized;
    private bool isBusy;
    private List<ClothingTextureSlot> allSlots=[];
    private Model3D? previewModel;
    private double viewAngle=20;
    private sealed record RootChoice(uint Id,string Label){public override string ToString()=>Label;}
    private sealed record TemplateChoice(uint Id,string Label){public override string ToString()=>Label;}
    private sealed record SourcePartChoice(int Index,uint MeshId,string Label){public override string ToString()=>Label;}
    private bool IsAttachment=>objOperation.SelectedIndex==1;

    public GuidedAssetWindow(string sourceDirectory,string projectFolder,uint? selectedRoot=null,string mode="obj")
    {
        StudioTheme.Apply(this);
        this.sourceDirectory=sourceDirectory;ProjectFolder=projectFolder;preferredRoot=selectedRoot;
        Title="Guided asset tools — OBJ setups and clothing textures";Width=1240;Height=930;MinWidth=1040;MinHeight=760;
        var root=new DockPanel{Margin=new Thickness(18)};Content=root;
        var heading=new StackPanel();DockPanel.SetDock(heading,Dock.Top);root.Children.Add(heading);
        heading.Children.Add(new TextBlock{Text="Guided asset tools",FontSize=26,FontWeight=FontWeights.SemiBold});
        heading.Children.Add(new TextBlock{Text="Choose a reference → choose files → preview → apply to the project → build DAT copies in Studio",Foreground=StudioTheme.Brush("Muted"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,8)});
        projectLabel.Foreground=StudioTheme.Brush("Muted");referenceLabel.Foreground=StudioTheme.Brush("Muted");operationHint.Foreground=StudioTheme.Brush("Muted");
        heading.Children.Add(projectLabel);
        var projectBar=new WrapPanel{Margin=new Thickness(0,7,0,7)};projectBar.Children.Add(MakeButton("Open another project…",OpenProject));projectBar.Children.Add(MakeButton("Create a template project…",()=>{creation.Visibility=creation.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;return LoadTemplates();}));projectBar.Children.Add(MakeButton("Undo last guided change",UndoLastChange));heading.Children.Add(projectBar);
        creation.Background=StudioTheme.Brush("PanelRaised");creation.BorderBrush=StudioTheme.Brush("Border");creation.CornerRadius=new CornerRadius(12);creation.BorderThickness=new Thickness(1);creation.Padding=new Thickness(14);creation.Margin=new Thickness(0,0,0,10);creation.Visibility=Visibility.Collapsed;
        var make=new StackPanel();make.Children.Add(new TextBlock{Text="Start from a working AC template. Part count and preview help choose a suitable reference; no hex entry is required.",TextWrapping=TextWrapping.Wrap});
        var makeBar=new WrapPanel{Margin=new Thickness(0,7,0,0)};templateKind.Width=190;makeBar.Children.Add(templateKind);makeBar.Children.Add(templates);makeBar.Children.Add(MakeButton("Preview template",PreviewTemplate));makeBar.Children.Add(MakeButton("Create project…",CreateProject));make.Children.Add(makeBar);creation.Child=make;heading.Children.Add(creation);
        heading.Children.Add(Labeled("Project asset",roots));
        root.Children.Add(workflows);
        var objTab=new TabItem{Header="OBJ → setup part",Content=CreateObjPage()};workflows.Items.Add(objTab);
        workflows.Items.Add(new TabItem{Header="Clothing texture swap",Content=CreateClothingPage()});
        workflows.SelectedIndex=mode=="clothing"?1:0;templateKind.SelectedIndex=workflows.SelectedIndex;
        applyObj=MakeButton("Apply reviewed OBJ change",ApplyObj);applyObj.IsEnabled=false;
        applyClothing=MakeButton("Apply reviewed texture swap",ApplyClothing);applyClothing.IsEnabled=false;
        // Buttons are added after their shared fields are initialized.
        StickyApply((Grid)objTab.Content,applyObj);
        StickyApply((Grid)((TabItem)workflows.Items[1]).Content,applyClothing);
        roots.SelectionChanged+=async(_,_)=>{if(!loading)await Guard(LoadAsset);};
        workflows.SelectionChanged+=async(sender,e)=>{if(e.Source==workflows&&initialized)await Guard(LoadRoots);};
        templateKind.SelectionChanged+=async(_,_)=>{if(initialized)await Guard(LoadTemplates);};
        parts.SelectionChanged+=async(_,_)=>{InvalidateObj();if(parts.SelectedItem is SetupPartSlot p){referenceLabel.Text=$"Reference: {p.Label}\nSize XYZ: {Dimensions(p.ReferenceSize)}";await Guard(PreviewReference);}};
        clothingSlots.SelectionChanged+=(_,_)=>InvalidateClothing();
        foreach(var box in new[]{objPath,texturePath,scale}.Concat(rotation).Concat(offset))box.TextChanged+=(_,_)=>InvalidateObj();
        clothingPng.TextChanged+=(_,_)=>InvalidateClothing();
        fit.Checked+=(_,_)=>InvalidateObj();fit.Unchecked+=(_,_)=>InvalidateObj();useMtl.Checked+=(_,_)=>InvalidateObj();useMtl.Unchecked+=(_,_)=>InvalidateObj();
        allBodies.Checked+=(_,_)=>InvalidateClothing();allBodies.Unchecked+=(_,_)=>InvalidateClothing();
        keepDye.Checked+=(_,_)=>InvalidateClothing();keepDye.Unchecked+=(_,_)=>InvalidateClothing();
        objOperation.SelectionChanged+=(_,_)=>{InvalidateObj();fit.IsChecked=!IsAttachment;applyObj.Content=IsAttachment?"Apply reviewed accessory attachment":"Apply reviewed OBJ replacement";operationHint.Text=IsAttachment?"Keeps the part and adds geometry that moves rigidly with it. Rig and setup collision shapes stay; per-mesh collision is not retained. No new bones are added.":"Replaces only the chosen rigid part; rig slots stay the same. Imported geometry uses the setup's collision shapes.";objReport.Text=IsAttachment?"Accessory mode keeps the existing part and adds geometry that moves rigidly with it. Start with original size, then adjust scale, rotation and offsets before previewing. No new bones are created.":"Replacement mode replaces the selected rigid part. Choose a file and preview before applying.";};
        if(mode=="attach")objOperation.SelectedIndex=1;
        Loaded+=async(_,_)=>
        {
            if(initialized)return;initialized=true;
            await Guard(async()=>{if(File.Exists(Path.Combine(ProjectFolder,"project.json")))await LoadRoots();else {ProjectFolder="";creation.Visibility=Visibility.Visible;UpdateProjectLabel();await LoadTemplates();}});
        };
        Closing+=(_,e)=>{if(isBusy)e.Cancel=true;};
    }
    private static TextBox Number(string value)=>new(){Text=value,Width=66,Margin=new Thickness(3,0,3,0)};
    private static TextBox ReportBox()=>new(){IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MinHeight=150,Margin=new Thickness(0,8,0,8),Padding=new Thickness(8)};
    private FrameworkElement CreateObjPage()
    {
        var grid=PageGrid();var form=new StackPanel{Margin=new Thickness(14)};grid.Children.Add(FormCard(new ScrollViewer{Content=form,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled}));
        form.Children.Add(Step("1", "Choose the operation and target part"));form.Children.Add(objOperation);form.Children.Add(operationHint);form.Children.Add(parts);form.Children.Add(referenceLabel);form.Children.Add(MakeButton("Choose an existing AC mesh or setup…",ReuseExistingMesh));
        form.Children.Add(Step("2","Choose a Wavefront OBJ and optional PNG"));form.Children.Add(FileRow(objPath,"OBJ…","Wavefront OBJ (*.obj)|*.obj",InvalidateObj));form.Children.Add(FileRow(texturePath,"PNG override…","PNG texture (*.png)|*.png",InvalidateObj));
        form.Children.Add(new TextBlock{Text="Leave PNG empty to use the OBJ's MTL textures. An override replaces textures on all imported materials.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,7)});form.Children.Add(useMtl);
        form.Children.Add(Step("3","Fit and align the mesh"));form.Children.Add(fit);form.Children.Add(AxisRow("Extra scale",[scale]));form.Children.Add(AxisRow("Rotation XYZ (°)",rotation));form.Children.Add(AxisRow("Offset XYZ",offset));
        form.Children.Add(new TextBlock{Text="AC uses Z up. Match-reference is the safest starting point for a replacement. Preview again after changing alignment.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,8)});
        var previewButton=MakeButton("Preview and validate OBJ",PreviewObj);form.Children.Add(previewButton);form.Children.Add(objReport);
        var right=new DockPanel{Margin=new Thickness(12,0,0,0)};Grid.SetColumn(right,1);grid.Children.Add(right);var rotate=MakeButton("Rotate preview",()=>{viewAngle+=30;RotatePreview();return Task.CompletedTask;});DockPanel.SetDock(rotate,Dock.Top);right.Children.Add(rotate);right.Children.Add(new Border{Background=new SolidColorBrush(Color.FromRgb(21,30,43)),BorderBrush=StudioTheme.Brush("Border"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(12),Child=objView});
        return grid;
    }
    private FrameworkElement CreateClothingPage()
    {
        var grid=PageGrid();var form=new StackPanel{Margin=new Thickness(14)};grid.Children.Add(FormCard(new ScrollViewer{Content=form,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled}));
        form.Children.Add(Step("1","Choose the garment texture to replace"));form.Children.Add(clothingSlots);form.Children.Add(new TextBlock{Text="Rows identify the body variant, covered part, and current texture. The tool handles the DAT references for you.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,10)});
        form.Children.Add(Step("2","Choose the replacement PNG"));form.Children.Add(FileRow(clothingPng,"PNG…","PNG texture (*.png)|*.png",InvalidateClothing));form.Children.Add(allBodies);form.Children.Add(keepDye);form.Children.Add(new TextBlock{Text="Turn off Keep clothing dye palettes for the PNG's full colors. That texture will no longer recolor with clothing dyes.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,7)});form.Children.Add(Step("3","Review the affected variants"));form.Children.Add(MakeButton("Preview texture swap",PreviewClothing));form.Children.Add(clothingReport);
        var right=new Grid{Margin=new Thickness(12,0,0,0)};right.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});right.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});Grid.SetColumn(right,1);grid.Children.Add(right);
        var old=new DockPanel{Margin=new Thickness(14)};old.Children.Add(new TextBlock{Text="Current garment texture",FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,10)});DockPanel.SetDock(old.Children[0],Dock.Top);old.Children.Add(oldTexture);var oldCard=FormCard(old);oldCard.Margin=new Thickness(0,0,0,6);right.Children.Add(oldCard);
        var replacement=new DockPanel{Margin=new Thickness(14)};replacement.Children.Add(new TextBlock{Text="Rendered replacement · first affected image",FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10)});DockPanel.SetDock(replacement.Children[0],Dock.Top);replacement.Children.Add(newTexture);var newCard=FormCard(replacement);newCard.Margin=new Thickness(0,6,0,0);Grid.SetRow(newCard,1);right.Children.Add(newCard);return grid;
    }
    private static Grid PageGrid(){var grid=new Grid();grid.SetValue(System.Windows.Documents.TextElement.ForegroundProperty,StudioTheme.Brush("Text"));grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});return grid;}
    private static Border FormCard(UIElement content)=>new(){Child=content,Background=StudioTheme.Brush("Panel"),BorderBrush=StudioTheme.Brush("Border"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(12)};
    private static void StickyApply(Grid grid,Button button)
    {
        var scroll=grid.Children[0];grid.Children.Remove(scroll);var left=new DockPanel();button.Margin=new Thickness(0,10,0,0);button.Style=StudioTheme.PrimaryButton;DockPanel.SetDock(button,Dock.Bottom);left.Children.Add(button);left.Children.Add(scroll);grid.Children.Insert(0,left);
    }
    private static TextBlock Step(string n,string text)=>new(){Text=$"{n}. {text}",FontWeight=FontWeights.SemiBold,FontSize=15,Foreground=StudioTheme.Brush("Accent"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,8)};
    private static FrameworkElement Labeled(string text,FrameworkElement field){var panel=new DockPanel{Margin=new Thickness(0,5,0,7)};var label=new TextBlock{Text=text,Width=105,VerticalAlignment=VerticalAlignment.Center};DockPanel.SetDock(label,Dock.Left);panel.Children.Add(label);panel.Children.Add(field);return panel;}
    private static FrameworkElement AxisRow(string label,TextBox[] boxes){var row=new WrapPanel{Margin=new Thickness(0,6,0,0)};row.Children.Add(new TextBlock{Text=label,Width=135,VerticalAlignment=VerticalAlignment.Center});foreach(var box in boxes)row.Children.Add(box);return row;}
    private FrameworkElement FileRow(TextBox box,string label,string filter,Action changed)
    {
        var row=new DockPanel{Margin=new Thickness(0,3,0,3)};var browse=MakeButton(label,()=>{var d=new Microsoft.Win32.OpenFileDialog{Filter=filter,CheckFileExists=true};if(d.ShowDialog(this)==true){box.Text=d.FileName;changed();}return Task.CompletedTask;});DockPanel.SetDock(browse,Dock.Right);row.Children.Add(browse);row.Children.Add(box);return row;
    }
    private Button MakeButton(string label,Func<Task> action)
    {
        var b=new Button{Content=label,Padding=new Thickness(11,6,11,6),Margin=new Thickness(4,3,0,3)};buttons.Add(b);b.Click+=async(_,_)=>await Guard(action);return b;
    }
    private async Task Guard(Func<Task> action){try{await action();}catch(Exception e){MessageBox.Show(this,e.GetBaseException().Message,"Guided asset tools",MessageBoxButton.OK,MessageBoxImage.Error);}}
    private async Task Busy(Action action)
    {
        isBusy=true;Cursor=System.Windows.Input.Cursors.Wait;foreach(var b in buttons)b.IsEnabled=false;roots.IsEnabled=false;workflows.IsEnabled=false;creation.IsEnabled=false;parts.IsEnabled=false;clothingSlots.IsEnabled=false;
        try{await Task.Run(action);}finally{isBusy=false;Cursor=null;foreach(var b in buttons)b.IsEnabled=true;roots.IsEnabled=true;workflows.IsEnabled=true;creation.IsEnabled=true;parts.IsEnabled=true;clothingSlots.IsEnabled=true;applyObj.IsEnabled=preview!=null;applyClothing.IsEnabled=clothingPreviewSignature!=null;}
    }
    private void UpdateProjectLabel()=>projectLabel.Text=string.IsNullOrEmpty(ProjectFolder)?"No project yet. Create one from a working template below.":"Project: "+ProjectFolder;
    private async Task OpenProject()
    {
        var d=new Microsoft.Win32.OpenFolderDialog{Title="Open an exported setup or clothing project"};if(d.ShowDialog(this)!=true)return;ProjectFolder=d.FolderName;await LoadRoots();
    }
    private async Task LoadRoots()
    {
        UpdateProjectLabel();InvalidateObj();InvalidateClothing();
        if(!File.Exists(Path.Combine(ProjectFolder,"project.json"))){creation.Visibility=Visibility.Visible;return;}
        var p=JsonFiles.Read<AssetProject>(Path.Combine(ProjectFolder,"project.json"));string type=workflows.SelectedIndex==1?nameof(ClothingTable):nameof(Setup);
        if(p.RecordWorkspace){roots.ItemsSource=Array.Empty<RootChoice>();creation.Visibility=Visibility.Visible;objReport.Text=clothingReport.Text="This is a structured-record workspace. Use Create a template project to make an asset project for the guided OBJ/clothing tools.";await LoadTemplates();return;}
        var list=p.Records.Where(r=>r.Kind==type).Select(r=>new RootChoice(JsonFiles.Id(r.Id),type==nameof(Setup)?$"Setup with {r.Setup?.Parts.Count??0} rigid parts · {r.Id}":$"Clothing with {r.Clothing?.Count??0} body variants · {r.Id}")).ToArray();
        loading=true;roots.ItemsSource=list;roots.SelectedItem=list.FirstOrDefault(r=>r.Id==preferredRoot)??list.FirstOrDefault();loading=false;
        if(list.Length==0){creation.Visibility=Visibility.Visible;objReport.Text=clothingReport.Text="This project has no matching asset. Switch workflow or create a suitable template project.";await LoadTemplates();return;}
        creation.Visibility=Visibility.Collapsed;await LoadAsset();
    }
    private async Task LoadAsset()
    {
        InvalidateObj();InvalidateClothing();if(roots.SelectedItem is not RootChoice root)return;
        if(workflows.SelectedIndex==0)
        {
            IReadOnlyList<SetupPartSlot>? slots=null;await Busy(()=>slots=GuidedAssets.GetSetupParts(sourceDirectory,ProjectFolder,root.Id));parts.ItemsSource=slots;parts.DisplayMemberPath="Label";parts.SelectedIndex=0;
            objReport.Text="Choose the OBJ file, then preview. No project files change until Apply.";
        }
        else
        {
            await Busy(()=>allSlots=GuidedAssets.GetClothingTextures(sourceDirectory,ProjectFolder,root.Id).ToList());clothingSlots.ItemsSource=allSlots;clothingSlots.DisplayMemberPath="Label";clothingSlots.SelectedIndex=0;clothingReport.Text=allSlots.Count==0?"This clothing table has no texture substitutions. Choose another table.":"Choose a PNG, then preview its fit and affected variants.";
        }
    }
    private async Task LoadTemplates()
    {
        if(creation.Visibility!=Visibility.Visible)return;var type=templateKind.SelectedIndex==1?"clothing":"setup";List<TemplateChoice> choices=[];
        await Busy(()=>
        {
            using var engine=new Engine(sourceDirectory);
            foreach(var id in engine.List(type))
            {
                try
                {
                    if(engine.Read(id) is Setup s)choices.Add(new(id,$"{s.Parts.Count} part setup · height {s.Height:0.###} · {id:X8}"));
                    else if(engine.Read(id) is ClothingTable c)choices.Add(new(id,$"Clothing · {c.ClothingBaseEffects.Count} body variants · {id:X8}"));
                }
                catch{ }
            }
        });
        if(type=="setup")choices=choices.OrderBy(c=>c.Label.StartsWith("1 part")?0:1).ThenBy(c=>c.Id).ToList();templates.ItemsSource=choices;templates.SelectedItem=choices.FirstOrDefault(c=>c.Id==preferredRoot)??choices.FirstOrDefault();
    }
    private Task PreviewTemplate()
    {
        if(templates.SelectedItem is not TemplateChoice t)throw new InvalidOperationException("Choose a source template.");
        using var engine=new Engine(sourceDirectory);var source=engine.Read(t.Id);StudioPreview display=StudioPreview.Load(engine,source);SetModel(display.Model);objReport.Text=display.Description+"\n\nThis is the source template. Create its project, then choose the part to replace.";workflows.SelectedIndex=0;return Task.CompletedTask;
    }
    private async Task CreateProject()
    {
        if(templates.SelectedItem is not TemplateChoice t)throw new InvalidOperationException("Choose a template first.");var d=new Microsoft.Win32.OpenFolderDialog{Title="Choose a parent folder for the NEW guided project"};if(d.ShowDialog(this)!=true)return;
        var folder=Path.Combine(d.FolderName,"AC-Guided-"+DateTime.Now.ToString("yyyyMMdd-HHmmss"));await Busy(()=>{using var engine=new Engine(sourceDirectory);engine.Export(t.Id,folder);});ProjectFolder=folder;workflows.SelectedIndex=templateKind.SelectedIndex;await LoadRoots();
    }
    private async Task UndoLastChange()
    {
        if(!File.Exists(Path.Combine(ProjectFolder,"project.json")))throw new InvalidOperationException("Open a guided asset project first.");
        GuidedChangeResult? result=null;await Busy(()=>result=GuidedAssets.UndoLastChange(ProjectFolder));await LoadRoots();objReport.Text=clothingReport.Text="GUIDED CHANGE UNDONE\n\n"+result!.Message+"\n\nImported files remain in the project folder but are no longer referenced by the restored project.";
    }
    private ObjImportOptions Options()=>new(){Scale=Value(scale),RotationX=Value(rotation[0]),RotationY=Value(rotation[1]),RotationZ=Value(rotation[2]),OffsetX=Value(offset[0]),OffsetY=Value(offset[1]),OffsetZ=Value(offset[2]),FitToReference=fit.IsChecked==true,UseMtlTextures=useMtl.IsChecked==true,UseTrueColorTextures=true};
    private static float Value(TextBox box){if(!float.TryParse(box.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out var v)||!float.IsFinite(v))throw new InvalidDataException("Use finite numbers with a decimal point for scale, rotation, and offset.");return v;}
    private static string Dimensions(float[] values)=>string.Join(" × ",values.Select(v=>v.ToString("0.####",CultureInfo.InvariantCulture)));
    private string? Png()=>string.IsNullOrWhiteSpace(texturePath.Text)?null:texturePath.Text;
    private void InvalidateObj(){preview=null;if(applyObj!=null)applyObj.IsEnabled=false;}
    private void InvalidateClothing(){clothingPreviewSignature=null;if(applyClothing!=null)applyClothing.IsEnabled=false;}
    private Task PreviewReference(){SetReferenceModel(null);return Task.CompletedTask;}
    private void SetReferenceModel(GuidedObjPreview? imported)
    {
        SetModel(ReferenceModel(imported));
    }
    private Model3D ReferenceModel(GuidedObjPreview? imported)
    {
        if(roots.SelectedItem is not RootChoice root||parts.SelectedItem is not SetupPartSlot part)throw new InvalidOperationException("Choose a target setup and part first.");
        using var engine=new Engine(sourceDirectory);var staged=engine.PreviewObjects(ProjectFolder);
        if(!staged.TryGetValue(root.Id,out var asset))throw new InvalidDataException("The selected setup is missing from this project.");
        var display=StudioPreview.Load(engine,asset,null,staged);var model=display.Model.Clone();
        if(imported!=null&&part.Index+2<model.Children.Count)
        {
            var replacement=PreviewMesh(imported);replacement.Transform=model.Children[part.Index+2].Transform.Clone();model.Children[part.Index+2]=replacement;
        }
        for(int i=2;i<model.Children.Count;i++)if(i!=part.Index+2)Ghost(model.Children[i]);
        return model;
    }
    private static void Ghost(Model3D model)
    {
        if(model is Model3DGroup group){foreach(var child in group.Children)Ghost(child);return;}
        if(model is GeometryModel3D geometry)
        {
            var material=new DiffuseMaterial(new SolidColorBrush(Color.FromArgb(45,160,180,200)));geometry.Material=material;geometry.BackMaterial=material;
        }
    }
    private async Task PreviewObj()
    {
        InvalidateObj();
        if(roots.SelectedItem is not RootChoice root||parts.SelectedItem is not SetupPartSlot part)throw new InvalidOperationException("Choose a setup and rigid part first.");
        var options=Options();var file=objPath.Text;var png=Png();GuidedObjPreview? value=null;
        bool attach=IsAttachment;await Busy(()=>value=attach?AttachmentAssets.PreviewAttachment(sourceDirectory,ProjectFolder,root.Id,part.Index,file,options,png):GuidedAssets.PreviewSetupPart(sourceDirectory,ProjectFolder,root.Id,part.Index,file,options,png));preview=value!;
        objReport.Text=$"READY TO APPLY\n\nReference size: {Dimensions(preview.ReferenceSize)}\nImported size: {Dimensions(preview.ImportedSize)}\n\n{preview.Summary}\n\n"+string.Join("\n",preview.Warnings.Select(w=>"• "+w))+"\n\nApply changes project files only. Build the project in Studio to create DAT copies.";
        objFileHash=Engine.Hash(file);objPngHash=png!=null?Engine.Hash(png):null;previewProjectHash=Engine.Hash(Path.Combine(ProjectFolder,"project.json"));
        reviewedFiles=preview.MaterialPngs.Values.Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(f=>f,Engine.Hash,StringComparer.OrdinalIgnoreCase);
        foreach(var raw in File.ReadLines(file))
        {
            var line=raw.Trim();if(!line.StartsWith("mtllib ",StringComparison.Ordinal))continue;
            var candidate=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!,line[7..].Trim().Trim('"')));
            if(File.Exists(candidate))reviewedFiles[candidate]=Engine.Hash(candidate);
        }
        SetReferenceModel(preview);applyObj.IsEnabled=true;
    }
    private async Task ApplyObj()
    {
        if(preview==null)throw new InvalidOperationException("Preview this exact OBJ change before applying.");if(roots.SelectedItem is not RootChoice root||parts.SelectedItem is not SetupPartSlot part)return;
        if(Engine.Hash(objPath.Text)!=objFileHash||(Png()!=null?Engine.Hash(Png()!):null)!=objPngHash||Engine.Hash(Path.Combine(ProjectFolder,"project.json"))!=previewProjectHash)throw new InvalidOperationException("An input file or the project changed since the preview. Preview again before applying.");
        if(reviewedFiles.Any(p=>!File.Exists(p.Key)||Engine.Hash(p.Key)!=p.Value))throw new InvalidOperationException("An MTL file or material PNG changed since the preview. Preview again before applying.");
        GuidedChangeResult? result=null;var options=Options();var file=objPath.Text;var png=Png();bool attach=IsAttachment;await Busy(()=>result=attach?AttachmentAssets.Attach(sourceDirectory,ProjectFolder,root.Id,part.Index,file,options,png):GuidedAssets.ReplaceSetupPart(sourceDirectory,ProjectFolder,root.Id,part.Index,file,options,png));
        objReport.Text=$"APPLIED TO PROJECT\n\n{result!.Message}\n\n"+string.Join("\n",result.Warnings.Select(w=>"• "+w))+"\n\nReturn to Studio and Build DAT copies. In-game validation remains required.";InvalidateObj();
    }
    private Task ReuseExistingMesh()
    {
        if(roots.SelectedItem is not RootChoice root||parts.SelectedItem is not SetupPartSlot part)throw new InvalidOperationException("Choose the target setup part first.");
        bool attach=IsAttachment;var options=Options();var png=Png();
        using var engine=new Engine(sourceDirectory);var dialog=new Window{Owner=this,Title=attach?"Attach an existing AC mesh or setup part":"Reuse an existing AC mesh or setup part",Width=1120,Height=800,MinWidth=900,MinHeight=650};StudioTheme.Apply(dialog);
        var panel=new DockPanel{Margin=new Thickness(16)};dialog.Content=panel;
        var info=new TextBlock{Text=attach?"ACCESSORY: keep the existing target part and merge in a source mesh or selected setup part. It moves rigidly with the target; no bones are added. The guide's scale, rotation, offset and optional PNG override apply. Setup collision primitives stay unchanged.":"REPLACEMENT: choose a source mesh, or explicitly choose a part from a source setup. Apply copies its mesh and materials into the selected target part. OBJ transform controls are not applied to this replacement route.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10)};DockPanel.SetDock(info,Dock.Top);panel.Children.Add(info);
        var choiceBar=new WrapPanel{Margin=new Thickness(0,0,0,8)};var sourceType=new ComboBox{ItemsSource=new[]{"Mesh","Setup part"},SelectedIndex=0,Width=145};var sourcePart=new ComboBox{Width=290,IsEnabled=false,Margin=new Thickness(8,0,0,0)};choiceBar.Children.Add(sourceType);choiceBar.Children.Add(sourcePart);DockPanel.SetDock(choiceBar,Dock.Top);panel.Children.Add(choiceBar);
        var status=new TextBox{IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MinHeight=90,MaxHeight=160,Margin=new Thickness(0,7,0,7)};DockPanel.SetDock(status,Dock.Bottom);panel.Children.Add(status);
        var apply=new Button{Content=attach?$"Attach reviewed accessory to target part {part.Index}":$"Replace target part {part.Index} with reviewed mesh",Padding=new Thickness(12,7,12,7),IsEnabled=false};DockPanel.SetDock(apply,Dock.Bottom);panel.Children.Add(apply);
        var grid=new Grid();grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(190)});grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});panel.Children.Add(grid);
        var list=new ListBox{ItemsSource=engine.List("mesh").Order().Select(JsonFiles.Hex).ToArray(),Margin=new Thickness(0,0,10,0)};grid.Children.Add(list);var view=new Viewport3D();var border=new Border{Child=view,Background=new SolidColorBrush(Color.FromRgb(35,46,61))};Grid.SetColumn(border,1);grid.Children.Add(border);
        uint? reviewedAsset=null;int reviewedPart=-1;string? projectHash=null;string? pngHash=null;bool changing=false;
        void Render(Model3D model)
        {
            model.Transform=new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0,0,1),viewAngle));view.Children.Clear();view.Children.Add(new ModelVisual3D{Content=model});var b=model.Bounds;
            if(b.IsEmpty)return;double r=Math.Max(0.01,Math.Max(b.SizeX,Math.Max(b.SizeY,b.SizeZ)));var c=new Point3D(b.X+b.SizeX/2,b.Y+b.SizeY/2,b.Z+b.SizeZ/2);var eye=new Point3D(c.X+r*1.8,c.Y-r*2.7,c.Z+r*1.3);view.Camera=new PerspectiveCamera(eye,c-eye,new Vector3D(0,0,1),45){NearPlaneDistance=r/1000,FarPlaneDistance=r*100};
        }
        void Review()
        {
            apply.IsEnabled=false;reviewedAsset=null;if(changing||list.SelectedItem is not string id||sourcePart.SelectedItem is not SourcePartChoice chosen)return;
            try
            {
                dialog.Cursor=System.Windows.Input.Cursors.Wait;uint sourceId=JsonFiles.Id(id);
                if(attach)
                {
                    var candidate=AttachmentAssets.PreviewAttachment(sourceDirectory,ProjectFolder,root.Id,part.Index,null,options,png,sourceId,chosen.Index);Render(ReferenceModel(candidate));status.Text="READY TO ATTACH\n"+candidate.Summary+"\n"+string.Join("\n",candidate.Warnings.Select(w=>"• "+w));
                }
                else
                {
                    var mesh=(GfxObj)engine.Read(chosen.MeshId);Render(StudioPreview.Load(engine,mesh).Model);status.Text=$"READY TO REPLACE: {mesh.VertexArray.Vertices.Count:N0} vertices · {mesh.Polygons.Count:N0} polygons · {mesh.Surfaces.Count} material slots. Source setup part {chosen.Index} is explicitly selected. Only target part {part.Index} changes.";
                }
                reviewedAsset=sourceId;reviewedPart=chosen.Index;projectHash=Engine.Hash(Path.Combine(ProjectFolder,"project.json"));pngHash=png!=null?Engine.Hash(png):null;apply.IsEnabled=true;
            }
            catch(Exception e){status.Text=e.Message;}finally{dialog.Cursor=null;}
        }
        sourceType.SelectionChanged+=(_,_)=>{sourcePart.ItemsSource=null;list.ItemsSource=engine.List(sourceType.SelectedIndex==1?"setup":"mesh").Order().Select(JsonFiles.Hex).ToArray();view.Children.Clear();status.Text="Choose a source asset. For a setup, choose its part explicitly.";apply.IsEnabled=false;};
        sourcePart.SelectionChanged+=(_,_)=>Review();
        list.SelectionChanged+=(_,_)=>
        {
            apply.IsEnabled=false;reviewedAsset=null;if(list.SelectedItem is not string id)return;
            try
            {
                changing=true;var asset=engine.Read(JsonFiles.Id(id));
                if(asset is Setup setup){sourcePart.IsEnabled=true;sourcePart.ItemsSource=setup.Parts.Select((p,i)=>new SourcePartChoice(i,p.DataId,$"Source part {i} · mesh {p.DataId:X8}")).ToArray();sourcePart.SelectedIndex=-1;status.Text="Choose which part of this source setup to use; no part is selected automatically.";view.Children.Clear();}
                else if(asset is GfxObj mesh){sourcePart.IsEnabled=false;sourcePart.ItemsSource=new[]{new SourcePartChoice(0,mesh.Id,"Single source mesh")};sourcePart.SelectedIndex=0;}
            }
            catch(Exception e){status.Text=e.Message;}finally{changing=false;}
            Review();
        };
        apply.Click+=(_,_)=>
        {
            if(list.SelectedItem is not string id||sourcePart.SelectedItem is not SourcePartChoice chosen)return;
            try
            {
                if(reviewedAsset!=JsonFiles.Id(id)||reviewedPart!=chosen.Index||projectHash!=Engine.Hash(Path.Combine(ProjectFolder,"project.json"))||(png!=null?Engine.Hash(png):null)!=pngHash)throw new InvalidOperationException("The selected asset, PNG, or project changed. Select the source part again to review it before applying.");
                var result=attach?AttachmentAssets.Attach(sourceDirectory,ProjectFolder,root.Id,part.Index,null,options,png,reviewedAsset,chosen.Index):GuidedAssets.AssignExistingSetupPart(sourceDirectory,ProjectFolder,root.Id,part.Index,chosen.MeshId);
                objReport.Text="APPLIED TO PROJECT\n\n"+result.Message+"\n"+string.Join("\n",result.Warnings)+"\n\nReturn to Studio to preview the project and build DAT copies.";InvalidateObj();dialog.DialogResult=true;SetReferenceModel(null);
            }
            catch(Exception e){MessageBox.Show(dialog,e.Message,"Cannot apply source asset",MessageBoxButton.OK,MessageBoxImage.Error);}
        };
        if(!attach)list.SelectedItem=part.ModelId;dialog.ShowDialog();return Task.CompletedTask;
    }
    private string ClothingSignature()=>string.Join("|",((RootChoice?)roots.SelectedItem)?.Id,((ClothingTextureSlot?)clothingSlots.SelectedItem)?.OldTextureId,((ClothingTextureSlot?)clothingSlots.SelectedItem)?.BodySetupId,((ClothingTextureSlot?)clothingSlots.SelectedItem)?.PartIndex,clothingPng.Text,File.Exists(clothingPng.Text)?Engine.Hash(clothingPng.Text):"missing",allBodies.IsChecked,keepDye.IsChecked,File.Exists(Path.Combine(ProjectFolder,"project.json"))?Engine.Hash(Path.Combine(ProjectFolder,"project.json")):"missing");
    private async Task PreviewClothing()
    {
        InvalidateClothing();
        if(clothingSlots.SelectedItem is not ClothingTextureSlot slot)throw new InvalidOperationException("Choose a garment texture row first.");
        if(roots.SelectedItem is not RootChoice root)throw new InvalidOperationException("Choose the clothing asset first.");
        var path=clothingPng.Text;PixelImage? png=null;PixelImage? rendered=null;BitmapSource? before=null;bool all=allBodies.IsChecked==true,preserve=keepDye.IsChecked==true;
        var firstSlot=all?allSlots.First(s=>s.PartIndex==slot.PartIndex&&JsonFiles.Id(s.OldTextureId)==JsonFiles.Id(slot.OldTextureId)):slot;await Busy(()=>
        {
            png=PixelImage.LoadPng(path);rendered=GuidedAssets.PreviewClothingTexture(sourceDirectory,ProjectFolder,root.Id,JsonFiles.Id(slot.OldTextureId),path,all,JsonFiles.Id(slot.BodySetupId),slot.PartIndex,preserve);var first=firstSlot.Images.FirstOrDefault();
            if(first!=null)
            {
                using var engine=new Engine(sourceDirectory);var staged=engine.PreviewObjects(ProjectFolder);
                if(staged.TryGetValue(JsonFiles.Id(first.Id),out var image)&&image is RenderSurface rt)before=StudioPreview.TextureBitmap(engine,rt,0,staged);
                else if(!string.IsNullOrWhiteSpace(first.File)&&File.Exists(Engine.SafePath(ProjectFolder,first.File)))before=BitmapFile(Engine.SafePath(ProjectFolder,first.File));
            }
        });oldTexture.Source=before;newTexture.Source=BitmapPixels(rendered!);
        int affected=allBodies.IsChecked==true?allSlots.Count(s=>s.PartIndex==slot.PartIndex&&JsonFiles.Id(s.OldTextureId)==JsonFiles.Id(slot.OldTextureId)):1;
        clothingReport.Text=$"READY TO APPLY\n\nInput PNG: {png!.Width} × {png.Height}\nRendered first image: {rendered!.Width} × {rendered.Height}\nAffected substitution rows: {affected}\nBody scope: {(allBodies.IsChecked==true?"the selected part across matching body variants":"the selected body and part")}\nColor mode: {(keepDye.IsChecked==true?"keep dye palettes; painted colors are matched to the palette":"full PNG colors; dye recoloring is disabled for this texture")}\n\nExisting image entries: "+string.Join(", ",slot.Images.Select(i=>$"{i.Width}×{i.Height} {i.Format}"))+"\n\nThe tool clones shared texture records and reconnects the garment. The preview includes palette matching and resizing for the first affected image; other body palettes can differ. Apply changes the project only.";
        clothingPreviewSignature=ClothingSignature();applyClothing.IsEnabled=true;
    }
    private async Task ApplyClothing()
    {
        if(clothingPreviewSignature==null||clothingPreviewSignature!=ClothingSignature())throw new InvalidOperationException("Preview the chosen texture swap before applying.");
        if(roots.SelectedItem is not RootChoice root||clothingSlots.SelectedItem is not ClothingTextureSlot slot)return;GuidedChangeResult? result=null;var path=clothingPng.Text;bool all=allBodies.IsChecked==true;
        bool preserve=keepDye.IsChecked==true;await Busy(()=>result=GuidedAssets.ReplaceClothingTexture(sourceDirectory,ProjectFolder,root.Id,JsonFiles.Id(slot.OldTextureId),path,all,JsonFiles.Id(slot.BodySetupId),slot.PartIndex,preserve));clothingReport.Text=$"APPLIED TO PROJECT\n\n{result!.Message}\nSubstitution rows changed: {result.ReplacedUses}\n\n"+string.Join("\n",result.Warnings.Select(w=>"• "+w))+"\n\nReturn to Studio and Build DAT copies.";InvalidateClothing();
    }
    private static BitmapSource BitmapFile(string file){using var stream=File.OpenRead(file);var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=stream;image.EndInit();image.Freeze();return image;}
    private static BitmapSource BitmapPixels(PixelImage image){var bitmap=BitmapSource.Create(image.Width,image.Height,96,96,PixelFormats.Bgra32,null,image.Bgra,image.Width*4);bitmap.Freeze();return bitmap;}
    private static Model3D PreviewMesh(GuidedObjPreview preview)
    {
        var group=new Model3DGroup();group.Children.Add(new AmbientLight(Color.FromRgb(105,105,105)));group.Children.Add(new DirectionalLight(Colors.White,new Vector3D(-1,-1,-2)));var mesh=new MeshGeometry3D();
        foreach(var polygon in preview.Mesh.Polygons.Values)
        {
            int first=mesh.Positions.Count;
            for(int k=0;k<polygon.VertexIds.Count;k++)
            {
                var v=preview.Mesh.VertexArray.Vertices[unchecked((ushort)polygon.VertexIds[k])];mesh.Positions.Add(new Point3D(v.Origin.X,v.Origin.Y,v.Origin.Z));mesh.Normals.Add(new Vector3D(v.Normal.X,v.Normal.Y,v.Normal.Z));var uv=k<polygon.PosUVIndices.Count&&polygon.PosUVIndices[k]<v.UVs.Count?v.UVs[polygon.PosUVIndices[k]]:new DatReaderWriter.Types.Vec2Duv();mesh.TextureCoordinates.Add(new Point(uv.U,uv.V));
            }
            for(int j=1;j<polygon.VertexIds.Count-1;j++){mesh.TriangleIndices.Add(first);mesh.TriangleIndices.Add(first+j);mesh.TriangleIndices.Add(first+j+1);}
        }
        Brush brush=preview.TexturePreview!=null?new ImageBrush(BitmapPixels(preview.TexturePreview)):Brushes.LightSteelBlue;var material=new DiffuseMaterial(brush);group.Children.Add(new GeometryModel3D(mesh,material){BackMaterial=material});return group;
    }
    private void SetModel(Model3D model){previewModel=model;objView.Children.Clear();objView.Children.Add(new ModelVisual3D{Content=model});RotatePreview();var bounds=model.Bounds;if(bounds.IsEmpty)return;var center=new Point3D(bounds.X+bounds.SizeX/2,bounds.Y+bounds.SizeY/2,bounds.Z+bounds.SizeZ/2);double radius=Math.Max(0.01,Math.Max(bounds.SizeX,Math.Max(bounds.SizeY,bounds.SizeZ)));var eye=new Point3D(center.X+radius*1.7,center.Y-radius*2.7,center.Z+radius*1.3);objView.Camera=new PerspectiveCamera(eye,center-eye,new Vector3D(0,0,1),45){NearPlaneDistance=radius/1000,FarPlaneDistance=radius*100};}
    private void RotatePreview(){if(previewModel!=null)previewModel.Transform=new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0,0,1),viewAngle));}

    /// <summary>Checks our own wizard layout and imported OBJ preview without opening a desktop window.</summary>
    public static void CaptureForVerification(string source,string projectFolder,uint setupId,int partIndex,string objFile,string? pngFile,string outputPng,bool accessory=false,int width=1240,int height=900)
    {
        var window=new GuidedAssetWindow(source,projectFolder,setupId);window.loading=true;window.initialized=true;
        window.UpdateProjectLabel();window.creation.Visibility=Visibility.Collapsed;
        var root=new RootChoice(setupId,$"Setup template · {setupId:X8}");window.roots.ItemsSource=new[]{root};window.roots.SelectedItem=root;
        var slots=GuidedAssets.GetSetupParts(source,projectFolder,setupId);window.parts.ItemsSource=slots;window.parts.DisplayMemberPath="Label";window.parts.SelectedIndex=partIndex;
        window.objPath.Text=objFile;window.texturePath.Text=pngFile??"";if(accessory){window.objOperation.SelectedIndex=1;window.scale.Text="0.2";window.offset[0].Text="0.15";}
        var result=accessory?AttachmentAssets.PreviewAttachment(source,projectFolder,setupId,partIndex,objFile,window.Options(),pngFile):GuidedAssets.PreviewSetupPart(source,projectFolder,setupId,partIndex,objFile,window.Options(),pngFile);window.preview=result;
        window.objReport.Text=$"READY TO APPLY\n\nReference size: {Dimensions(result.ReferenceSize)}\nImported size: {Dimensions(result.ImportedSize)}\n\n{result.Summary}\n\n"+string.Join("\n",result.Warnings.Select(w=>"• "+w))+"\n\nOnly the highlighted rigid part changes. Apply changes project files; Build creates DAT copies.";
        window.SetReferenceModel(result);window.applyObj.IsEnabled=true;
        var content=(FrameworkElement)window.Content;window.Content=null;var surface=new Border{Background=window.Background,Child=content,Width=width,Height=height};StudioTheme.ApplyTo(surface);surface.SetValue(System.Windows.Documents.TextElement.ForegroundProperty,window.Foreground);surface.Measure(new Size(width,height));surface.Arrange(new Rect(0,0,width,height));surface.UpdateLayout();
        var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(outputPng);encoder.Save(stream);
    }
    public static void CaptureClothingForVerification(string source,string projectFolder,uint clothingId,string pngFile,string outputPng,int width=1240,int height=900)
    {
        var window=new GuidedAssetWindow(source,projectFolder,clothingId,"clothing");window.loading=true;window.initialized=true;window.UpdateProjectLabel();window.creation.Visibility=Visibility.Collapsed;
        var root=new RootChoice(clothingId,$"Clothing template · {clothingId:X8}");window.roots.ItemsSource=new[]{root};window.roots.SelectedItem=root;
        window.allSlots=GuidedAssets.GetClothingTextures(source,projectFolder,clothingId).ToList();window.clothingSlots.ItemsSource=window.allSlots;window.clothingSlots.DisplayMemberPath="Label";window.clothingSlots.SelectedIndex=0;window.clothingPng.Text=pngFile;
        var slot=window.allSlots[0];var rendered=GuidedAssets.PreviewClothingTexture(source,projectFolder,clothingId,JsonFiles.Id(slot.OldTextureId),pngFile,true,JsonFiles.Id(slot.BodySetupId),slot.PartIndex,true);
        using var engine=new Engine(source);var staged=engine.PreviewObjects(projectFolder);var image=slot.Images.First();window.oldTexture.Source=StudioPreview.TextureBitmap(engine,(RenderSurface)staged[JsonFiles.Id(image.Id)],0,staged);window.newTexture.Source=BitmapPixels(rendered);
        window.clothingReport.Text=$"READY TO APPLY\n\nRendered first image: {rendered.Width} × {rendered.Height}\nAffected substitution rows: {window.allSlots.Count(s=>s.PartIndex==slot.PartIndex&&JsonFiles.Id(s.OldTextureId)==JsonFiles.Id(slot.OldTextureId))}\nScope: selected part across matching body variants\nColor mode: keep clothing dye palettes\n\nExisting image entries: "+string.Join(", ",slot.Images.Select(i=>$"{i.Width}×{i.Height} {i.Format}"))+"\n\nThis is the actual resized, palette-matched preview for the first affected image. Apply clones shared records and changes the project only.";window.applyClothing.IsEnabled=true;
        var content=(FrameworkElement)window.Content;window.Content=null;var surface=new Border{Background=window.Background,Child=content,Width=width,Height=height};StudioTheme.ApplyTo(surface);surface.SetValue(System.Windows.Documents.TextElement.ForegroundProperty,window.Foreground);surface.Measure(new Size(width,height));surface.Arrange(new Rect(0,0,width,height));surface.UpdateLayout();
        var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(outputPng);encoder.Save(stream);
    }
}
