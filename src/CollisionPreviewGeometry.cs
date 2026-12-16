using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Types;

namespace ACAssetTool;

public sealed record CollisionPartOverlay(int PartIndex,Model3DGroup Geometry);

/// <summary>Wire overlays only. Native cylinders have flat ends; selection bounds do not collide.</summary>
public static class CollisionPreviewGeometry
{
    public static Model3DGroup Build(SetupCollisionEdit edit,bool showSelection=false,bool showSorting=false,int selectedSphere=-1,int selectedCylinder=-1)
    {
        SetupCollisionEditing.ValidateEdit(edit);var root=new Model3DGroup();
        for(int i=0;i<edit.Spheres.Count;i++)Sphere(root,edit.Spheres[i],i==selectedSphere?Colors.White:Color.FromRgb(255,190,80));
        for(int i=0;i<edit.Cylinders.Count;i++)Cylinder(root,edit.Cylinders[i],i==selectedCylinder?Colors.White:Color.FromRgb(86,217,196));
        if(showSelection&&edit.SelectionSphere.Radius>0)Sphere(root,edit.SelectionSphere,Color.FromRgb(91,167,255));
        if(showSorting&&edit.SortingSphere.Radius>0)Sphere(root,edit.SortingSphere,Color.FromRgb(210,132,249));
        root.Freeze();return root;
    }
    public static Model3DGroup BuildMeshPhysics(GfxObj mesh)
    {
        var lines=new List<(Vector3,Vector3)>();var seen=new HashSet<(ushort,ushort)>();
        foreach(var polygon in mesh.PhysicsPolygons.Values)
            for(int i=0;i<polygon.VertexIds.Count;i++)
            {
                ushort a=unchecked((ushort)polygon.VertexIds[i]),b=unchecked((ushort)polygon.VertexIds[(i+1)%polygon.VertexIds.Count]);
                var key=a<b?(a,b):(b,a);if(!seen.Add(key))continue;
                lines.Add((mesh.VertexArray.Vertices[a].Origin,mesh.VertexArray.Vertices[b].Origin));
            }
        var group=new Model3DGroup();if(lines.Count>0)group.Children.Add(Wires(lines,Color.FromRgb(255,106,143)));group.Freeze();return group;
    }
    // Each overlay is in that part's local coordinates. Attach with SetSceneOverlay(..., partIndex).
    public static IReadOnlyList<CollisionPartOverlay> BuildPhysicsParts(Engine engine,IReadOnlyDictionary<uint,DBObj> staged,Setup setup)
    {
        var result=new List<CollisionPartOverlay>();
        for(int i=0;i<setup.Parts.Count;i++)
        {uint id=setup.Parts[i];var mesh=(GfxObj)(staged.TryGetValue(id,out var obj)?obj:engine.Read(id));if(mesh.PhysicsPolygons.Count>0)result.Add(new(i,BuildMeshPhysics(mesh)));}
        return result;
    }
    private static void Sphere(Model3DGroup root,CollisionSphereEdit sphere,Color color)
    {
        var center=SetupCollisionEditing.V(sphere.Origin);float r=sphere.Radius;if(r<=0)return;
        var lines=new List<(Vector3,Vector3)>();
        for(int axis=0;axis<3;axis++)for(int i=0;i<64;i++)
        {
            Vector3 P(double angle)=>axis switch {0=>center+new Vector3(0,(float)Math.Cos(angle)*r,(float)Math.Sin(angle)*r),1=>center+new Vector3((float)Math.Cos(angle)*r,0,(float)Math.Sin(angle)*r),_=>center+new Vector3((float)Math.Cos(angle)*r,(float)Math.Sin(angle)*r,0)};
            lines.Add((P(i*Math.Tau/64),P((i+1)*Math.Tau/64)));
        }
        root.Children.Add(Wires(lines,color,Math.Clamp(r*.009f,.0005f,.018f)));
    }
    private static void Cylinder(Model3DGroup root,CollisionCylinderEdit cylinder,Color color)
    {
        var o=SetupCollisionEditing.V(cylinder.Origin);float r=cylinder.Radius,h=cylinder.Height;var lines=new List<(Vector3,Vector3)>();
        for(int z=0;z<2;z++)for(int i=0;i<64;i++)
        {
            Vector3 P(double a)=>o+new Vector3((float)Math.Cos(a)*r,(float)Math.Sin(a)*r,z*h);
            lines.Add((P(i*Math.Tau/64),P((i+1)*Math.Tau/64)));
        }
        for(int i=0;i<8;i++){var p=o+new Vector3((float)Math.Cos(i*Math.Tau/8)*r,(float)Math.Sin(i*Math.Tau/8)*r,0);lines.Add((p,p+Vector3.UnitZ*h));}
        root.Children.Add(Wires(lines,color,Math.Clamp(r*.009f,.0005f,.018f)));
    }
    private static GeometryModel3D Wires(IEnumerable<(Vector3 A,Vector3 B)> lines,Color color,float width=.003f)
    {
        var mesh=new MeshGeometry3D();
        foreach(var (a,b) in lines)
        {
            var d=b-a;if(d.LengthSquared()<1e-20f)continue;d=Vector3.Normalize(d);var up=Math.Abs(d.Z)<.9f?Vector3.UnitZ:Vector3.UnitY;var u=Vector3.Normalize(Vector3.Cross(d,up))*width;var v=Vector3.Cross(d,u);
            int start=mesh.Positions.Count;
            foreach(var p in new[]{a+u,a+v,a-u,a-v,b+u,b+v,b-u,b-v})mesh.Positions.Add(new(p.X,p.Y,p.Z));
            for(int k=0;k<4;k++){int n=(k+1)%4;foreach(int x in new[]{k,n,k+4,n,n+4,k+4})mesh.TriangleIndices.Add(start+x);}
        }
        mesh.Freeze();var material=new EmissiveMaterial(new SolidColorBrush(color));material.Freeze();var model=new GeometryModel3D(mesh,material){BackMaterial=material};model.Freeze();return model;
    }
}
