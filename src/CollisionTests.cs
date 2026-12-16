using System.Numerics;
using System.Windows.Media.Media3D;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Types;
using DatReaderWriter.Lib.IO;

namespace ACAssetTool;

/// <summary>Collision math and native payload proofs; project workflow is tested separately.</summary>
public static class CollisionTests
{
    public static object Run(string source,string reportFile)
    {
        var checks=new List<object>();
        void Check(bool passed,string name){checks.Add(new{Name=name,Passed=passed});if(!passed)throw new InvalidDataException("Collision test failed: "+name);}
        void Reject(Action action,string name){bool rejected=false;try{action();}catch(InvalidDataException){rejected=true;}Check(rejected,name);}
        var points=(from x in new[]{-1f,1f} from y in new[]{-2f,2f} from z in new[]{-.5f,5f} select new Vector3(x,y,z)).ToArray();
        foreach(var kind in Enum.GetValues<CollisionFitKind>())
        {
            var fitted=SetupCollisionEditing.FitToModel(points,kind,.025f);
            Check(points.All(p=>SetupCollisionEditing.Contains(fitted.Collision,p)),kind+" contains every model corner");
            Check(points.SelectMany(a=>points.Select(b=>(a+b)*.5f)).All(p=>SetupCollisionEditing.Contains(fitted.Collision,p)),kind+" contains face/interior edge samples");
            Check(fitted.Collision.SelectionSphere.Radius>0&&fitted.Collision.SortingSphere.Radius==fitted.Collision.SelectionSphere.Radius,kind+" independent selection and sorting bounds");
        }
        var capsule=new SetupCollisionEdit {Cylinders=[new(){Origin=[0,0,-1],Radius=2,Height=4}],Spheres=[new(){Origin=[0,0,-1],Radius=2},new(){Origin=[0,0,3],Radius=2}]};
        Check(SetupCollisionEditing.IsCapsule(capsule),"Recognized exact convex capsule composite");
        var rayPoints=new[]{new Vector3(0,0,4),new Vector3(1,0,1),new Vector3(-1,0,1)};
        float capsuleScale=SetupCollisionEditing.UniformScaleToFit(rayPoints,capsule,Vector3.Zero);
        Check(capsuleScale>1&&capsuleScale<1.251f&&rayPoints.All(p=>SetupCollisionEditing.Contains(capsule,p*capsuleScale)),"Capsule model fit is maximal and contained");
        var cylinder=new SetupCollisionEdit {Cylinders=[new(){Origin=[0,0,-2],Radius=3,Height=4}]};
        Check(SetupCollisionEditing.Contains(cylinder,new(0,0,2))&&!SetupCollisionEditing.Contains(cylinder,new(0,0,2.01f)),"Native cylinder has flat ends at low point plus height");
        float scale=SetupCollisionEditing.UniformScaleToFit(points,cylinder,Vector3.Zero,.01f);
        Check(scale>0&&scale<.4f&&points.All(p=>SetupCollisionEditing.Contains(cylinder,p*scale)),"Uniform fit preserves pivot and contains all vertices");
        Check(!points.All(p=>SetupCollisionEditing.Contains(cylinder,p*scale*1.02f)),"Uniform fit is tight rather than arbitrary shrink");
        var disconnected=new SetupCollisionEdit {Spheres=[new(){Origin=[-5,0,0],Radius=1},new(){Origin=[5,0,0],Radius=1}]};
        Reject(()=>SetupCollisionEditing.UniformScaleToFit(points,disconnected,Vector3.Zero),"Reject disconnected collision union as a model fit target");
        Reject(()=>SetupCollisionEditing.UniformScaleToFit(points,cylinder,new(0,0,10)),"Reject fixed native grip outside collision");
        Reject(()=>SetupCollisionEditing.FitToModel([],CollisionFitKind.Sphere),"Reject geometry-free fit");
        Reject(()=>SetupCollisionEditing.FitToModel([new(float.NaN,0,0)],CollisionFitKind.Sphere),"Reject nonfinite model coordinates");
        Reject(()=>SetupCollisionEditing.FitToModel(points,CollisionFitKind.Sphere,-1),"Reject negative padding");
        Reject(()=>SetupCollisionEditing.ValidateEdit(new(){Spheres=[new(){Radius=0}]}),"Reject zero physical sphere radius");
        Reject(()=>SetupCollisionEditing.ValidateEdit(new(){Cylinders=[new(){Radius=1,Height=0}]}),"Reject zero cylinder height; use a sphere for a rounded point");
        Reject(()=>SetupCollisionEditing.ValidateEdit(new(){Spheres=[new(){Origin=[0,1]}]}),"Reject incomplete origins");
        Reject(()=>SetupCollisionEditing.ValidateEdit(new(){Height=float.PositiveInfinity}),"Reject nonfinite broad-phase metadata");
        SetupCollisionEditing.ValidateEdit(new());Check(true,"Empty primitive set and zero optional selection bounds are valid");
        var offsetFit=SetupCollisionEditing.FitToModel([new(10,0,2),new(12,0,4)],CollisionFitKind.Sphere,.02f);
        Check(offsetFit.Radius>=offsetFit.Collision.Spheres[0].Origin[0]+offsetFit.Collision.Spheres[0].Radius&&offsetFit.Height>=4,"Optional broad-phase metadata conservatively includes primitive offset and native origin");
        var overlay=CollisionPreviewGeometry.Build(capsule,true,true,0,0);
        Check(overlay.IsFrozen&&overlay.Children.Count==3,"Frozen capsule overlay has cylinder and separate spherical endcaps");
        Check(overlay.Children.OfType<GeometryModel3D>().All(m=>((MeshGeometry3D)m.Geometry).Positions.All(p=>double.IsFinite(p.X)&&double.IsFinite(p.Y)&&double.IsFinite(p.Z))),"Collision overlay has finite geometry");
        using var engine=new Engine(source);var native=(Setup)engine.Read(0x02000065);var originalBytes=Engine.Pack(native);var edited=Clone(native);var edit=SetupCollisionEditing.FitToModel(points,CollisionFitKind.Capsule).Collision;edit.ReplacePhysicsBsp=true;
        SetupCollisionEditing.Apply(edited,new(){Collision=edit});var packed=Engine.Pack(edited);var round=Clone(edited);
        Check(Engine.Pack(round).SequenceEqual(packed),"Edited setup native pack/unpack is exact");
        Check(edited.Spheres.Count==2&&edited.CylSpheres.Count==1&&!edited.Flags.HasFlag(SetupFlags.HasPhysicsBSP),"Explicit primitive replacement clears setup BSP use");
        edited.Spheres=native.Spheres;edited.CylSpheres=native.CylSpheres;edited.SelectionSphere=native.SelectionSphere;edited.SortingSphere=native.SortingSphere;edited.Flags=native.Flags;
        Check(Engine.Pack(edited).SequenceEqual(originalBytes),"Collision save preserves all placement, grip, connection, lights, scripts and physical metadata");
        Check(Engine.Pack(native).SequenceEqual(originalBytes),"Collision edits never mutate the source cache");
        var bsp=Clone(native);bsp.Flags|=SetupFlags.HasPhysicsBSP;var noPermission=SetupCollisionEditing.Copy(edit);noPermission.ReplacePhysicsBsp=false;
        Reject(()=>SetupCollisionEditing.Apply(bsp,new(){Collision=noPermission}),"BSP conversion requires explicit replacement permission");
        var bounds=SetupCollisionEditing.Capture(bsp);bounds.SelectionSphere.Radius+=1;SetupCollisionEditing.Apply(bsp,new(){Collision=bounds});
        Check(bsp.Flags.HasFlag(SetupFlags.HasPhysicsBSP),"Editing selection bounds alone keeps active BSP collision");
        var metadata=SetupCollisionEditing.Capture(native);metadata.Height=2.5f;metadata.Radius=.75f;metadata.StepUpHeight=.1f;metadata.StepDownHeight=.2f;var withMetadata=Clone(native);SetupCollisionEditing.Apply(withMetadata,new(){Collision=metadata});
        Check(withMetadata.Height==2.5f&&withMetadata.Radius==.75f&&withMetadata.StepUpHeight==.1f&&withMetadata.StepDownHeight==.2f,"Explicit broad-phase and step fields apply independently");
        var mesh=(GfxObj)engine.Read(native.Parts[0]);var beforeMesh=Engine.Pack(mesh);var scaledMesh=Clone(mesh);SetupCollisionEditing.ScaleRigidMesh(scaledMesh,2);
        Check(mesh.VertexArray.Vertices.All(p=>Vector3.Distance(scaledMesh.VertexArray.Vertices[p.Key].Origin,p.Value.Origin*2)<1e-7f),"Rigid scale transforms every native vertex about original zero pivot");
        Check(mesh.VertexArray.Vertices.All(p=>scaledMesh.VertexArray.Vertices[p.Key].Normal==p.Value.Normal&&scaledMesh.VertexArray.Vertices[p.Key].UVs.Select(u=>(u.U,u.V)).SequenceEqual(p.Value.UVs.Select(u=>(u.U,u.V)))),"Rigid scale preserves all native normals and UV corners");
        Check(scaledMesh.Polygons.Count==mesh.Polygons.Count&&scaledMesh.PhysicsPolygons.Count==mesh.PhysicsPolygons.Count&&scaledMesh.Surfaces.SequenceEqual(mesh.Surfaces)&&scaledMesh.Flags==mesh.Flags,"Rigid scale preserves native topology, material references and physics flags");
        Check(Engine.Pack(Clone(scaledMesh)).SequenceEqual(Engine.Pack(scaledMesh)),"Scaled native BSP mesh round-trip is exact");
        Check(Engine.Pack(mesh).SequenceEqual(beforeMesh),"Rigid scale leaves original native mesh untouched");
        var staged=new Dictionary<uint,DBObj>{{native.Id,native},{mesh.Id,mesh}};
        var imported=(Setup)engine.Read(0x0200FA0F);var importedSetupBytes=Engine.Pack(imported);var importedMesh=(GfxObj)engine.Read(imported.Parts[0]);
        var importedBytes=Engine.Pack(importedMesh);var importedStaged=new Dictionary<uint,DBObj>{{imported.Id,imported},{importedMesh.Id,importedMesh}};
        var pivot=Vector3.Transform(Vector3.Zero,RigAnimationEditing.BuildPose(imported)[0]);
        var target=new SetupCollisionEdit{Spheres=[new(){Origin=SetupCollisionEditing.A(pivot),Radius=2}],ReplacePhysicsBsp=true};
        if(SetupCollisionEditing.HasVisualLod(mesh))Reject(()=>SetupCollisionEditing.PreviewModelFit(engine,staged,native.Id,target),"Reject native LOD resize that would retain differently sized levels");
        var preview=SetupCollisionEditing.PreviewModelFit(engine,importedStaged,imported.Id,target);
        Check(!ReferenceEquals(preview[importedMesh.Id],importedMesh)&&ReferenceEquals(importedStaged[importedMesh.Id],importedMesh)&&Engine.Pack(importedMesh).SequenceEqual(importedBytes),"Unsaved model-fit preview isolates modified geometry");
        Check(SetupCollisionEditing.ModelPoints(engine,preview,(Setup)preview[imported.Id]).All(p=>SetupCollisionEditing.Contains(target,p,1e-5f)),"Actual posed imported 658-triangle sword preview fits target sphere");
        Check(!ReferenceEquals(preview[imported.Id],imported)&&!((Setup)preview[imported.Id]).Flags.HasFlag(SetupFlags.HasPhysicsBSP)&&Engine.Pack(imported).SequenceEqual(importedSetupBytes),"Draft collision preview converts only its isolated setup");
        Check(CollisionPreviewGeometry.BuildMeshPhysics(mesh).IsFrozen,"Native physics-polygon overlay is frozen read-only geometry");
        var human=(Setup)engine.Read(0x02000001);var bodyPoints=SetupCollisionEditing.ModelPoints(engine,new Dictionary<uint,DBObj>(),human);var bodyFit=SetupCollisionEditing.FitToModel(bodyPoints,CollisionFitKind.Capsule,.02f);
        Check(bodyPoints.Length>100&&bodyPoints.All(p=>SetupCollisionEditing.Contains(bodyFit.Collision,p)),"Conservative capsule fit includes every real multi-part native actor drawing vertex");
        Reject(()=>SetupCollisionEditing.PlanModelFit(new(){PartCount=human.Parts.Count,ModelPoints=bodyPoints,ModelFitLimitation="Articulated model resize is unsupported."},bodyFit.Collision,Vector3.Zero),"Articulated model-fit plan rejects per-bone resizing");
        var clip=(DatReaderWriter.DBObjs.Animation)engine.Read(0x03000001);var animated=SetupCollisionEditing.ModelPoints(engine,new Dictionary<uint,DBObj>(),human,clip,Math.Min(10,clip.PartFrames.Count-1));var animatedFit=SetupCollisionEditing.FitToModel(animated,CollisionFitKind.Capsule,.02f);
        Check(animated.All(p=>SetupCollisionEditing.Contains(animatedFit.Collision,p)),"Explicit animated-pose sampling yields a contained native actor collision fit");
        var report=new {Passed=true,PassedChecks=checks.Count,Source=Path.GetFullPath(source),TestedAssemblySHA256=Engine.Hash(typeof(CollisionTests).Assembly.Location),Scope="Native collision payloads, convex fit math, rigid geometry and read-only overlays; no DAT writes or runtime collision-engine claims.",Checks=checks};
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportFile))!);JsonFiles.Write(reportFile,report);return report;
    }
    private static T Clone<T>(T original) where T:DBObj,new(){var value=new T();value.Id=original.Id;value.Unpack(new DatBinReader(Engine.Pack(original)));return value;}
}
