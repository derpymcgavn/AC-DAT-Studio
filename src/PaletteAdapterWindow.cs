using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DatReaderWriter.DBObjs;

namespace ACAssetTool;

/// <summary>Image-to-native-palette authoring. Exports a separate project; never builds DATs.</summary>
public sealed class PaletteAdapterWindow : Window
{
    private sealed record BandChoice(byte Index,string Label){public override string ToString()=>Label;}
    private sealed record TemplateChoice(uint Id,string Label){public override string ToString()=>Label;}
    private readonly string sourceDirectory;
    private readonly TextBlock imageLabel=new(){Text="Open an RGB or RGBA PNG to begin.",TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock status=new(){Text="Choose an image, select a color family, then assign a native band.",TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock selectionLabel=new(){Text="No selection",TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock shadeLabel=new(){Text="0.500",MinWidth=45};
    private readonly TextBlock resultLabel=new(){Text="Preview appears after conversion.",TextWrapping=TextWrapping.Wrap};
    private readonly ComboBox band=new(){MinWidth=260};
    private readonly ComboBox template=new(){MinWidth=210};
    private readonly Slider shade=new(){Minimum=0,Maximum=1,Value=.5,TickFrequency=.01,Width=220};
    private readonly Slider tolerance=new(){Minimum=0,Maximum=100,Value=24,TickFrequency=1,IsSnapToTickEnabled=true,Width=170};
    private readonly CheckBox showRegions=new(){Content="Show assigned bands",IsChecked=true};
    private readonly CheckBox allSimilar=new(){Content="Add to current selection",IsChecked=false};
    private readonly TextBox targetId=new(){MinWidth=145,ToolTip="The existing source RenderSurface image (0x06...) that this isolated project will adapt."};
    private readonly TextBox targetSetup=new(){MinWidth=140,ToolTip="Optional explicit one-part setup root for clothing-table binding. Leave empty for an image-only project and binding guidance."};
    private readonly Image sourceView=new(){Stretch=Stretch.Uniform,Cursor=Cursors.Cross};
    private readonly Image previewView=new(){Stretch=Stretch.Uniform};
    private readonly List<Button> buttons=[];
    private readonly Stack<byte[]> undo=[];
    private readonly Stack<byte[]> redo=[];
    private readonly DispatcherTimer previewTimer=new(){Interval=TimeSpan.FromMilliseconds(180)};
    private PaletteAdapterPreset? preset;
    private PixelImage? sourceImage;
    private PaletteAdapterResult? converted;
    private byte[] regions=[];
    private bool[] selected=[];
    private string? imagePath;
    private bool busy,initializing=true;
    private int previewGeneration;
    public string? ProjectFolder{get;private set;}

    public PaletteAdapterWindow(string sourceDirectory,string? projectFolder=null,uint? imageId=null)
    {
        this.sourceDirectory=Path.GetFullPath(sourceDirectory);
        StudioTheme.Apply(this);Title="Native palette adapter - Amuli coat";Width=1260;Height=900;MinWidth=1000;MinHeight=720;
        targetId.Text=imageId.HasValue?JsonFiles.Hex(imageId.Value):"";
        var root=new DockPanel{Margin=new Thickness(18)};Content=root;
        var heading=new StackPanel();DockPanel.SetDock(heading,Dock.Top);root.Children.Add(heading);
        heading.Children.Add(new TextBlock{Text="Native palette adapter",FontSize=25,FontWeight=FontWeights.SemiBold});
        heading.Children.Add(Help("Assign image regions to Amuli coat color bands. Preview real PaletteTemplate and Shade choices, then export an isolated project."));
        imageLabel.Foreground=StudioTheme.Brush("Muted");imageLabel.Margin=new Thickness(0,7,0,5);heading.Children.Add(imageLabel);
        var toolbar=new WrapPanel();toolbar.Children.Add(Button("Open PNG",OpenImage));toolbar.Children.Add(Button("Import region mask",ImportMask));toolbar.Children.Add(Button("Export region mask",ExportMask));toolbar.Children.Add(Button("Undo",()=>{Undo();return Task.CompletedTask;}));toolbar.Children.Add(Button("Redo",()=>{Redo();return Task.CompletedTask;}));heading.Children.Add(toolbar);
        var footer=new StackPanel{Margin=new Thickness(0,10,0,0)};DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        var export=new WrapPanel();export.Children.Add(new TextBlock{Text="Target image",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,9,0)});export.Children.Add(targetId);export.Children.Add(new TextBlock{Text="Setup root (optional)",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(14,0,9,0)});export.Children.Add(targetSetup);export.Children.Add(Button("Export isolated project",ExportProject,true));footer.Children.Add(export);status.Foreground=StudioTheme.Brush("Muted");status.Margin=new Thickness(0,7,0,0);footer.Children.Add(status);
        var main=new Grid{Margin=new Thickness(0,12,0,0)};main.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(290)});main.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});root.Children.Add(main);
        var controls=new StackPanel{Margin=new Thickness(0,0,16,0)};main.Children.Add(new ScrollViewer{Content=controls,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        controls.Children.Add(Heading("1. Select a color family"));controls.Children.Add(Help("Click the source image to select similar colors. Shift adds; Ctrl subtracts. Tolerance controls how closely colors must match."));
        controls.Children.Add(Row("Tolerance",tolerance));controls.Children.Add(allSimilar);selectionLabel.Margin=new Thickness(0,7,0,7);controls.Children.Add(selectionLabel);
        controls.Children.Add(Button("Select all pixels",()=>{NeedImage();Array.Fill(selected,true);DrawSource();return Task.CompletedTask;}));controls.Children.Add(Button("Clear selection",()=>{Array.Clear(selected);DrawSource();return Task.CompletedTask;}));
        controls.Children.Add(Heading("2. Assign a native band"));controls.Children.Add(band);controls.Children.Add(Help("Band 0 keeps a region static. Numbered bands follow the native coat's palette ranges; assigning a band preserves image shading through indexed colors."));controls.Children.Add(Button("Assign selected pixels",Assign));controls.Children.Add(showRegions);
        controls.Children.Add(Heading("3. Preview indexed colors"));controls.Children.Add(Help("Convert once at a reference color, then change Pal and Shade to see those same indices recolor."));controls.Children.Add(template);controls.Children.Add(Row("Shade",shade));controls.Children.Add(shadeLabel);controls.Children.Add(Button("Convert / update preview",ConvertPreview,true));resultLabel.Margin=new Thickness(0,8,0,0);controls.Children.Add(resultLabel);
        controls.Children.Add(new Expander{Header="Preset and export",Margin=new Thickness(0,14,0,0),Content=Help("Preset: native Amuli coat ClothingTable 0x100001A1, base palette 0x0400007E. An optional explicit setup root enables native clothing-table binding. With no setup, export creates an image-only project plus binding guidance. Source files and DATs stay unchanged. Build DAT copies separately after reviewing the project.")});
        var images=new Grid();images.ColumnDefinitions.Add(new ColumnDefinition());images.ColumnDefinitions.Add(new ColumnDefinition());Grid.SetColumn(images,1);main.Children.Add(images);images.Children.Add(ImagePanel("Source / region selection",sourceView));var rp=ImagePanel("Native indexed preview",previewView);Grid.SetColumn(rp,1);images.Children.Add(rp);
        sourceView.MouseLeftButtonDown+=async(_,e)=>await Guard(()=>SelectAt(e));showRegions.Checked+=(_,_)=>DrawSource();showRegions.Unchecked+=(_,_)=>DrawSource();
        template.SelectionChanged+=(_,_)=>ScheduleRecolor();shade.ValueChanged+=(_,_)=>{shadeLabel.Text=shade.Value.ToString("0.000",CultureInfo.InvariantCulture);ScheduleRecolor();};
        previewTimer.Tick+=async(_,_)=>{if(busy)return;previewTimer.Stop();await Guard(Recolor);};
        Loaded+=async(_,_)=>await Guard(async()=>{await LoadPreset();initializing=false;status.Text="Amuli coat loaded. Open a PNG and assign regions.";});
        Closed+=(_,_)=>{previewTimer.Stop();previewGeneration++;};
        Closing+=(_,e)=>{if(busy){e.Cancel=true;status.Text="Wait for the current conversion or export to finish.";}};
    }
    private static TextBlock Help(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Foreground=StudioTheme.Brush("Muted"),Margin=new Thickness(0,5,0,8),FontSize=12};
    private static TextBlock Heading(string text)=>new(){Text=text,FontSize=15,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,16,0,7)};
    private static FrameworkElement Row(string text,FrameworkElement control){var p=new StackPanel();p.Children.Add(new TextBlock{Text=text,Margin=new Thickness(0,6,0,3)});p.Children.Add(control);return p;}
    private static FrameworkElement ImagePanel(string title,Image image){var p=new DockPanel{Margin=new Thickness(4,0,4,0)};var t=new TextBlock{Text=title,FontWeight=FontWeights.SemiBold,Margin=new Thickness(6,0,0,8)};DockPanel.SetDock(t,Dock.Top);p.Children.Add(t);p.Children.Add(new Border{Background=Brushes.Black,BorderBrush=StudioTheme.Brush("Border"),BorderThickness=new Thickness(1),Padding=new Thickness(5),Child=image});return p;}
    private Button Button(string text,Func<Task> action,bool primary=false){var b=new Button{Content=text,Margin=new Thickness(0,3,6,3),Padding=new Thickness(10,7,10,7)};if(primary)b.Style=StudioTheme.PrimaryButton;b.Click+=async(_,_)=>await Guard(action);buttons.Add(b);return b;}
    private async Task Guard(Func<Task> action){if(busy)return;try{await action();}catch(Exception ex){status.Text=ex.GetBaseException().Message;MessageBox.Show(this,status.Text,"Native palette adapter",MessageBoxButton.OK,MessageBoxImage.Error);}}
    private async Task Run(Action work){busy=true;foreach(var b in buttons)b.IsEnabled=false;template.IsEnabled=shade.IsEnabled=band.IsEnabled=false;sourceView.IsHitTestVisible=false;try{await Task.Run(work);}finally{busy=false;foreach(var b in buttons)b.IsEnabled=true;template.IsEnabled=shade.IsEnabled=band.IsEnabled=true;sourceView.IsHitTestVisible=true;}}
    private void NeedImage(){if(sourceImage==null)throw new InvalidOperationException("Open a PNG first.");}
    private async Task LoadPreset(){PaletteAdapterPreset? loaded=null;await Run(()=>{using var e=new Engine(sourceDirectory);loaded=PaletteAdapter.LoadPreset(e);});preset=loaded!;band.ItemsSource=new[]{new BandChoice(0,"0 - Static colors")}.Concat(preset.Bands.Select(b=>new BandChoice(b.Index,$"{b.Index} - {b.Name} ({b.Offset}..{b.Offset+b.Count-1})"))).ToArray();band.SelectedIndex=1;template.ItemsSource=preset.Templates.Select(t=>new TemplateChoice(t.Id,$"{t.Id} - {t.Name}")).ToArray();template.SelectedItem=template.Items.Cast<TemplateChoice>().FirstOrDefault(t=>t.Id==14)??template.Items[0];}
    private async Task OpenImage(){var dialog=new Microsoft.Win32.OpenFileDialog{Title="Choose opaque source PNG",Filter="PNG images|*.png"};if(dialog.ShowDialog(this)!=true)return;PixelImage? image=null;await Run(()=>image=PixelImage.LoadPng(dialog.FileName));if(image!.Width>2048||image.Height>2048||(image.Width&(image.Width-1))!=0||(image.Height&(image.Height-1))!=0)throw new InvalidDataException("Use power-of-two PNG dimensions up to 2048 pixels.");if(image.Bgra.Where((_,i)=>i%4==3).Any(a=>a!=255))throw new InvalidDataException("The palette adapter requires an opaque source image. Alpha is never silently flattened.");sourceImage=image;imagePath=Path.GetFullPath(dialog.FileName);regions=new byte[image.Width*image.Height];selected=new bool[regions.Length];undo.Clear();redo.Clear();converted=null;previewView.Source=null;imageLabel.Text=$"{Path.GetFileName(imagePath)} - {image.Width} x {image.Height}";imageLabel.ToolTip=imagePath;DrawSource();status.Text="Image loaded. Click a color family and assign a band.";}
    private async Task SelectAt(MouseButtonEventArgs e){NeedImage();if(preset==null)return;var p=e.GetPosition(sourceView);var mapped=MapToPixel(p.X,p.Y,sourceView.ActualWidth,sourceView.ActualHeight,sourceImage!.Width,sourceImage.Height);if(mapped==null)return;bool[]? next=null;int tol=(int)tolerance.Value;bool subtract=Keyboard.Modifiers.HasFlag(ModifierKeys.Control),add=allSimilar.IsChecked==true||Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);await Run(()=>next=PaletteAdapter.SelectSimilar(sourceImage,mapped.Value.X,mapped.Value.Y,tol));for(int i=0;i<selected.Length;i++)selected[i]=subtract?selected[i]&&!next![i]:add?selected[i]||next![i]:next![i];DrawSource();}
    internal static (int X,int Y)? MapToPixel(double x,double y,double viewWidth,double viewHeight,int width,int height){if(viewWidth<=0||viewHeight<=0)return null;double scale=Math.Min(viewWidth/width,viewHeight/height),left=(viewWidth-width*scale)/2,top=(viewHeight-height*scale)/2;x=(x-left)/scale;y=(y-top)/scale;if(x<0||y<0||x>=width||y>=height)return null;return((int)x,(int)y);}
    private void Remember(){undo.Push((byte[])regions.Clone());redo.Clear();}
    private void Changed(){converted=null;previewGeneration++;DrawSource();previewView.Source=null;resultLabel.Text="Region map changed. Convert to update the indexed preview.";}
    private Task Assign(){NeedImage();if(band.SelectedItem is not BandChoice choice)throw new InvalidOperationException("Choose a band.");if(!selected.Any(v=>v))throw new InvalidOperationException("Select some pixels first.");Remember();PaletteAdapter.AssignSelection(regions,selected,choice.Index);Changed();status.Text=$"Assigned {selected.Count(v=>v):N0} pixels to {choice.Label}.";return Task.CompletedTask;}
    private void Undo(){if(undo.Count==0)return;redo.Push((byte[])regions.Clone());regions=undo.Pop();Changed();}
    private void Redo(){if(redo.Count==0)return;undo.Push((byte[])regions.Clone());regions=redo.Pop();Changed();}
    private async Task ImportMask(){NeedImage();var d=new Microsoft.Win32.OpenFileDialog{Title="Import region IDs (0..8)",Filter="Region maps|*.png;*.bin|PNG mask|*.png|Raw uint8 mask|*.bin"};if(d.ShowDialog(this)!=true)return;byte[]? next=null;await Run(()=>next=ReadRegionMap(d.FileName,sourceImage!.Width,sourceImage.Height));var valid=preset!.Bands.Select(b=>b.Index).Append((byte)0).ToHashSet();if(next!.Any(v=>!valid.Contains(v)))throw new InvalidDataException("Mask contains a band that is absent from this preset.");Remember();regions=next!;Changed();status.Text="Region mask imported; image pixels are unchanged.";}
    internal static byte[] ReadRegionMap(string path,int width,int height){if(Path.GetExtension(path).Equals(".bin",StringComparison.OrdinalIgnoreCase)){var b=File.ReadAllBytes(path);if(b.Length!=checked(width*height))throw new InvalidDataException("Raw mask must contain exactly width x height uint8 IDs, top-left row-major.");return b;}var p=PixelImage.LoadPng(path);if(p.Width!=width||p.Height!=height)throw new InvalidDataException("Mask dimensions must match the source image.");var map=new byte[width*height];for(int i=0;i<map.Length;i++){int o=i*4;if(p.Bgra[o]!=p.Bgra[o+1]||p.Bgra[o]!=p.Bgra[o+2]||p.Bgra[o+3]!=255)throw new InvalidDataException("PNG mask must be opaque grayscale with literal band IDs 0..8.");map[i]=p.Bgra[o];}return map;}
    private Task ExportMask(){NeedImage();var d=new Microsoft.Win32.SaveFileDialog{Title="Export region mask",Filter="PNG region IDs|*.png|Raw uint8 IDs|*.bin",FileName="palette-regions.png"};if(d.ShowDialog(this)!=true)return Task.CompletedTask;SaveRegionMap(d.FileName,sourceImage!.Width,sourceImage.Height,regions);status.Text="Region map exported; 0 means static and numbered values identify native bands.";return Task.CompletedTask;}
    internal static void SaveRegionMap(string path,int width,int height,byte[] map){if(map.Length!=checked(width*height))throw new InvalidDataException("Region map length differs from image dimensions.");if(Path.GetExtension(path).Equals(".bin",StringComparison.OrdinalIgnoreCase)){File.WriteAllBytes(path,map);return;}var b=new byte[map.Length*4];for(int i=0;i<map.Length;i++){b[i*4]=b[i*4+1]=b[i*4+2]=map[i];b[i*4+3]=255;}new PixelImage(width,height,b).SavePng(path);}
    private uint SelectedTemplate=>(template.SelectedItem as TemplateChoice)?.Id??14;
    private async Task ConvertPreview(){NeedImage();if(preset==null)throw new InvalidOperationException("Preset is still loading.");var image=sourceImage!;var map=(byte[])regions.Clone();uint pal=SelectedTemplate;double sh=shade.Value;PaletteAdapterResult? result=null;await Run(()=>{using var e=new Engine(sourceDirectory);result=PaletteAdapter.Convert(e,preset,image,map,pal,sh);});converted=result!;SetBitmap(previewView,result!.Preview);resultLabel.Text=$"Indexed image - Pal {pal}, Shade {sh:0.000}. Mean color error: {result.MeanError:0.00}.";status.Text="Same native indices now preview across PaletteTemplate and Shade choices.";}
    private void ScheduleRecolor(){if(initializing||converted==null)return;previewGeneration++;previewTimer.Stop();previewTimer.Start();}
    private async Task Recolor(){if(converted==null||preset==null||sourceImage==null)return;int generation=previewGeneration;var indices=converted.Indices;uint pal=SelectedTemplate;double sh=shade.Value;PixelImage? px=null;await Run(()=>{using var e=new Engine(sourceDirectory);var palette=PaletteAdapter.ResolvePalette(e,preset,pal,sh);px=DecodeIndex16(indices,sourceImage.Width,sourceImage.Height,palette);});if(generation!=previewGeneration)return;SetBitmap(previewView,px!);resultLabel.Text=$"Same indexed image - Pal {pal}, Shade {sh:0.000}.";}
    internal static PixelImage DecodeIndex16(byte[] indices,int width,int height,Palette palette){if(indices.Length!=checked(width*height*2))throw new InvalidDataException("Expected little-endian INDEX16 image bytes.");var b=new byte[width*height*4];for(int i=0;i<width*height;i++){int id=indices[i*2]|indices[i*2+1]<<8;if(id>=palette.Colors.Count)throw new InvalidDataException("Indexed pixel exceeds resolved palette.");var c=palette.Colors[id];b[i*4]=c.Blue;b[i*4+1]=c.Green;b[i*4+2]=c.Red;b[i*4+3]=c.Alpha;}return new PixelImage(width,height,b);}
    private async Task ExportProject(){NeedImage();if(preset==null||imagePath==null)throw new InvalidOperationException("Preset and source image are required.");if(converted==null)throw new InvalidOperationException("Convert / update the indexed preview before exporting.");uint image=JsonFiles.Id(targetId.Text);if(image>>24!=6)throw new InvalidDataException("Target image must be an existing 0x06 RenderSurface ID.");uint? setup=string.IsNullOrWhiteSpace(targetSetup.Text)?null:JsonFiles.Id(targetSetup.Text);if(setup.HasValue&&setup.Value>>24!=2)throw new InvalidDataException("Setup root must be a 0x02 Setup ID, or empty for an image-only project.");var dialog=new Microsoft.Win32.OpenFolderDialog{Title="Choose a parent folder for a NEW palette project"};if(dialog.ShowDialog(this)!=true)return;string folder=Path.Combine(dialog.FolderName,"AC-Palette-"+DateTime.Now.ToString("yyyyMMdd-HHmmss"));if(Directory.Exists(folder))throw new IOException("Generated project folder already exists. Choose another parent or retry.");uint pal=SelectedTemplate;double sh=shade.Value;var map=(byte[])regions.Clone();object? report=null;var reviewed=converted;await Run(()=>report=PaletteAdapter.ApplyToProject(sourceDirectory,folder,image,imagePath,map,pal,sh,reviewed,setup));ProjectFolder=folder;status.Text="Isolated project exported: "+folder;resultLabel.Text="Review the project, then build separate DAT copies in Studio.";MessageBox.Show(this,"Palette project exported to:\n"+folder,"Native palette adapter",MessageBoxButton.OK,MessageBoxImage.Information);}
    private void DrawSource(){if(sourceImage==null)return;var b=(byte[])sourceImage.Bgra.Clone();Color[] colors=[Colors.Transparent,Colors.OrangeRed,Colors.Gold,Colors.LimeGreen,Colors.DeepSkyBlue,Colors.MediumPurple,Colors.HotPink,Colors.Turquoise,Colors.SandyBrown];for(int i=0;i<regions.Length;i++){int o=i*4;if(showRegions.IsChecked==true&&regions[i]>0){var c=colors[Math.Min(regions[i],(byte)8)];b[o]=(byte)((b[o]*2+c.B)/3);b[o+1]=(byte)((b[o+1]*2+c.G)/3);b[o+2]=(byte)((b[o+2]*2+c.R)/3);}if(selected[i]){b[o]=(byte)((b[o]+255)/2);b[o+1]=(byte)((b[o+1]+255)/2);b[o+2]=(byte)(b[o+2]/2);}}SetBitmap(sourceView,new PixelImage(sourceImage.Width,sourceImage.Height,b));selectionLabel.Text=$"Selected {selected.Count(v=>v):N0} / {selected.Length:N0} pixels";}
    private static void SetBitmap(Image image,PixelImage p){var bitmap=BitmapSource.Create(p.Width,p.Height,96,96,PixelFormats.Bgra32,null,p.Bgra,p.Width*4);bitmap.Freeze();image.Source=bitmap;}
    public static IReadOnlyList<string> VerifyInputWorkflow(string newFolder)
    {
        if(Directory.Exists(newFolder))throw new IOException("Choose a new UI verification folder.");Directory.CreateDirectory(newFolder);var checks=new List<string>();
        void Check(bool value,string text){if(!value)throw new InvalidDataException(text);checks.Add(text);}
        Check(MapToPixel(200,100,400,200,100,100)==(50,50),"Image clicks account for Uniform letterboxing");
        Check(MapToPixel(50,100,400,200,100,100)==null,"Letterbox padding cannot select image pixels");
        Check(MapToPixel(100,0,400,200,100,100)==(0,0),"Top-left source pixel maps without mirroring");
        Check(MapToPixel(299.9,199.9,400,200,100,100)==(99,99),"Bottom-right source pixel maps without off-by-one overflow");
        byte[] map=[0,1,2,3,4,5,6,7,8,0,8,1];string png=Path.Combine(newFolder,"region-ids.png"),raw=Path.Combine(newFolder,"region-ids.bin");SaveRegionMap(png,4,3,map);SaveRegionMap(raw,4,3,map);
        Check(ReadRegionMap(png,4,3).SequenceEqual(map),"PNG masks preserve literal 0..8 IDs and top-left row order");Check(ReadRegionMap(raw,4,3).SequenceEqual(map),"Raw masks preserve literal IDs and top-left row order");
        bool failed=false;try{ReadRegionMap(raw,3,3);}catch(InvalidDataException){failed=true;}Check(failed,"Incorrect raw mask length is rejected before assignment");
        failed=false;try{ReadRegionMap(png,3,4);}catch(InvalidDataException){failed=true;}Check(failed,"Incorrect PNG mask dimensions are rejected");
        var p=new PixelImage(1,1,[0,1,0,255]);string color=Path.Combine(newFolder,"not-grayscale.png");p.SavePng(color);failed=false;try{ReadRegionMap(color,1,1);}catch(InvalidDataException){failed=true;}Check(failed,"Colored mask pixels cannot silently become region IDs");
        p=new PixelImage(1,1,[1,1,1,128]);string transparent=Path.Combine(newFolder,"not-opaque.png");p.SavePng(transparent);failed=false;try{ReadRegionMap(transparent,1,1);}catch(InvalidDataException){failed=true;}Check(failed,"Transparent mask pixels are rejected");
        var palette=new Palette{Colors=[new(){Alpha=255,Red=11,Green=22,Blue=33},new(){Alpha=255,Red=44,Green=55,Blue=66}]};var decoded=DecodeIndex16([1,0,0,0],2,1,palette);Check(decoded.Bgra.SequenceEqual(new byte[]{66,55,44,255,33,22,11,255}),"Preview decodes the same little-endian INDEX16 bytes against the chosen palette");
        failed=false;try{DecodeIndex16([2,0],1,1,palette);}catch(InvalidDataException){failed=true;}Check(failed,"Out-of-range native palette indices are rejected");return checks;
    }
}




