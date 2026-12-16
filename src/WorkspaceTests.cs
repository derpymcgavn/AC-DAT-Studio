using System.Numerics;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Types;
using Quaternion=System.Numerics.Quaternion;
using Animation=DatReaderWriter.DBObjs.Animation;
using DBObj=DatReaderWriter.Types.DBObj;
using Frame=DatReaderWriter.Types.Frame;

namespace ACAssetTool;

/// <summary>Focused UI/cache checks; no DAT builds or source writes.</summary>
public static class WorkspaceTests
{
    public static IReadOnlyList<string> Run(string source,string folder)
    {
        if(Directory.Exists(folder))throw new IOException("Choose a new workspace-verification folder.");
        Directory.CreateDirectory(folder);var checks=new List<string>();
        checks.AddRange(RunTheme());checks.AddRange(RunRenderCache());checks.AddRange(RunGeneralAssets(source));checks.AddRange(MainWindow.VerifyWorkspace(source));
        JsonFiles.Write(Path.Combine(folder,"workspace-test-results.json"),new {Passed=true,Checks=checks,DatBuilds=0});
        return checks;
    }
    public static IReadOnlyList<string> RunGeneralAssets(string source)
    {
        var checks=new List<string>();var view=new AnimatedParticlePreview();
        void Check(bool value,string label){if(!value)throw new InvalidDataException("Workspace verification failed: "+label);checks.Add(label);}
        try
        {
            using(var engine=new Engine(source))
            {
                var objects=new Dictionary<uint,DBObj>();var mesh=(GfxObj)engine.Read(0x01000051);view.ConfigureAsset(engine,objects,mesh);
                Check(view.HasVisualAsset&&view.DisplayedAssetId==mesh.Id&&view.DisplayedSetupId==null,"The permanent viewport displays a standalone source mesh");
                long revision=view.SceneRevision;var palette=engine.Read(engine.List("palette").First());view.ConfigureAsset(engine,objects,palette);
                Check(view.SceneRevision==revision&&view.DisplayedAssetId==mesh.Id&&view.HasVisualAsset,"Selecting a nonvisual asset retains the current mesh scene");
                view.Visibility=Visibility.Collapsed;view.Visibility=Visibility.Visible;
                Check(view.SceneRevision==revision&&view.HasVisualAsset&&!view.IsDisposed,"Temporarily hiding the viewport retains its scene and renderer");
                var clothing=engine.List("clothing").Select(id=>(ClothingTable)engine.Read(id)).First(c=>c.ClothingBaseEffects.Count>0);
                uint body=clothing.ClothingBaseEffects.Keys.First().DataId;view.ConfigureAsset(engine,objects,clothing);
                Check(view.HasVisualAsset&&view.DisplayedAssetId==clothing.Id&&view.DisplayedSetupId==body,"A clothing table renders on its source body setup in the same permanent viewport");
                var setup=(Setup)engine.Read(body);objects[body]=setup;uint count=(uint)setup.Parts.Count;
                AnimationFrame Pose(float z)=>new(count){Frames=Enumerable.Range(0,(int)count).Select(i=>new Frame {Origin=new(0,0,i==0?z:0),Orientation=Quaternion.Identity}).ToList()};
                var clip=new Animation {Id=0x0300FFFC,NumParts=count,PartFrames=[Pose(0),Pose(0.5f)]};objects[clip.Id]=clip;
                view.ConfigureAsset(engine,objects,clip,body);view.AdvanceForVerification(0.1);
                Check(view.HasVisualAsset&&view.DisplayedAssetId==clip.Id&&view.DisplayedSetupId==body&&view.AnimationFrameCount==2,"Selecting a compatible animation displays and advances its bound setup");
                revision=view.SceneRevision;view.ConfigureAsset(engine,objects,palette);
                Check(view.SceneRevision==revision&&view.DisplayedAssetId==clip.Id&&view.AnimationFrameCount==2,"A nonvisual selection preserves the chosen animation and scene revision");
                bool rejected=false;try{view.ConfigureAsset(engine,objects,new Animation {Id=0x0300FFFB,NumParts=count+1});}catch(InvalidDataException){rejected=true;}
                Check(rejected&&view.SceneRevision==revision&&view.DisplayedAssetId==clip.Id,"An animation without a compatible binding reports the problem while retaining the previous scene");
            }
            view.AdvanceForVerification(0.2);
            Check(view.HasVisualAsset&&!view.IsDisposed,"Model and animation playback remain usable after the configuring Engine is disposed");
        }
        finally{view.Dispose();}
        Check(view.IsDisposed&&view.EmitterCount==0&&view.LiveParticleCount==0,"Closing the persistent renderer disposes its playback and live particle bindings");
        return checks;
    }
    public static IReadOnlyList<string> RunTheme()
    {
        var checks=new List<string>();var window=new Window();StudioTheme.Apply(window);
        void Check(bool value,string label){if(!value)throw new InvalidDataException("Workspace verification failed: "+label);checks.Add(label);}
        try
        {
            var combo=new ComboBox {Style=(Style)window.FindResource(typeof(ComboBox))};
            Check(combo.ItemsPanel.LoadContent() is VirtualizingStackPanel&&ScrollViewer.GetCanContentScroll(combo),"Large themed dropdowns use virtualized item panels instead of creating every row");
            var horizontal=new ScrollBar {Orientation=Orientation.Horizontal,Style=(Style)window.FindResource(typeof(ScrollBar))};
            var vertical=new ScrollBar {Orientation=Orientation.Vertical,Style=(Style)window.FindResource(typeof(ScrollBar))};
            Check(double.IsNaN(horizontal.Width)&&double.IsNaN(vertical.Height),"The themed horizontal and vertical scrollbars retain their available scrolling length");
            Check(Contrast(((SolidColorBrush)window.Foreground).Color,((SolidColorBrush)window.Background).Color)>7,"The workspace theme keeps strong foreground/background contrast");
        }
        finally{window.Close();}
        return checks;
    }
    public static IReadOnlyList<string> RunRenderCache()
    {
        var checks=new List<string>();var cache=new ParticleRenderCache();
        void Check(bool value,string label){if(!value)throw new InvalidDataException("Workspace verification failed: "+label);checks.Add(label);}
        static BitmapSource Bitmap(byte b,byte g,byte r){var image=BitmapSource.Create(1,1,96,96,PixelFormats.Bgra32,null,new byte[]{b,g,r,255},4);image.Freeze();return image;}
        var firstImage=Bitmap(40,20,255);var sprite=new ParticleSprite {Image=firstImage,Width=2,Height=4,Opacity=0.5f};
        var first=new ParticleSnapshot(1,new(1,2,3),Quaternion.Identity,2,0.5f,0,1);
        var right=new Vector3D(1,0,0);var up=new Vector3D(0,0,1);
        cache.Render(new[]{(first,sprite)},right,up);
        var model=(GeometryModel3D)cache.Models.Children[0];var mesh=(MeshGeometry3D)model.Geometry;var material=(EmissiveMaterial)model.Material;var brush=(ImageBrush)material.Brush;
        Check(cache.VisibleCount==1&&cache.CachedSpriteCount==1,"Billboard render produces one reusable visible model");
        Check(mesh.Positions[0]==new Point3D(-1,2,-1)&&mesh.Positions[2]==new Point3D(3,2,7),"Billboard positions retain source dimensions, emitter scale, and world center");
        Check(ReferenceEquals(brush.ImageSource,firstImage)&&brush.Opacity==0.25,"Particle image colors and combined source/particle opacity are preserved");
        int models=cache.CreatedModelCount,brushes=cache.CreatedBrushCount;
        var moved=first with {Position=new(2,2,3),Orientation=Quaternion.CreateFromAxisAngle(Vector3.UnitZ,MathF.PI/2)};
        cache.Render(new[]{(moved,sprite)},right,up);
        Check(ReferenceEquals(cache.Models.Children[0],model)&&cache.CreatedModelCount==models&&cache.CreatedBrushCount==brushes,"A subsequent frame reuses its geometry, material, and brush");
        Check(Distance(mesh.Positions[0],new Point3D(6,2,1))<0.00001,"Billboard roll and live world-position changes update cached vertices");
        var refreshedImage=Bitmap(255,70,30);var refreshed=new ParticleSprite {Image=refreshedImage,Width=2,Height=4,Opacity=0.75f};
        cache.Render(new[]{(moved,refreshed)},right,up);
        Check(ReferenceEquals(((ImageBrush)material.Brush).ImageSource,refreshedImage)&&material.Brush.Opacity==0.375&&cache.CreatedBrushCount==brushes,"A palette/image refresh updates the cached brush without stale colors or new brush allocation");

        var many=Enumerable.Range(0,600).Select(i=>(new ParticleSnapshot(i,new(i,0,0),Quaternion.Identity,1,1,0,1),sprite)).ToArray();
        cache.Render(many,right,up);models=cache.CreatedModelCount;brushes=cache.CreatedBrushCount;var slot0=cache.Models.Children[0];
        cache.Render(many.Reverse(),right,up);
        Check(cache.VisibleCount==600&&cache.CreatedModelCount==models&&cache.CreatedBrushCount==brushes&&ReferenceEquals(cache.Models.Children[0],slot0),"A full sorted 600-sprite frame reuses the warmed cache while preserving draw order");
        Check(Math.Abs(((MeshGeometry3D)((GeometryModel3D)cache.Models.Children[0]).Geometry).Positions[0].X-598)<0.00001,"Changing transparent draw order also updates the reused slot's particle position");
        cache.Hide();cache.Render(new[]{(first,sprite)},right,up);
        Check(cache.VisibleCount==1&&cache.CachedSpriteCount==600&&cache.CreatedModelCount==models&&cache.CreatedBrushCount==brushes,"Hiding and reducing the visible population retain the bounded reusable pool");
        cache.Render(Enumerable.Range(0,1000).Select(i=>(first with {Id=i},sprite)),right,up);
        Check(cache.VisibleCount==600&&cache.CachedSpriteCount==600,"Oversized caller input cannot grow the render pool beyond the global sprite cap");
        cache.Clear();Check(cache.VisibleCount==0&&cache.CachedSpriteCount==0&&cache.Models.Children.Count==0,"Clearing a scene releases cached geometry and bitmap references");
        return checks;
    }
    private static double Distance(Point3D a,Point3D b)=>(a-b).Length;
    private static double Contrast(Color a,Color b)
    {
        static double L(Color c){static double S(byte n){double x=n/255d;return x<=0.04045?x/12.92:Math.Pow((x+0.055)/1.055,2.4);}return S(c.R)*0.2126+S(c.G)*0.7152+S(c.B)*0.0722;}
        double x=L(a),y=L(b);return (Math.Max(x,y)+0.05)/(Math.Min(x,y)+0.05);
    }
}
