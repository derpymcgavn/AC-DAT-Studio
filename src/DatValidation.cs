using System.Numerics;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Types;

namespace ACAssetTool;

public static class DatValidation
{
    public static void Validate(DBObj obj,DBObj? original=null)
    {
        // Preserve byte-equivalent retail records, including quirks in legacy data.
        if(original?.GetType()==obj.GetType()&&Engine.Pack(original).SequenceEqual(Engine.Pack(obj)))return;
        if(obj is RenderSurface texture)
        {
            if(texture.Width is <1 or >8192||texture.Height is <1 or >8192)throw new InvalidDataException("Texture dimensions must be 1–8192 pixels.");
            long pixels=(long)texture.Width*texture.Height;
            long? expected=texture.Format switch
            {
                PixelFormat.PFID_P8 or PixelFormat.PFID_A8 or PixelFormat.PFID_L8 or PixelFormat.PFID_CUSTOM_LSCAPE_ALPHA=>pixels,
                PixelFormat.PFID_INDEX16 or PixelFormat.PFID_R5G6B5 or PixelFormat.PFID_A4R4G4B4 or PixelFormat.PFID_A1R5G5B5 or PixelFormat.PFID_X1R5G5B5=>pixels*2,
                PixelFormat.PFID_R8G8B8 or PixelFormat.PFID_CUSTOM_B8G8R8 or PixelFormat.PFID_CUSTOM_LSCAPE_R8G8B8=>pixels*3,
                PixelFormat.PFID_A8R8G8B8 or PixelFormat.PFID_X8R8G8B8 or PixelFormat.PFID_A8B8G8R8 or PixelFormat.PFID_X8B8G8R8=>pixels*4,
                PixelFormat.PFID_DXT1=>((texture.Width+3L)/4)*((texture.Height+3L)/4)*8,
                PixelFormat.PFID_DXT3 or PixelFormat.PFID_DXT5=>((texture.Width+3L)/4)*((texture.Height+3L)/4)*16,
                PixelFormat.PFID_CUSTOM_RAW_JPEG=>null,
                _=>throw new InvalidDataException($"Structured edits of pixel format {texture.Format} need a specialist encoder. Use the PNG texture workflow or an intentional raw replacement.")
            };
            if(expected.HasValue&&texture.SourceData.LongLength!=expected.Value)throw new InvalidDataException($"Texture dimensions/format need {expected.Value} bytes but SourceData has {texture.SourceData.LongLength}.");
            if(texture.SourceData.Length==0)throw new InvalidDataException("Texture data is empty.");
        }
        if(obj is LandBlock land&&(land.Height.Length!=81||land.Terrain.Length!=81))throw new InvalidDataException("A landblock must have 81 terrain and height entries.");
        if(obj is GfxObj mesh)
        {
            if(mesh.VertexArray==null)throw new InvalidDataException("Mesh vertex array is missing.");
            foreach(var vertex in mesh.VertexArray.Vertices.Values)
            {
                Finite(vertex.Origin);Finite(vertex.Normal);
                foreach(var uv in vertex.UVs)if(!float.IsFinite(uv.U)||!float.IsFinite(uv.V))throw new InvalidDataException("Mesh UVs must be finite.");
            }
            foreach(var polygon in mesh.Polygons.Values.Concat(mesh.PhysicsPolygons.Values))
            {
                if(polygon.VertexIds.Count is <3 or >255)throw new InvalidDataException("Mesh polygons need 3–255 vertices.");
                foreach(var id in polygon.VertexIds)if(!mesh.VertexArray.Vertices.ContainsKey(unchecked((ushort)id)))throw new InvalidDataException($"Mesh polygon references missing vertex {unchecked((ushort)id)}.");
            }
            foreach(var polygon in mesh.Polygons.Values)
            {
                void Side(short material,List<byte> uvs)
                {
                    if(material<0||material>=mesh.Surfaces.Count)throw new InvalidDataException("Mesh polygon material index is out of range.");
                    if(uvs.Count!=polygon.VertexIds.Count)throw new InvalidDataException("Mesh polygon UV index count does not match its corners.");
                    for(int i=0;i<uvs.Count;i++)if(uvs[i]>=mesh.VertexArray.Vertices[unchecked((ushort)polygon.VertexIds[i])].UVs.Count)throw new InvalidDataException("Mesh polygon UV index is out of range.");
                }
                if(!polygon.Stippling.HasFlag(StipplingType.NoPos))Side(polygon.PosSurface,polygon.PosUVIndices);
                if(polygon.SidesType==CullMode.Clockwise&&!polygon.Stippling.HasFlag(StipplingType.NoNeg))Side(polygon.NegSurface,polygon.NegUVIndices);
            }
            if(mesh.Flags.HasFlag(GfxObjFlags.HasDrawing))ValidateDrawing(mesh.DrawingBSP?.Root,mesh.Polygons,new HashSet<DrawingBSPNode>(),0);
            if(mesh.Flags.HasFlag(GfxObjFlags.HasPhysics))ValidatePhysics(mesh.PhysicsBSP?.Root,mesh.PhysicsPolygons,new HashSet<PhysicsBSPNode>(),0);
        }
    }
    private static void Finite(Vector3 value){if(!float.IsFinite(value.X)||!float.IsFinite(value.Y)||!float.IsFinite(value.Z))throw new InvalidDataException("Mesh coordinates/normals must be finite.");}
    private static void ValidateDrawing(DrawingBSPNode? node,Dictionary<ushort,Polygon> polygons,HashSet<DrawingBSPNode> seen,int depth)
    {
        if(node==null)throw new InvalidDataException("Drawing BSP root/child is missing.");
        if(depth>512||!seen.Add(node))throw new InvalidDataException("Drawing BSP is cyclic or too deep.");
        foreach(var id in node.Polygons)if(!polygons.ContainsKey(id))throw new InvalidDataException($"Drawing BSP references missing polygon {id}.");
        if(node.PosNode!=null)ValidateDrawing(node.PosNode,polygons,seen,depth+1);
        if(node.NegNode!=null)ValidateDrawing(node.NegNode,polygons,seen,depth+1);
    }
    private static void ValidatePhysics(PhysicsBSPNode? node,Dictionary<ushort,Polygon> polygons,HashSet<PhysicsBSPNode> seen,int depth)
    {
        if(node==null||depth>512||!seen.Add(node))throw new InvalidDataException("Physics BSP is missing, cyclic, or too deep.");
        foreach(var id in node.Polygons)if(!polygons.ContainsKey(id))throw new InvalidDataException($"Physics BSP references missing polygon {id}.");
        if(node.PosNode!=null)ValidatePhysics(node.PosNode,polygons,seen,depth+1);
        if(node.NegNode!=null)ValidatePhysics(node.NegNode,polygons,seen,depth+1);
    }
}
