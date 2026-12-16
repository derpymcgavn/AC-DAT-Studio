using System.Numerics;
using System.Text.Json;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Types;
using DatReaderWriter.Lib.IO;
using Animation = DatReaderWriter.DBObjs.Animation;

namespace ACAssetTool;

public sealed partial class AssetRecord
{
    public SetupCollisionEdit? Collision { get; set; }
    // Applied after ordinary mesh edits. Used only on an isolated rigid-part copy.
    public float? CollisionModelScale { get; set; }
}
public sealed class CollisionSphereEdit
{
    public float[] Origin { get; set; } = [0,0,0];
    public float Radius { get; set; } = 1;
}
public sealed class CollisionCylinderEdit
{
    // Native CylSphere: a flat-ended upright cylinder, from Origin.Z to Origin.Z + Height.
    public float[] Origin { get; set; } = [0,0,0];
    public float Radius { get; set; } = 1;
    public float Height { get; set; } = 1;
}
public sealed class SetupCollisionEdit
{
    public List<CollisionSphereEdit> Spheres { get; set; } = [];
    public List<CollisionCylinderEdit> Cylinders { get; set; } = [];
    public CollisionSphereEdit SelectionSphere { get; set; } = new() {Radius=0};
    public CollisionSphereEdit SortingSphere { get; set; } = new() {Radius=0};
    // Changing primitives on a physics-BSP setup requires this explicit conversion.
    public bool ReplacePhysicsBsp { get; set; }
    // Optional explicit broad-phase/step edits. Automatic shape fitting does not change these.
    public float? Height { get; set; }
    public float? Radius { get; set; }
    public float? StepUpHeight { get; set; }
    public float? StepDownHeight { get; set; }
}
public enum CollisionFitKind { Sphere, Cylinder, Capsule }
public sealed class CollisionFitResult
{
    public SetupCollisionEdit Collision { get; init; } = new();
    public float Height { get; init; }
    public float Radius { get; init; }
    public string Message { get; init; } = "";
}
public sealed class SetupCollisionSnapshot
{
    public uint SetupId { get; init; }
    public SetupCollisionEdit Collision { get; init; } = new();
    public bool HasPhysicsBsp { get; init; }
    public bool HasVisualLod { get; init; }
    public int PartCount { get; init; }
    public int PhysicsPolygonCount { get; init; }
    public Vector3[] ModelPoints { get; init; } = [];
    public Vector3 NativePivot { get; init; }
    public float Height { get; init; }
    public float Radius { get; init; }
    public float StepUpHeight { get; init; }
    public float StepDownHeight { get; init; }
    public bool CanFitModel { get; init; }
    public string ModelFitLimitation { get; init; } = "";
}
public sealed record CollisionModelFitResult(float Scale,Vector3 Pivot,string Message);

/// <summary>Project-only native setup collision editing. Selection/sorting bounds are not physics.</summary>
public static class SetupCollisionEditing
{
    public static SetupCollisionSnapshot Get(string source,string projectFolder,uint setupId) => GuidedAssets.ReadCollision(source,projectFolder,setupId);
    public static GuidedChangeResult Save(string source,string projectFolder,uint setupId,SetupCollisionEdit edit) => GuidedAssets.SaveCollision(source,projectFolder,setupId,edit,false);
    public static GuidedChangeResult Reset(string source,string projectFolder,uint setupId) => GuidedAssets.SaveCollision(source,projectFolder,setupId,null,true);
    public static GuidedChangeResult FitModel(string source,string projectFolder,uint setupId,float padding=0) => GuidedAssets.FitRigidModelToCollision(source,projectFolder,setupId,padding);
    public static GuidedChangeResult FitModel(string source,string projectFolder,uint setupId,SetupCollisionEdit target,float padding=0) => GuidedAssets.FitRigidModelToCollision(source,projectFolder,setupId,padding,target);
    public static CollisionModelFitResult PlanModelFit(SetupCollisionSnapshot snapshot,SetupCollisionEdit target,Vector3 pivot,float padding=0)
    {
        if(snapshot.PartCount!=1)throw new InvalidDataException(snapshot.ModelFitLimitation);
        if(snapshot.HasVisualLod)throw new InvalidDataException("This model has native LOD meshes. Resizing only one level would change its size at distance; use a mesh without active LODs.");
        if(snapshot.HasPhysicsBsp&&!target.ReplacePhysicsBsp)throw new InvalidDataException("This setup uses physics BSP collision. Explicitly convert to primitives before fitting its visual model.");
        float scale=UniformScaleToFit(snapshot.ModelPoints,target,pivot,padding);
        return new(scale,pivot,$"Uniform scale {scale:0.######} around the native grip pivot; placement and attachment frames stay unchanged.");
    }
    public static IReadOnlyDictionary<uint,DBObj> PreviewModelFit(Engine engine,IReadOnlyDictionary<uint,DBObj> staged,uint setupId,SetupCollisionEdit target,float padding=0)
    {
        var setup=(Setup)(staged.TryGetValue(setupId,out var obj)?obj:engine.Read(setupId));
        if(setup.Parts.Count!=1)throw new InvalidDataException("Fit model supports rigid single-part setups. Fit collision to an articulated model instead.");
        if(setup.Flags.HasFlag(SetupFlags.HasPhysicsBSP)&&!target.ReplacePhysicsBsp)throw new InvalidDataException("Explicitly replace physics BSP collision with primitives before fitting the model.");
        uint meshId=setup.Parts[0];var mesh=(GfxObj)(staged.TryGetValue(meshId,out obj)?obj:engine.Read(meshId));
        RequireRigidMesh(mesh);
        var pivot=Vector3.Transform(Vector3.Zero,RigAnimationEditing.BuildPose(setup)[0]);
        float scale=UniformScaleToFit(ModelPoints(engine,staged,setup),target,pivot,padding);
        var preview=new GfxObj();preview.Unpack(new DatBinReader(Engine.Pack(mesh)));preview.Id=meshId;ScaleRigidMesh(preview,scale);
        var setupPreview=new Setup();setupPreview.Unpack(new DatBinReader(Engine.Pack(setup)));setupPreview.Id=setupId;Apply(setupPreview,new(){Collision=Copy(target)});
        var copy=staged.ToDictionary(p=>p.Key,p=>p.Value);copy[meshId]=preview;copy[setupId]=setupPreview;return copy;
    }

    public static SetupCollisionEdit Capture(Setup setup) => new()
    {
        Spheres=setup.Spheres.Select(s=>new CollisionSphereEdit {Origin=A(s.Origin),Radius=s.Radius}).ToList(),
        Cylinders=setup.CylSpheres.Select(c=>new CollisionCylinderEdit {Origin=A(c.Origin),Radius=c.Radius,Height=c.Height}).ToList(),
        SelectionSphere=new() {Origin=A(setup.SelectionSphere.Origin),Radius=setup.SelectionSphere.Radius},
        SortingSphere=new() {Origin=A(setup.SortingSphere.Origin),Radius=setup.SortingSphere.Radius}
    };
    public static SetupCollisionEdit Copy(SetupCollisionEdit edit) => JsonSerializer.Deserialize<SetupCollisionEdit>(JsonSerializer.Serialize(edit,JsonFiles.Options),JsonFiles.Options)!;
    public static void Export(DBObj obj,AssetRecord record) { if(obj is Setup setup)record.Collision=Capture(setup); }
    public static void Apply(DBObj obj,AssetRecord record)
    {
        if(obj is GfxObj mesh && record.CollisionModelScale is float scale){RequireRigidMesh(mesh);ScaleRigidMesh(mesh,scale);}
        if(obj is not Setup setup || record.Collision is not {} edit)return;
        var before=Capture(setup);
        if(Same(before,edit)&&!edit.ReplacePhysicsBsp&&!HasMetadata(edit))return; // Unedited retail quirks remain lossless.
        ValidateEdit(edit);
        bool changedPhysics=!SamePrimitives(before,edit);
        if(changedPhysics&&setup.Flags.HasFlag(SetupFlags.HasPhysicsBSP)&&!edit.ReplacePhysicsBsp)
            throw new InvalidDataException("This setup uses a physics BSP. Explicitly replace BSP collision with primitives before changing its spheres or cylinders.");
        setup.Spheres=edit.Spheres.Select(s=>new Sphere {Origin=V(s.Origin),Radius=s.Radius}).ToList();
        setup.CylSpheres=edit.Cylinders.Select(c=>new CylSphere {Origin=V(c.Origin),Radius=c.Radius,Height=c.Height}).ToList();
        setup.SelectionSphere=new Sphere {Origin=V(edit.SelectionSphere.Origin),Radius=edit.SelectionSphere.Radius};
        setup.SortingSphere=new Sphere {Origin=V(edit.SortingSphere.Origin),Radius=edit.SortingSphere.Radius};
        if(edit.ReplacePhysicsBsp)setup.Flags&=~SetupFlags.HasPhysicsBSP;
        if(edit.Height is float height)setup.Height=height;
        if(edit.Radius is float radius)setup.Radius=radius;
        if(edit.StepUpHeight is float stepUp)setup.StepUpHeight=stepUp;
        if(edit.StepDownHeight is float stepDown)setup.StepDownHeight=stepDown;
    }
    public static void Validate(DBObj obj,DBObj? original=null)
    {
        if(obj is not Setup setup)return;
        if(original is Setup old&&Same(Capture(old),Capture(setup)))return;
        ValidateEdit(Capture(setup));
    }
    public static void ValidateEdit(SetupCollisionEdit edit)
    {
        if(edit.Spheres is null||edit.Cylinders is null||edit.Spheres.Count+edit.Cylinders.Count>256)throw new InvalidDataException("Use at most 256 collision primitives.");
        foreach(var s in edit.Spheres){_ = V(s.Origin);Positive(s.Radius,"Sphere radius");}
        foreach(var c in edit.Cylinders){_ = V(c.Origin);Positive(c.Radius,"Cylinder radius");Positive(c.Height,"Cylinder height");}
        foreach(var bound in new[]{edit.SelectionSphere,edit.SortingSphere})
        {if(bound is null)throw new InvalidDataException("Selection and sorting bounds are required.");_ = V(bound.Origin);Nonnegative(bound.Radius,"Bound radius");}
        foreach(var value in new[]{edit.Height,edit.Radius,edit.StepUpHeight,edit.StepDownHeight})if(value is float n)Nonnegative(n,"Collision metadata");
    }
    public static Vector3[] ModelPoints(Engine engine,IReadOnlyDictionary<uint,DBObj> staged,Setup setup,Animation? animation=null,int frame=0,bool physics=false)
    {
        var pose=RigAnimationEditing.BuildPose(setup,animation,frame);var points=new List<Vector3>();
        for(int i=0;i<setup.Parts.Count;i++)
        {
            uint id=setup.Parts[i];var mesh=(GfxObj)(staged.TryGetValue(id,out var obj)?obj:engine.Read(id));
            var polygons=physics?mesh.PhysicsPolygons:mesh.Polygons;
            foreach(var index in polygons.Values.SelectMany(p=>p.VertexIds).Select(x=>unchecked((ushort)x)).Distinct())
            {var p=Vector3.Transform(mesh.VertexArray.Vertices[index].Origin,pose[i]);Finite(p);points.Add(p);}
        }
        return points.ToArray();
    }
    public static CollisionFitResult FitToModel(IEnumerable<Vector3> modelPoints,CollisionFitKind kind,float padding=0.02f)
    {
        Nonnegative(padding,"Padding");var points=Points(modelPoints);var min=points.Aggregate(Vector3.Min);var max=points.Aggregate(Vector3.Max);var center=(min+max)*.5f;
        var edit=new SetupCollisionEdit();float r;
        if(kind==CollisionFitKind.Sphere)
        {r=SafeRadius(points.Max(p=>Vector3.Distance(p,center))+padding);edit.Spheres.Add(new(){Origin=A(center),Radius=r});}
        else
        {
            r=SafeRadius(points.Max(p=>new Vector2(p.X-center.X,p.Y-center.Y).Length())+padding);
            if(kind==CollisionFitKind.Cylinder)
            {float h=Math.Max(max.Z-min.Z+2*padding,0.0001f);edit.Cylinders.Add(new(){Origin=[center.X,center.Y,min.Z-padding],Radius=r,Height=h});}
            else if(kind==CollisionFitKind.Capsule)
            {
                // Conservative capsule fit: widen for all corners beyond the segment ends.
                float low=min.Z+r-padding,high=max.Z-r+padding;
                if(high<=low){r=SafeRadius(points.Max(p=>Vector3.Distance(p,center))+padding);edit.Spheres.Add(new(){Origin=A(center),Radius=r});}
                else
                {
                    foreach(var p in points){var q=new Vector3(center.X,center.Y,Math.Clamp(p.Z,low,high));r=Math.Max(r,Vector3.Distance(p,q)+padding);}
                    r=SafeRadius(r);edit.Cylinders.Add(new(){Origin=[center.X,center.Y,low],Radius=r,Height=high-low});
                    edit.Spheres.Add(new(){Origin=[center.X,center.Y,low],Radius=r});edit.Spheres.Add(new(){Origin=[center.X,center.Y,high],Radius=r});
                }
            }
            else throw new InvalidDataException("Unknown collision fit kind.");
        }
        float bound=SafeRadius(points.Max(p=>Vector3.Distance(p,center))+padding);
        edit.SelectionSphere=new(){Origin=A(center),Radius=bound};edit.SortingSphere=new(){Origin=A(center),Radius=bound};
        ValidateEdit(edit);
        if(points.Any(p=>!Contains(edit,p,0.00001f)))throw new InvalidDataException("The fitted collision does not contain the model.");
        var lows=edit.Spheres.Select(s=>s.Origin[2]-s.Radius).Concat(edit.Cylinders.Select(c=>c.Origin[2])).ToArray();
        var highs=edit.Spheres.Select(s=>s.Origin[2]+s.Radius).Concat(edit.Cylinders.Select(c=>c.Origin[2]+c.Height)).ToArray();
        float physicalRadius=edit.Spheres.Select(s=>new Vector2(s.Origin[0],s.Origin[1]).Length()+s.Radius).Concat(edit.Cylinders.Select(c=>new Vector2(c.Origin[0],c.Origin[1]).Length()+c.Radius)).Max();
        return new(){Collision=edit,Height=Math.Max(0,highs.Max())-Math.Min(0,lows.Min()),Radius=physicalRadius,Message=$"Fitted {kind.ToString().ToLowerInvariant()} to {points.Length:N0} visible vertices. Physics height, radius and step metadata are unchanged until explicitly edited."};
    }
    // Native primitive union, used for inspection. Bounds do not participate.
    public static bool Contains(SetupCollisionEdit edit,Vector3 point,float tolerance=0)
    {
        Finite(point);Nonnegative(tolerance,"Tolerance");
        return edit.Spheres.Any(s=>Vector3.Distance(point,V(s.Origin))<=s.Radius+tolerance)||edit.Cylinders.Any(c=>
        {var o=V(c.Origin);return new Vector2(point.X-o.X,point.Y-o.Y).Length()<=c.Radius+tolerance&&point.Z>=o.Z-tolerance&&point.Z<=o.Z+c.Height+tolerance;});
    }
    public static float UniformScaleToFit(IEnumerable<Vector3> modelPoints,SetupCollisionEdit target,Vector3 pivot,float padding=0)
    {
        ValidateEdit(target);Finite(pivot);Nonnegative(padding,"Padding");var points=Points(modelPoints);
        // Fit only a convex target: one native primitive, or the exact capsule preset.
        bool capsule=IsCapsule(target);
        if(!IsFitTarget(target))throw new InvalidDataException("Model fitting requires one sphere, one cylinder, or a matching cylinder with two equal-radius end spheres. Other unions can contain gaps.");
        bool Fits(float scale)
        {
            foreach(var p in points)
            {
                var q=pivot+(p-pivot)*scale;Finite(q);
                if(capsule){var c=target.Cylinders[0];var o=V(c.Origin);var closest=new Vector3(o.X,o.Y,Math.Clamp(q.Z,o.Z,o.Z+c.Height));if(Vector3.Distance(q,closest)>c.Radius-padding)return false;}
                else if(target.Spheres.Count==1){var s=target.Spheres[0];if(Vector3.Distance(q,V(s.Origin))>s.Radius-padding)return false;}
                else{var c=target.Cylinders[0];var o=V(c.Origin);if(new Vector2(q.X-o.X,q.Y-o.Y).Length()>c.Radius-padding||q.Z<o.Z+padding||q.Z>o.Z+c.Height-padding)return false;}
            }
            return true;
        }
        if(!Fits(0))throw new InvalidDataException("The native grip pivot is outside the padded collision. Move/edit collision bounds around the grip before resizing the model.");
        if(points.All(p=>Vector3.DistanceSquared(p,pivot)<1e-16f))throw new InvalidDataException("The model has no measurable extent around its pivot.");
        float lo=0,hi=1;while(Fits(hi)&&hi<65536)hi*=2;
        if(Fits(hi))throw new InvalidDataException("The fit exceeds the supported scale range.");
        for(int i=0;i<48;i++){float mid=lo+(hi-lo)*.5f;if(Fits(mid))lo=mid;else hi=mid;}
        lo*=.99999f;Positive(lo,"Fitted scale");return lo;
    }
    public static bool IsFitTarget(SetupCollisionEdit edit)=>edit.Spheres.Count+edit.Cylinders.Count==1||IsCapsule(edit);
    public static bool IsCapsule(SetupCollisionEdit edit)
    {
        if(edit.Cylinders.Count!=1||edit.Spheres.Count!=2)return false;
        var c=edit.Cylinders[0];var low=V(c.Origin);var high=low+Vector3.UnitZ*c.Height;
        return edit.Spheres.All(s=>s.Radius==c.Radius)&&((V(edit.Spheres[0].Origin)==low&&V(edit.Spheres[1].Origin)==high)||(V(edit.Spheres[1].Origin)==low&&V(edit.Spheres[0].Origin)==high));
    }
    internal static void ScaleRigidMesh(GfxObj mesh,float scale)
    {
        Positive(scale,"Rigid model scale");
        foreach(var v in mesh.VertexArray.Vertices.Values){v.Origin*=scale;Finite(v.Origin);}
        mesh.SortCenter*=scale;Finite(mesh.SortCenter);
        void SphereScale(Sphere? sphere){if(sphere!=null){sphere.Origin*=scale;sphere.Radius*=scale;Finite(sphere.Origin);Nonnegative(sphere.Radius,"Scaled BSP radius");}}
        Plane PlaneScale(Plane plane){plane.D*=scale;Finite(plane.Normal);if(!float.IsFinite(plane.D))throw new InvalidDataException("Scaled BSP plane must remain finite.");return plane;}
        void Draw(DrawingBSPNode? n,int depth){if(n==null)return;if(depth>512)throw new InvalidDataException("Drawing BSP too deep.");n.SplittingPlane=PlaneScale(n.SplittingPlane);SphereScale(n.BoundingSphere);Draw(n.PosNode,depth+1);Draw(n.NegNode,depth+1);}
        void Physics(PhysicsBSPNode? n,int depth){if(n==null)return;if(depth>512)throw new InvalidDataException("Physics BSP too deep.");n.SplittingPlane=PlaneScale(n.SplittingPlane);SphereScale(n.BoundingSphere);Physics(n.PosNode,depth+1);Physics(n.NegNode,depth+1);}
        Draw(mesh.DrawingBSP?.Root,0);Physics(mesh.PhysicsBSP?.Root,0);
    }
    internal static bool HasVisualLod(GfxObj mesh)=>mesh.Flags.HasFlag(GfxObjFlags.HasDIDDegrade)&&mesh.DIDDegrade!=0;
    internal static void RequireRigidMesh(GfxObj mesh){if(HasVisualLod(mesh))throw new InvalidDataException("This model has native LOD meshes. Resizing only one level would change its size at distance; use a mesh without active LODs.");}
    internal static bool Same(SetupCollisionEdit a,SetupCollisionEdit b) => SamePrimitives(a,b)&&SameSphere(a.SelectionSphere,b.SelectionSphere)&&SameSphere(a.SortingSphere,b.SortingSphere);
    private static bool HasMetadata(SetupCollisionEdit e)=>e.Height.HasValue||e.Radius.HasValue||e.StepUpHeight.HasValue||e.StepDownHeight.HasValue;
    private static bool SamePrimitives(SetupCollisionEdit a,SetupCollisionEdit b) => a.Spheres.Count==b.Spheres.Count&&a.Cylinders.Count==b.Cylinders.Count&&a.Spheres.Zip(b.Spheres).All(p=>SameSphere(p.First,p.Second))&&a.Cylinders.Zip(b.Cylinders).All(p=>p.First.Origin.SequenceEqual(p.Second.Origin)&&p.First.Radius==p.Second.Radius&&p.First.Height==p.Second.Height);
    private static bool SameSphere(CollisionSphereEdit a,CollisionSphereEdit b) => a.Origin.SequenceEqual(b.Origin)&&a.Radius==b.Radius;
    internal static Vector3 V(float[] value){if(value is not {Length:3})throw new InvalidDataException("A collision origin needs X, Y and Z.");var p=new Vector3(value[0],value[1],value[2]);Finite(p);return p;}
    internal static float[] A(Vector3 value)=>[value.X,value.Y,value.Z];
    private static Vector3[] Points(IEnumerable<Vector3> values){var p=values.ToArray();if(p.Length==0)throw new InvalidDataException("The model has no visible geometry to fit.");foreach(var v in p)Finite(v);return p;}
    private static float SafeRadius(float value){Positive(Math.Max(value,0.0001f),"Fit radius");return Math.Max(value,0.0001f);}
    internal static void Finite(Vector3 p){if(!float.IsFinite(p.X)||!float.IsFinite(p.Y)||!float.IsFinite(p.Z))throw new InvalidDataException("Collision coordinates must be finite.");}
    private static void Positive(float value,string name){if(!float.IsFinite(value)||value<=0)throw new InvalidDataException($"{name} must be finite and greater than zero.");}
    private static void Nonnegative(float value,string name){if(!float.IsFinite(value)||value<0)throw new InvalidDataException($"{name} must be finite and nonnegative.");}
}

public static partial class GuidedAssets
{
    internal static SetupCollisionSnapshot ReadCollision(string source,string folder,uint id)
    {
        using var context=new Context(source,folder);var record=context.Require(id,nameof(Setup));var setup=(Setup)context.Read(record);
        var meshes=setup.Parts.Distinct().ToDictionary(p=>(uint)p,p=>(DBObj)context.Read(context.Require(p,nameof(GfxObj))));
        var collision=SetupCollisionEditing.Capture(setup);bool bsp=setup.Flags.HasFlag(SetupFlags.HasPhysicsBSP);bool lod=meshes.Values.Cast<GfxObj>().Any(SetupCollisionEditing.HasVisualLod);bool can=setup.Parts.Count==1&&!bsp&&!lod&&SetupCollisionEditing.IsFitTarget(collision);
        return new(){SetupId=id,Collision=collision,HasPhysicsBsp=bsp,HasVisualLod=lod,PartCount=setup.Parts.Count,NativePivot=Vector3.Transform(Vector3.Zero,RigAnimationEditing.BuildPose(setup)[0]),
            PhysicsPolygonCount=meshes.Values.Cast<GfxObj>().Sum(m=>m.PhysicsPolygons.Count),ModelPoints=SetupCollisionEditing.ModelPoints(context.Reader,meshes,setup),
            Height=setup.Height,Radius=setup.Radius,StepUpHeight=setup.StepUpHeight,StepDownHeight=setup.StepDownHeight,CanFitModel=can,
            ModelFitLimitation=setup.Parts.Count!=1?"Articulated models require coordinated animation and grip resizing. Fit collision to the model instead.":bsp?"Explicitly replace physics BSP collision with primitives before fitting the model.":lod?"This model has native LOD meshes; resizing a single level is unsupported.":!can?"Choose one sphere, one cylinder, or a complete capsule preset for a convex model-fit target.":""};
    }
    internal static GuidedChangeResult SaveCollision(string source,string folder,uint id,SetupCollisionEdit? edit,bool reset)
    {
        using var context=new Context(source,folder);var record=context.Require(id,nameof(Setup));
        if(reset)
        {
            // Restoring the payload to the preserved native record also restores its BSP flag.
            record.Collision=null;
        }
        else
        {
            ArgumentNullException.ThrowIfNull(edit);SetupCollisionEditing.ValidateEdit(edit);
            var current=(Setup)context.Read(record);
            var copy=SetupCollisionEditing.Copy(edit);var test=new AssetRecord{Collision=copy};SetupCollisionEditing.Apply(current,test);record.Collision=copy;
        }
        if(!reset)context.Project.Version=2;
        context.Commit(reset?$"Restored preserved setup {id:X8} collision and bounds.":$"Edited setup {id:X8} collision primitives and bounds.");
        return new(){Message=reset?"Restored the preserved native collision. Other project edits remain.":"Saved collision to the project. Undo restores the previous guided change.",ChangedRecords=[record.Id],ReplacedUses=1,
            Warnings=!reset&&edit!.ReplacePhysicsBsp?["Setup physics BSP use was explicitly disabled. Existing mesh physics polygons remain available read-only."]:[]};
    }
    internal static GuidedChangeResult FitRigidModelToCollision(string source,string folder,uint id,float padding,SetupCollisionEdit? target=null)
    {
        using var context=new Context(source,folder);var record=context.Require(id,nameof(Setup));var setup=(Setup)context.Read(record);
        if(setup.Parts.Count!=1)throw new InvalidDataException("Fit model supports rigid single-part setups. Multi-part rigs need coordinated animation and attachment resizing; fit collision to the model instead.");
        if(setup.Flags.HasFlag(SetupFlags.HasPhysicsBSP)&&target?.ReplacePhysicsBsp!=true)throw new InvalidDataException("Explicitly replace physics BSP collision with primitives before fitting the model.");
        var original=context.Require(setup.Parts[0],nameof(GfxObj));var mesh=(GfxObj)context.Read(original);
        SetupCollisionEditing.RequireRigidMesh(mesh);
        var objects=new Dictionary<uint,DBObj>{{setup.Parts[0],mesh}};var points=SetupCollisionEditing.ModelPoints(context.Reader,objects,setup);
        var pivot=Vector3.Transform(Vector3.Zero,RigAnimationEditing.BuildPose(setup)[0]);
        float scale=SetupCollisionEditing.UniformScaleToFit(points,target??SetupCollisionEditing.Capture(setup),pivot,padding);
        if(target!=null){var test=new AssetRecord {Collision=SetupCollisionEditing.Copy(target)};SetupCollisionEditing.Apply(setup,test);record.Collision=test.Collision;}
        var clone=context.Duplicate(original);clone.CollisionModelScale=(clone.CollisionModelScale??1)*scale;
        record.Setup??=new SetupEdit {Parts=setup.Parts.Select(p=>JsonFiles.Hex(p)).ToList(),DefaultScales=setup.DefaultScale.Select(SetupCollisionEditing.A).ToList(),Height=setup.Height,Radius=setup.Radius,StepUpHeight=setup.StepUpHeight,StepDownHeight=setup.StepDownHeight};
        record.Setup.Parts[0]=clone.Id;
        context.Project.Version=2;
        context.Commit($"Uniformly fitted isolated rigid model for setup {id:X8} by {scale:0.######} around its native grip pivot.");
        return new(){Message=$"Scaled the isolated model uniformly by {scale:0.######}. Native placement, holding and connection frames are unchanged.",ChangedRecords=[record.Id,clone.Id],NewModelId=clone.Id,ReplacedUses=1};
    }
}
