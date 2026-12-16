using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Types;

namespace ACAssetTool;

public sealed class ParticleSprite
{
    public BitmapSource? Image { get; init; }
    public float Width { get; init; }=1;
    public float Height { get; init; }=1;
    public Color Color { get; init; }=Colors.LightSteelBlue;
    public float Opacity { get; init; }=1;
    public bool Additive { get; init; }
    public bool Luminous { get; init; }
    public uint ModelId { get; init; }
    public uint SurfaceId { get; init; }
    public uint TextureId { get; init; }
    public uint ImageId { get; init; }
    public uint PaletteId { get; init; }
    public string Description { get; init; }="No drawable particle material; displaying a marker.";
}

/// <summary>Read-only sprite resolution from the exact staged objects used by a build.</summary>
public static class ParticlePreviewAssets
{
    public static ParticleSprite GetSprite(Engine engine,IReadOnlyDictionary<uint,DBObj> staged,ParticleEmitter emitter)
    {
        ParticleSprite? fallback=null;
        foreach(uint id in new uint[]{emitter.HwGfxObjId,emitter.GfxObjId}.Where(i=>i!=0).Distinct())
        {
            var mesh=Resolve<GfxObj>(engine,staged,id);if(mesh==null)continue;
            var slots=mesh.Polygons.Values.Where(p=>p.VertexIds.Count>=3)
                .Select(p=>p.Stippling.HasFlag(StipplingType.NoPos)?p.NegSurface:p.PosSurface)
                .Where(s=>s>=0&&s<mesh.Surfaces.Count).Distinct().OrderBy(s=>s==0?0:1).ToArray();
            foreach(int slot in slots)
            {
                var surface=Resolve<Surface>(engine,staged,mesh.Surfaces[slot]);if(surface==null)continue;
                var size=Measure(mesh,slot);uint textureId=surface.OrigTextureId;
                var texture=Resolve<SurfaceTexture>(engine,staged,textureId);
                var images=texture?.Textures.Select(i=>Resolve<RenderSurface>(engine,staged,i)).OfType<RenderSurface>()
                    .OrderByDescending(i=>(long)i.Width*i.Height).ToArray()??[];
                foreach(var image in images)
                {
                    try
                    {
                        var bitmap=StudioPreview.TextureBitmap(engine,image,surface.OrigPaletteId,staged);
                        return Sprite(surface,size,id,textureId,image.Id,surface.OrigPaletteId.DataId!=0?surface.OrigPaletteId.DataId:image.DefaultPaletteId,bitmap,
                            $"Mesh {id:X8}, material {slot}, image {image.Id:X8} ({image.Width} × {image.Height}); {size.Width:G4} × {size.Height:G4} AC units."+size.Note);
                    }
                    catch(Exception ex) when(ex is not OutOfMemoryException)
                    {
                        fallback??=Sprite(surface,size,id,textureId,image.Id,0,null,$"Particle image {image.Id:X8} could not be decoded: {ex.Message} Displaying a marker.");
                    }
                }
                if(textureId==0)return Sprite(surface,size,id,0,0,0,null,$"Solid particle material {surface.Id:X8}; {size.Width:G4} × {size.Height:G4} AC units."+size.Note);
                fallback??=Sprite(surface,size,id,textureId,0,0,null,$"No decodable image for particle material {surface.Id:X8}; displaying a marker."+size.Note);
            }
        }
        return fallback??new ParticleSprite();
    }

    private static ParticleSprite Sprite(Surface surface,Size size,uint model,uint texture,uint image,uint palette,BitmapSource? bitmap,string description)
    {
        var c=surface.ColorValue;
        return new ParticleSprite {
            Image=bitmap,Width=size.Width,Height=size.Height,ModelId=model,SurfaceId=surface.Id,TextureId=texture,ImageId=image,PaletteId=palette,
            Color=texture==0?Color.FromArgb(c.Alpha,c.Red,c.Green,c.Blue):Colors.White,
            Opacity=float.IsFinite(surface.Translucency)?Math.Clamp(1-surface.Translucency,0,1):1,
            Additive=surface.Type.HasFlag(SurfaceType.Additive),Luminous=surface.Type.HasFlag(SurfaceType.Luminous),Description=description
        };
    }

    private static T? Resolve<T>(Engine engine,IReadOnlyDictionary<uint,DBObj> staged,uint id) where T:DBObj
    {
        if(id==0)return null;if(staged.TryGetValue(id,out var value))return value as T;
        try{return engine.Dats.Get<T>(id);}catch(Exception ex) when(ex is not OutOfMemoryException){return null;}
    }

    private readonly record struct Size(float Width,float Height,string Note);
    private static Size Measure(GfxObj mesh,int slot)
    {
        var points=new List<(Vector3 P,Vector2 UV)>();
        foreach(var polygon in mesh.Polygons.Values)
        {
            bool back=polygon.Stippling.HasFlag(StipplingType.NoPos);
            if((back?polygon.NegSurface:polygon.PosSurface)!=slot)continue;
            var indices=back?polygon.NegUVIndices:polygon.PosUVIndices;
            for(int i=0;i<polygon.VertexIds.Count;i++)
            {
                if(!mesh.VertexArray.Vertices.TryGetValue(unchecked((ushort)polygon.VertexIds[i]),out var vertex)||!Finite(vertex.Origin))continue;
                if(i>=indices.Count||indices[i]>=vertex.UVs.Count)continue;
                var uv=vertex.UVs[indices[i]];if(!float.IsFinite(uv.U)||!float.IsFinite(uv.V))continue;
                points.Add((vertex.Origin,new Vector2(uv.U,uv.V)));
            }
        }
        // Recover the physical U/V axes, including rectangular billboards stored in any plane.
        if(points.Count>=3)
        {
            var a=points[0];
            for(int i=1;i<points.Count-1;i++)
            {
                var b=points[i];var c=points[i+1];var x=b.UV-a.UV;var y=c.UV-a.UV;float det=x.X*y.Y-y.X*x.Y;
                if(Math.Abs(det)<1e-8f)continue;
                var u=((b.P-a.P)*y.Y-(c.P-a.P)*x.Y)/det;var v=((c.P-a.P)*x.X-(b.P-a.P)*y.X)/det;
                float w=u.Length()*(points.Max(p=>p.UV.X)-points.Min(p=>p.UV.X));
                float h=v.Length()*(points.Max(p=>p.UV.Y)-points.Min(p=>p.UV.Y));
                if(Valid(w)&&Valid(h))return new(w,h,"");
            }
        }
        var positions=mesh.VertexArray.Vertices.Values.Select(v=>v.Origin).Where(Finite).ToArray();
        if(positions.Length>0)
        {
            var min=positions.Aggregate(Vector3.Min);var max=positions.Aggregate(Vector3.Max);var d=max-min;
            var sizes=new[]{d.X,d.Y,d.Z}.Where(Valid).OrderDescending().ToArray();
            if(sizes.Length>=2)return new(sizes[0],sizes[1]," Billboard size approximates the mesh bounds; UV dimensions were unavailable.");
        }
        return new(1,1," Billboard dimensions were unavailable; preview uses a 1-unit marker.");
    }
    private static bool Finite(Vector3 p)=>float.IsFinite(p.X)&&float.IsFinite(p.Y)&&float.IsFinite(p.Z);
    private static bool Valid(float n)=>float.IsFinite(n)&&n>1e-6f&&n<=1e6f;
}
