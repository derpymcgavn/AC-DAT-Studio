using System.Numerics;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Types;

namespace ACAssetTool;

/// <summary>
/// An invisible rigid slot still needs a native drawing sphere: retail visits it
/// before deciding whether zero polygons can produce a render batch.
/// This is only the generated hidden-slot representation, never a retail rewrite.
/// </summary>
public static class SafeHiddenMesh
{
    public const float BoundsRadius=0.001f;
    public static void Apply(GfxObj mesh)
    {
        mesh.Flags=GfxObjFlags.HasDrawing;
        mesh.Surfaces=[];
        mesh.VertexArray=new VertexArray {VertexType=VertexType.CSWVertexType};
        mesh.Polygons=[];
        mesh.PhysicsPolygons=[];
        mesh.PhysicsBSP=null!;
        mesh.DIDDegrade=0;
        mesh.SortCenter=Vector3.Zero;
        mesh.DrawingBSP=new DrawingBSPTree {Root=new DrawingBSPNode
        {
            Type=(BSPNodeType)0x4270496E,
            SplittingPlane=new Plane(Vector3.UnitZ,0),
            BoundingSphere=new Sphere {Origin=Vector3.Zero,Radius=BoundsRadius}
        }};
        Validate(mesh);
    }
    public static void Validate(GfxObj mesh)
    {
        var root=mesh.DrawingBSP?.Root;
        if(mesh.Flags!=GfxObjFlags.HasDrawing||mesh.VertexArray?.VertexType!=VertexType.CSWVertexType||mesh.VertexArray.Vertices.Count!=0||mesh.Surfaces.Count!=0||mesh.Polygons.Count!=0||mesh.PhysicsPolygons.Count!=0||mesh.PhysicsBSP!=null||mesh.DIDDegrade!=0||mesh.SortCenter!=Vector3.Zero
            ||root==null||(uint)root.Type!=0x4270496E||root.PosNode!=null||root.NegNode!=null||root.Polygons.Count!=0||root.Portals.Count!=0||root.SplittingPlane.Normal!=Vector3.UnitZ||root.SplittingPlane.D!=0||root.BoundingSphere==null||root.BoundingSphere.Origin!=Vector3.Zero||root.BoundingSphere.Radius!=BoundsRadius)
            throw new InvalidDataException("Generated hidden slots require an empty native drawing terminal with a finite bounding sphere.");
    }
}
