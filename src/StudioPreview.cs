using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Types;
using DBObj = DatReaderWriter.Types.DBObj;
using Animation = DatReaderWriter.DBObjs.Animation;
using Palette = DatReaderWriter.DBObjs.Palette;

namespace ACAssetTool;

/// <summary>Display-only source data. Playback never executes animation hooks or mutates DATs.</summary>
public sealed class StudioPreview
{
    public Model3DGroup Model { get; }=new();
    public Setup? Rig { get; private set; }
    public Animation? Clip { get; private set; }
    public int FrameCount=>Clip?.PartFrames.Count??1;
    public string Description { get; private set; }="";
    private readonly List<Model3DGroup> parts=[];

    public static StudioPreview Load(Engine engine,DBObj obj,uint? bindSetup=null,IReadOnlyDictionary<uint,DBObj>? staged=null)
    {
        var result=new StudioPreview();
        result.Model.Children.Add(new AmbientLight(Color.FromRgb(100,100,100)));
        result.Model.Children.Add(new DirectionalLight(Colors.White,new Vector3D(-1,-1,-2)));
        var replacements=new Dictionary<uint,CloObjectEffect>();
        switch(obj)
        {
            case Setup setup:result.Rig=setup;result.Clip=setup.DefaultAnimation.DataId!=0?Resolve<Animation>(engine,setup.DefaultAnimation,staged):null;break;
            case Animation clip:
                result.Clip=clip;
                if(bindSetup.HasValue)result.Rig=Resolve<Setup>(engine,bindSetup.Value,staged)??throw new InvalidDataException("The preview setup ID was not found.");
                break;
            case ClothingTable clothing:
                var body=bindSetup.HasValue
                    ?clothing.ClothingBaseEffects.FirstOrDefault(row=>row.Key.DataId==bindSetup.Value)
                    :clothing.ClothingBaseEffects.FirstOrDefault();
                if(bindSetup.HasValue && body.Key==null)
                    throw new InvalidDataException($"This clothing table has no route for setup {bindSetup.Value:X8}.");
                if(body.Key!=null)
                {
                    result.Rig=Resolve<Setup>(engine,body.Key,staged);
                    foreach(var p in body.Value.CloObjectEffects)replacements[p.Index]=p;
                }
                break;
        }
        if(result.Rig!=null)
        {
            if(result.Clip!=null&&result.Clip.NumParts!=result.Rig.Parts.Count)
            {
                if(obj is Animation)throw new InvalidDataException($"Clip has {result.Clip.NumParts} parts; preview setup has {result.Rig.Parts.Count}. Bind a compatible setup.");
                result.Clip=null; // Some unchanged retail setups have a legacy default clip with a different part count.
            }
            for(int i=0;i<result.Rig.Parts.Count;i++)
            {
                var replacement=replacements.GetValueOrDefault((uint)i);
                uint meshId=replacement!=null&&replacement.ModelId.DataId!=0?replacement.ModelId.DataId:result.Rig.Parts[i].DataId;
                var part=CreateMesh(engine,Resolve<GfxObj>(engine,meshId,staged),replacement,staged);
                result.parts.Add(part);result.Model.Children.Add(part);
            }
            result.Description=$"Setup {result.Rig.Id:X8} · {result.parts.Count} rigid parts"+(result.Clip==null?" · placement pose":$" · clip {result.Clip.Id:X8} · {result.FrameCount} stored frames");
        }
        else if(obj is GfxObj mesh)
        {
            var part=CreateMesh(engine,mesh,null,staged);result.parts.Add(part);result.Model.Children.Add(part);
            result.Description=$"Rigid mesh {mesh.Id:X8} · {mesh.Polygons.Count} polygons";
        }
        else if(obj is Animation a)result.Description=$"Clip {a.Id:X8} · {a.NumParts} parts · {a.PartFrames.Count} frames. Enter a compatible Setup ID and click Bind setup.";
        else result.Description="Select a mesh, setup, clothing table, or animation to preview geometry.";
        result.SetFrame(0);return result;
    }
    public void SetFrame(int frame)
    {
        if(Rig==null)return;
        var transforms=RigAnimationEditing.BuildPose(Rig,Clip,Math.Clamp(frame,0,Math.Max(0,FrameCount-1)));
        SetPose(transforms);
    }
    internal void SetPose(IReadOnlyList<Matrix4x4> transforms)
    {
        for(int i=0;i<parts.Count&&i<transforms.Count;i++)parts[i].Transform=new MatrixTransform3D(ToMatrix(transforms[i]));
    }
    internal int PartFromHit(Model3D model) => parts.FindIndex(part=>part==model || part.Children.Contains(model));
    private static Matrix3D ToMatrix(Matrix4x4 m)=>new(m.M11,m.M12,m.M13,m.M14,m.M21,m.M22,m.M23,m.M24,m.M31,m.M32,m.M33,m.M34,m.M41,m.M42,m.M43,m.M44);
    private static Model3DGroup CreateMesh(Engine engine,GfxObj? mesh,CloObjectEffect? clothing,IReadOnlyDictionary<uint,DBObj>? staged=null)
    {
        var result=new Model3DGroup();if(mesh==null)return result;
        var slots=new Dictionary<int,MeshGeometry3D>();
        foreach(var polygon in mesh.Polygons.Values)
        {
            bool useBack=polygon.Stippling.HasFlag(StipplingType.NoPos);
            int slot=useBack?polygon.NegSurface:polygon.PosSurface;
            if(slot<0||slot>=mesh.Surfaces.Count)continue;
            if(!slots.TryGetValue(slot,out var geometry)){geometry=new MeshGeometry3D();slots.Add(slot,geometry);}
            var order=Enumerable.Range(0,polygon.VertexIds.Count).ToArray();if(useBack)Array.Reverse(order);
            int first=geometry.Positions.Count;
            foreach(int corner in order)
            {
                var vertex=mesh.VertexArray.Vertices[unchecked((ushort)polygon.VertexIds[corner])];
                var p=vertex.Origin;var n=useBack?-vertex.Normal:vertex.Normal;
                geometry.Positions.Add(new Point3D(p.X,p.Y,p.Z));geometry.Normals.Add(new Vector3D(n.X,n.Y,n.Z));
                var indices=useBack?polygon.NegUVIndices:polygon.PosUVIndices;
                var uv=corner<indices.Count&&indices[corner]<vertex.UVs.Count?vertex.UVs[indices[corner]]:new Vec2Duv();
                geometry.TextureCoordinates.Add(new System.Windows.Point(uv.U,uv.V));
            }
            for(int k=1;k<order.Length-1;k++){geometry.TriangleIndices.Add(first);geometry.TriangleIndices.Add(first+k);geometry.TriangleIndices.Add(first+k+1);}
        }
        foreach(var pair in slots)
        {
            pair.Value.Freeze();var surface=Resolve<Surface>(engine,mesh.Surfaces[pair.Key],staged);
            var material=MakeMaterial(engine,surface,clothing,staged);material.Freeze();
            var model=new GeometryModel3D(pair.Value,material){BackMaterial=material};model.Freeze();result.Children.Add(model);
        }
        return result;
    }
    /// <summary>Display-only native material for separate authoring previews.</summary>
    public static Material MaterialForSurface(Engine engine,uint surfaceId,IReadOnlyDictionary<uint,DBObj>? staged=null,uint? textureOverride=null)
    {
        var surface=Resolve<Surface>(engine,surfaceId,staged);
        var effect=surface!=null&&textureOverride.HasValue&&textureOverride.Value!=surface.OrigTextureId?new CloObjectEffect{CloTextureEffects=[new(){OldTexture=surface.OrigTextureId,NewTexture=textureOverride.Value}]}:null;
        return MakeMaterial(engine,surface,effect,staged);
    }
    private static Material MakeMaterial(Engine engine,Surface? surface,CloObjectEffect? clothing,IReadOnlyDictionary<uint,DBObj>? staged=null)
    {
        if(surface==null)return new DiffuseMaterial(Brushes.LightSteelBlue);
        uint texture=surface.OrigTextureId;
        if(clothing!=null)
        {
            var replacement=clothing.CloTextureEffects.FirstOrDefault(t=>t.OldTexture.DataId==texture);
            if(replacement!=null)texture=replacement.NewTexture;
        }
        Brush brush;
        if(texture!=0)
        {
            var data=Resolve<SurfaceTexture>(engine,texture,staged);
            var image=data?.Textures.Select(t=>Resolve<RenderSurface>(engine,t,staged)).Where(t=>t!=null).OrderByDescending(t=>(long)t!.Width*t.Height).FirstOrDefault();
            if(image!=null)
            {
                try{brush=new ImageBrush(TextureBitmap(engine,image,surface.OrigPaletteId,staged)){TileMode=TileMode.Tile,ViewportUnits=BrushMappingMode.Absolute,Viewport=new System.Windows.Rect(0,0,1,1)};}
                catch{brush=Brushes.LightSteelBlue;}
            }
            else brush=Brushes.LightSteelBlue;
        }
        else
        {
            var c=surface.ColorValue;brush=new SolidColorBrush(Color.FromArgb(c.Alpha,c.Red,c.Green,c.Blue));
        }
        brush=brush.Clone();brush.Opacity=Math.Clamp(1-surface.Translucency,0,1);brush.Freeze();return new DiffuseMaterial(brush);
    }
    private static T? Resolve<T>(Engine engine,uint id,IReadOnlyDictionary<uint,DBObj>? staged) where T:DBObj=>staged!=null&&staged.TryGetValue(id,out var value)?value as T:engine.Dats.Get<T>(id);
    public static BitmapSource TextureBitmap(Engine engine,RenderSurface surface,uint palette=0,IReadOnlyDictionary<uint,DBObj>? staged=null)
    {
        var path=Path.Combine(Path.GetTempPath(),"acdatstudio-"+Guid.NewGuid().ToString("N")+".png");
        try
        {
            var paletteId=palette==0?surface.DefaultPaletteId:palette;
            var resolved=staged!=null&&staged.TryGetValue(paletteId,out var value)?value as Palette:null;
            Textures.Export(surface,engine.Dats,path,palette,resolved);
            using var stream=File.OpenRead(path);var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.StreamSource=stream;bitmap.EndInit();bitmap.Freeze();return bitmap;
        }
        finally{if(File.Exists(path))File.Delete(path);}
    }
}
