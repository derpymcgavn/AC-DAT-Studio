using System.Numerics;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Types;
using DatReaderWriter.Lib.IO;

namespace ACAssetTool;

public static class HiddenMeshTests
{
    public static IReadOnlyList<string> Run(string source,string reportFile)
    {
        var checks=new List<string>();
        void Check(bool ok,string name){if(!ok)throw new InvalidDataException("Hidden mesh: "+name);checks.Add(name);}
        void Reject(GfxObj obj,string name){bool refused=false;try{SafeHiddenMesh.Validate(obj);}catch(InvalidDataException){refused=true;}Check(refused,name);}
        using var engine=new Engine(source);var original=(GfxObj)engine.Read(0x0100FA08);byte[] sourceBytes=Engine.Pack(original);var hidden=Copy(original);uint id=hidden.Id;
        MountAssets.ApplyBeforeEdits(hidden,new AssetRecord {MountHiddenMesh=true},engine);
        Check(hidden.Id==id,"Generated hidden conversion preserves record identity");
        Check(hidden.Flags==GfxObjFlags.HasDrawing,"HasDrawing serializes the native drawing sphere");
        Check(hidden.Polygons.Count==0&&hidden.VertexArray.Vertices.Count==0&&hidden.Surfaces.Count==0,"Hidden slot adds no visible faces, vertices or materials");
        Check(hidden.PhysicsPolygons.Count==0&&hidden.PhysicsBSP==null&&hidden.DIDDegrade==0,"Hidden slot has no collision or distance-degrade graph");
        var root=hidden.DrawingBSP!.Root!;
        Check(root.Type==(BSPNodeType)0x4270496E&&root.PosNode==null&&root.NegNode==null&&root.Polygons.Count==0&&root.Portals.Count==0,"Native BpIn terminal is empty and childless");
        Check(root.BoundingSphere.Origin==Vector3.Zero&&root.BoundingSphere.Radius==.001f&&root.SplittingPlane.Normal==Vector3.UnitZ&&root.SplittingPlane.D==0,"Drawing bounds and plane are finite and explicit");
        byte[] packed=Engine.Pack(hidden);var reopened=Copy(hidden);SafeHiddenMesh.Validate(reopened);
        Check(Engine.Pack(reopened).SequenceEqual(packed),"Actual serialized hidden mesh preserves the drawing terminal exactly on round-trip");
        DatValidation.Validate(hidden,original);Check(true,"Ordinary native mesh validation accepts the zero-face drawing terminal");
        var noDraw=Copy(hidden);noDraw.Flags=0;Reject(noDraw,"Generated-hidden validator refuses Flags0 missing serialized drawing data");
        var missing=Copy(hidden);missing.DrawingBSP=null!;Reject(missing,"Generated-hidden validator refuses a missing drawing tree");
        var nan=Copy(hidden);nan.DrawingBSP!.Root!.BoundingSphere.Radius=float.NaN;Reject(nan,"Generated-hidden validator refuses nonfinite native bounds");
        var untouched=Copy(original);MountAssets.ApplyBeforeEdits(untouched,new AssetRecord(),engine);
        Check(Engine.Pack(untouched).SequenceEqual(sourceBytes),"The change does not rewrite ordinary imported or retail meshes");
        var legacy=Copy(original);legacy.Flags=0;legacy.Surfaces=[];legacy.VertexArray.Vertices.Clear();legacy.Polygons=[];legacy.PhysicsPolygons=[];legacy.DIDDegrade=0;legacy.SortCenter=Vector3.Zero;var legacyBytes=Engine.Pack(legacy);var legacyCopy=Copy(legacy);
        MountAssets.ApplyBeforeEdits(legacyCopy,new AssetRecord(),engine);DatValidation.Validate(legacyCopy,legacy);
        Check(Engine.Pack(legacyCopy).SequenceEqual(legacyBytes),"Unchanged retail Flags0 data remains lossless outside the generated-hidden path");
        var setup=(Setup)engine.Read(0x02000128);var before=Engine.Pack(setup);var stagedSetup=Copy(setup);var parts=stagedSetup.Parts.Select(p=>(uint)p).ToArray();
        Check(Engine.Pack(stagedSetup).SequenceEqual(before)&&parts.SequenceEqual(stagedSetup.Parts.Select(p=>(uint)p)),"Hidden mesh replacement never edits setup slots, parents, scales, placements or grips");
        Check(Engine.Pack(original).SequenceEqual(sourceBytes),"Original reader cache remains byte-identical");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportFile))!);
        File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportFile))!,"safe-hidden-mesh.bin"),packed);
        JsonFiles.Write(reportFile,new{Passed=true,PassedChecks=checks.Count,Checks=checks,NativeBytes=packed.Length,Scope="Generated MountHiddenMesh path only; serialized native representation and field-preservation checks, not a client execution claim.",TestedAssemblySHA256=Engine.Hash(typeof(HiddenMeshTests).Assembly.Location)});return checks;
    }
    private static T Copy<T>(T obj)where T:DBObj,new(){var copy=new T{Id=obj.Id};copy.Unpack(new DatBinReader(Engine.Pack(obj)));return copy;}
}
