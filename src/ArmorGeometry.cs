using System.Globalization;
using System.IO;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Types;
using DatReaderWriter.Lib.IO;
using Animation = DatReaderWriter.DBObjs.Animation;

namespace ACAssetTool;

public sealed class ArmorBuilderCorner
{
    public float[] Position { get; set; } = [0,0,0];
    public float[] Normal { get; set; } = [0,0,1];
    // Native texture convention; OBJ V is converted exactly once on import/export.
    public float[] UV { get; set; } = [0,0];
}
public sealed class ArmorBuilderTriangle
{
    public int Id { get; set; }
    public int SourceFace { get; set; }
    public int SourceLine { get; set; }
    public int SourcePart { get; set; } = -1;
    public int Material { get; set; }
    public string ObjectName { get; set; } = "";
    public string GroupName { get; set; } = "";
    public List<ArmorBuilderCorner> Corners { get; set; } = [];
}
public sealed class ArmorBuilderMaterial
{
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public string? TexturePath { get; set; }
    public string? TextureSHA256 { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PaintLayerPath { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PaintLayerSHA256 { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public uint NativeClothingTableId { get; set; }
    public uint NativeSurfaceId { get; set; }
    public uint NativeTextureId { get; set; }
    public uint NativePaletteId { get; set; }
    public bool UseNativeTexture { get; set; }
}
public sealed class ArmorBuilderPart
{
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public uint NativeMeshId { get; set; }
    public List<uint> NativeSurfaceIds { get; set; } = [];
    public float[] BindToActor { get; set; } = ArmorGeometry.Identity;
    public float[] ActorToBind { get; set; } = ArmorGeometry.Identity;
    public float[] FitTransform { get; set; } = ArmorGeometry.Identity;
    public bool PreserveBodyUnderlay { get; set; } = true;
    public List<ArmorBuilderTriangle> ReferenceTriangles { get; set; } = [];
}
public sealed class ArmorTriangleAssignment
{
    public int TriangleId { get; set; }
    public int PartIndex { get; set; } = -1;
    public bool Manual { get; set; }
    public bool Ambiguous { get; set; }
    public bool CrossesPartBoundary { get; set; }
    public bool NeedsReview { get; set; } = true;
    public double? Distance { get; set; }
    public int AlternativePart { get; set; } = -1;
    public double? DistanceGap { get; set; }
}
public sealed class ArmorBuilderDocument
{
    public int Version { get; set; } = 1;
    public uint SetupId { get; set; }
    public uint AnimationId { get; set; }
    public int BindFrame { get; set; }
    public uint NativeClothingTableId { get; set; }
    public string SourceObjPath { get; set; } = "";
    public string SourceSHA256 { get; set; } = "";
    public float[] SourceTransform { get; set; } = ArmorGeometry.Identity;
    public bool PreserveBodyUnderlay { get; set; } = true;
    public Dictionary<string,string> NativeRecordHashes { get; set; } = [];
    public List<ArmorBuilderPart> Parts { get; set; } = [];
    public List<ArmorBuilderMaterial> Materials { get; set; } = [];
    public List<ArmorBuilderTriangle> Triangles { get; set; } = [];
    public List<ArmorTriangleAssignment> Assignments { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
    [JsonIgnore] public int BindPartCount => Parts.Count;
    [JsonIgnore] public Dictionary<int,string> MaterialPngs => Materials.Where(m=>m.TexturePath!=null).ToDictionary(m=>m.Index,m=>m.TexturePath!);
}
public sealed class ArmorAssignmentOptions
{
    public double MaximumDistance { get; set; } = .20;
    public double AmbiguityDistance { get; set; } = .015;
    public double AmbiguityRatio { get; set; } = .15;
    public bool PreserveManual { get; set; } = true;
    public List<int>? AllowedParts { get; set; }
}
public sealed class ArmorPreviewPart
{
    public int Index { get; init; }
    public float[] PartToActor { get; init; } = ArmorGeometry.Identity;
    public bool HasArmor { get; init; }
    public bool ShowNativeBody { get; init; }
    public List<Meshes.Face> ArmorFaces { get; init; } = [];
    public List<Meshes.Face> ReferenceFaces { get; init; } = [];
}
public sealed class ArmorPreviewFrame
{
    public uint SetupId { get; init; }
    public uint AnimationId { get; init; }
    public int Frame { get; init; }
    public List<ArmorPreviewPart> Parts { get; init; } = [];
}
public sealed class ArmorAnimationChoice
{
    public uint Id { get; init; }
    public string Name { get; init; } = "";
    public int FrameCount { get; init; }
    public int LowFrame { get; init; }
    public int HighFrame { get; init; }
    public double FramesPerSecond { get; init; }
    public bool Reverse { get; init; }
    public override string ToString()=>Name+" · "+Id.ToString("X8");
}

/// <summary>Whole-triangle rigid fitting. Suggestions are evidence for review, never skin weights or automatic joint safety.</summary>
public static class ArmorGeometry
{
    public static float[] Identity => [1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1];
    private static readonly JsonSerializerOptions Json = new(){WriteIndented=true,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow};
    private static void Need([DoesNotReturnIf(false)] bool value,string why){if(!value)throw new InvalidDataException(why);}
    private static string Digest(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    private static Vector3 V(float[] a){Need(a!=null&&a.Length==3&&a.All(float.IsFinite),"Expected finite XYZ.");return new(a[0],a[1],a[2]);}
    private static float[] A(Vector3 v)=>[v.X,v.Y,v.Z];
    public static float[] ToArray(Matrix4x4 m)=>[m.M11,m.M12,m.M13,m.M14,m.M21,m.M22,m.M23,m.M24,m.M31,m.M32,m.M33,m.M34,m.M41,m.M42,m.M43,m.M44];
    public static Matrix4x4 Matrix(float[] a)
    {
        Need(a!=null&&a.Length==16&&a.All(x=>float.IsFinite(x)&&Math.Abs(x)<=1e6),"A transform requires16 finite bounded row-vector values.");
        var m=new Matrix4x4(a[0],a[1],a[2],a[3],a[4],a[5],a[6],a[7],a[8],a[9],a[10],a[11],a[12],a[13],a[14],a[15]);
        Need(Math.Abs(m.M14)<1e-6&&Math.Abs(m.M24)<1e-6&&Math.Abs(m.M34)<1e-6&&Math.Abs(m.M44-1)<1e-6&&m.GetDeterminant()>1e-18f&&Matrix4x4.Invert(m,out var inv)&&ToArray(inv).All(float.IsFinite),"Use an invertible positive affine transform; reflections/projective transforms are not supported.");m.M14=m.M24=m.M34=0;m.M44=1;return m;
    }
    private static Vector3 Normal(Vector3 n,Matrix4x4 matrix)
    {
        Need(n.LengthSquared()>1e-20f&&float.IsFinite(n.LengthSquared()),"Invalid source normal.");if(matrix==Matrix4x4.Identity)return n;
        Need(Matrix4x4.Invert(matrix,out var inv),"Singular normal transform.");var result=Vector3.TransformNormal(n,Matrix4x4.Transpose(inv));Need(result.LengthSquared()>1e-20f&&float.IsFinite(result.LengthSquared()),"Invalid transformed normal.");return Vector3.Normalize(result);
    }
    private static Meshes.Corner Corner(ArmorBuilderCorner c,Matrix4x4 m)
    {
        Need(c.UV!=null&&c.UV.Length==2&&c.UV.All(float.IsFinite),"Expected finite UV.");var p=Vector3.Transform(V(c.Position),m);Need(float.IsFinite(p.LengthSquared())&&Math.Max(Math.Abs(p.X),Math.Max(Math.Abs(p.Y),Math.Abs(p.Z)))<=1e6,"Transformed armor position exceeds safe bounds.");return new(p,Normal(V(c.Normal),m),new(c.UV[0],c.UV[1]));
    }
    private static ArmorBuilderTriangle Triangle(Meshes.Face f,int id,int sourceFace=0,int line=0,int sourcePart=-1,string obj="",string group="")=>new(){Id=id,SourceFace=sourceFace,SourceLine=line,SourcePart=sourcePart,Material=f.Material,ObjectName=obj,GroupName=group,Corners=f.Corners.Select(c=>new ArmorBuilderCorner{Position=A(c.Position),Normal=A(c.Normal),UV=[c.UV.X,c.UV.Y]}).ToList()};
    private static Meshes.Face Face(ArmorBuilderTriangle t,Matrix4x4 m)=>new(t.Corners.Select(c=>Corner(c,m)).ToList(),checked((short)t.Material));
    private static string PartName(int i)=>i switch{0=>"Hip /abdomen",1=>"Left upperleg",2=>"Left lowerleg",3=>"Left foot",4=>"Right upperleg",5=>"Right lowerleg",6=>"Right foot",7=>"Lower torso",8=>"Mid torso",9=>"Chest",10=>"Left upperarm",11=>"Left forearm",12=>"Left hand",13=>"Right upperarm",14=>"Right forearm",15=>"Right hand",16=>"Head",_=>$"Accessory {i}"};

    public static ArmorBuilderDocument Create(Engine engine,uint setupId,uint animationId=0,int bindFrame=0)
    {
        Need(setupId>>24==2,"Select a native Setup.");var setup=(Setup)engine.Read(setupId);Need(setup.Parts.Count is >0 and <=256,"Unsupported native part count.");Animation? clip=null;
        if(animationId!=0){Need(animationId>>24==3,"Select a native animation.");clip=(Animation)engine.Read(animationId);}
        else if(setup.DefaultAnimation.DataId!=0){var candidate=(Animation)engine.Read(setup.DefaultAnimation);if(candidate.NumParts==setup.Parts.Count&&candidate.PartFrames.Count>0){clip=candidate;animationId=candidate.Id;}}
        if(clip==null&&animationId==0){uint motionId=ResolveMotion(engine,setup);if(motionId!=0){var motion=(MotionTable)engine.Read(motionId);if(motion.Cycles.TryGetValue(0x003D0003,out var ready)&&ready.Anims.Count==1){var candidate=(Animation)engine.Read(ready.Anims[0].AnimId);if(candidate.NumParts==setup.Parts.Count&&candidate.PartFrames.Count>0){clip=candidate;animationId=candidate.Id;}}}}
        if(clip!=null)Need(clip.NumParts==setup.Parts.Count&&bindFrame>=0&&bindFrame<clip.PartFrames.Count,"The bind clip/frame does not match this rig.");else Need(bindFrame==0,"A placement-only donor has only bind frame0.");
        var pose=RigAnimationEditing.BuildPose(setup,clip,bindFrame);var doc=new ArmorBuilderDocument{SetupId=setupId,AnimationId=animationId,BindFrame=bindFrame};
        Pin(engine,doc,setupId);if(animationId!=0)Pin(engine,doc,animationId);
        for(int i=0;i<setup.Parts.Count;i++){
            Matrix(pose[i].ToArrayCompat());Need(Matrix4x4.Invert(pose[i],out var inv),"Native bind part is not invertible.");uint meshId=setup.Parts[i];var mesh=(GfxObj)engine.Read(meshId);Pin(engine,doc,meshId);
            doc.Parts.Add(new(){Index=i,Name=PartName(i),NativeMeshId=meshId,NativeSurfaceIds=mesh.Surfaces.Select(s=>s.DataId).ToList(),BindToActor=ToArray(pose[i]),ActorToBind=ToArray(inv),ReferenceTriangles=NativeFaces(mesh).Select((f,n)=>Triangle(f,n,n,0,i)).ToList()});
        }
        doc.Warnings.Add("AC armor is rigid per bodypart. Whole triangles are preserved; an automatic assignment cannot guarantee a triangle stays clear of moving joints.");return doc;
    }
    private static uint ResolveMotion(Engine engine,Setup setup)
    {
        if(setup.DefaultMotionTable.DataId!=0)return setup.DefaultMotionTable;uint canonical=setup.Id switch{0x02001A5F=>0x0200196F,0x02001A5E=>0x02001970,0x02001A5D=>0x0200196E,0x02001A5C=>0x0200196D,0x02001A9E=>0x02001A9C,0x02001A96=>0x02001A9D,0x02001A9F=>0x02001AA0,0x02001AA2=>0x02001AA1,_=>setup.Id};
        if(!engine.Dats.Portal.TryGetFileBytes(0x0E000002,out var bytes))return 0;var cg=new CharGen();cg.Unpack(new DatBinReader(bytes));foreach(var heritage in cg.HeritageGroups)foreach(var gender in heritage.Value.Genders){var g=gender.Value;if((uint)g.SetupId==canonical||g.HairStyles.Any(h=>(uint)h.AlternateSetup==canonical))return (uint)heritage.Key==9?(gender.Key==1?0x0900020Eu:0x0900020Du):g.MotionTable;}return 0;
    }
    public static IReadOnlyList<ArmorAnimationChoice> GetAnimationChoices(Engine engine,ArmorBuilderDocument doc)
    {
        var setup=(Setup)engine.Read(doc.SetupId);uint motionId=ResolveMotion(engine,setup);var choices=new List<ArmorAnimationChoice>();if(motionId==0)return choices;var motion=(MotionTable)engine.Read(motionId);
        foreach(var (key,name) in new[]{(0x003D0003,"Ready"),(0x003D0005,"Walk forward"),(0x003D0007,"Run forward")})if(motion.Cycles.TryGetValue(key,out var data))for(int i=0;i<data.Anims.Count;i++){var segment=data.Anims[i];var clip=(Animation)engine.Read(segment.AnimId);if(clip.NumParts!=doc.Parts.Count||clip.PartFrames.Count==0)continue;int low=Math.Max(0,segment.LowFrame),high=(segment.HighFrame<0?clip.PartFrames.Count:Math.Min(clip.PartFrames.Count,segment.HighFrame))-1;if(high<low)continue;choices.Add(new(){Id=clip.Id,Name=name+(data.Anims.Count>1?$" · segment{i+1}":""),FrameCount=clip.PartFrames.Count,LowFrame=low,HighFrame=high,FramesPerSecond=Math.Abs(segment.Framerate),Reverse=segment.Framerate<0});}
        return choices;
    }
    private static void Pin(Engine e,ArmorBuilderDocument d,uint id)
    {
        if(!e.Dats.Portal.TryGetFileBytes(id,out var bytes,false)&&!e.Dats.HighRes.TryGetFileBytes(id,out bytes,false))throw new InvalidDataException($"Missing native record {id:X8}.");d.NativeRecordHashes[JsonFiles.Hex(id)]=Digest(bytes!);
    }
    private static List<Meshes.Face> NativeFaces(GfxObj mesh)
    {
        if(!mesh.Flags.HasFlag(GfxObjFlags.HasDrawing))return [];var result=new List<Meshes.Face>();
        foreach(var polygon in mesh.Polygons.Values){if(!polygon.Stippling.HasFlag(StipplingType.NoPos))Side(false);if(polygon.SidesType==CullMode.Clockwise&&!polygon.Stippling.HasFlag(StipplingType.NoNeg))Side(true);
            void Side(bool back){var order=Enumerable.Range(0,polygon.VertexIds.Count);if(back)order=order.Reverse();var uvs=back?polygon.NegUVIndices:polygon.PosUVIndices;var corners=order.Select(i=>{var v=mesh.VertexArray.Vertices[unchecked((ushort)polygon.VertexIds[i])];var uv=i<uvs.Count&&uvs[i]<v.UVs.Count?v.UVs[uvs[i]]:new Vec2Duv();return new Meshes.Corner(v.Origin,back?-v.Normal:v.Normal,new(uv.U,uv.V));}).ToArray();for(int i=1;i<corners.Length-1;i++)result.Add(new([corners[0],corners[i],corners[i+1]],back?polygon.NegSurface:polygon.PosSurface));}}
        return result;
    }

    public static void ImportObj(ArmorBuilderDocument doc,string path)
    {
        path=Path.GetFullPath(path);Need(new FileInfo(path).Length<=64*1024*1024,"OBJ exceeds64MiB.");var materials=new List<ArmorBuilderMaterial>();var indices=new Dictionary<string,int>(StringComparer.Ordinal);var normalized=new StringBuilder();var origins=new List<(int Face,int Line,string Obj,string Group)>();var warnings=new List<string>();string objectName="",groupName="";int sourceFace=0,lineNumber=0;
        int Material(string name){if(indices.TryGetValue(name,out int n))return n;Need(materials.Count<32767,"Too many material groups.");n=materials.Count;indices.Add(name,n);materials.Add(new(){Index=n,Name=name});return n;}
        Material("Default");var libraries=new List<string>();
        foreach(string raw in File.ReadLines(path)){
            lineNumber++;var fields=raw.Split('#')[0].Trim().Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);if(fields.Length==0){normalized.AppendLine(raw);continue;}
            if(fields[0]=="usemtl"){string name=string.Join(' ',fields.Skip(1));Need(name.Length>0,$"Missing material at line{lineNumber}.");normalized.AppendLine("usemtl ac_slot_"+Material(name));}
            else{normalized.AppendLine(raw);if(fields[0]=="o")objectName=string.Join(' ',fields.Skip(1));if(fields[0]=="g")groupName=string.Join(' ',fields.Skip(1));if(fields[0]=="mtllib")libraries.Add(string.Join(' ',fields.Skip(1)).Trim('"'));if(fields[0]=="f"){for(int k=1;k<fields.Length-2;k++)origins.Add((sourceFace,lineNumber,objectName,groupName));sourceFace++;}}
        }
        string temp=Path.Combine(Path.GetTempPath(),"acarmor-"+Guid.NewGuid().ToString("N")+".obj");List<Meshes.Face> parsed;
        try{File.WriteAllText(temp,normalized.ToString());parsed=Meshes.Parse(temp,materials.Count);}finally{if(File.Exists(temp))File.Delete(temp);}
        Need(origins.Count==parsed.Count,"OBJ triangle provenance differs from parser output.");
        foreach(string library in libraries){string? file=Within(Path.GetDirectoryName(path)!,library);if(file==null||!File.Exists(file)){warnings.Add("MTL unavailable/outside source folder: "+library);continue;}Need(new FileInfo(file).Length<=4*1024*1024,"MTL exceeds4MiB.");ArmorBuilderMaterial? current=null;
            foreach(string raw in File.ReadLines(file)){var line=raw.Split('#')[0].Trim();int split=line.IndexOfAny([' ','\t']);string key=split<0?line:line[..split],value=split<0?"":line[(split+1)..].Trim();if(key=="newmtl")current=indices.TryGetValue(value,out int index)?materials[index]:null;else if(key=="map_Kd"&&current!=null){string? png=Within(Path.GetDirectoryName(file)!,value.Trim('"'));if(png!=null&&File.Exists(png)){current.TexturePath=png;current.TextureSHA256=Engine.Hash(png);}else warnings.Add("Diffuse texture needs manual selection: "+value);}}
        }
        var triangles=parsed.Select((f,i)=>Triangle(f,i,origins[i].Face,origins[i].Line,-1,origins[i].Obj,origins[i].Group)).ToList();ValidateTriangles(triangles,materials.Count);
        doc.SourceObjPath=path;doc.SourceSHA256=Engine.Hash(path);doc.NativeClothingTableId=0;doc.SourceTransform=Identity;doc.PreserveBodyUnderlay=true;doc.Materials=materials;doc.Triangles=triangles;doc.Assignments=triangles.Select(t=>new ArmorTriangleAssignment{TriangleId=t.Id}).ToList();foreach(var p in doc.Parts){p.FitTransform=Identity;p.PreserveBodyUnderlay=true;}doc.Warnings=doc.Warnings.Take(1).Concat(warnings).Distinct().ToList();
    }
    private static string? Within(string folder,string relative)
    {
        if(string.IsNullOrWhiteSpace(relative)||Path.IsPathRooted(relative))return null;string root=Path.GetFullPath(folder)+Path.DirectorySeparatorChar,p=Path.GetFullPath(Path.Combine(folder,relative));return p.StartsWith(root,StringComparison.OrdinalIgnoreCase)?p:null;
    }
    public static void ImportNativeExample(Engine engine,ArmorBuilderDocument doc,uint clothingTableId)
    {
        Need(clothingTableId>>24==0x10,"Select a native clothing table.");var ct=(ClothingTable)engine.Read(clothingTableId);Need(ct.ClothingBaseEffects.TryGetValue(doc.SetupId,out var row),"This donor has no exact clothing row for the selected Setup.");var triangles=new List<ArmorBuilderTriangle>();var materials=new List<ArmorBuilderMaterial>();var map=new Dictionary<(uint,uint,uint),int>();var assignments=new List<ArmorTriangleAssignment>();
        foreach(var effect in row!.CloObjectEffects.OrderBy(x=>x.Index)){
            Need(effect.Index<doc.Parts.Count,"Native donor part index is outside the target rig.");var part=doc.Parts[(int)effect.Index];uint meshId=effect.ModelId.DataId!=0?effect.ModelId.DataId:part.NativeMeshId;var mesh=(GfxObj)engine.Read(meshId);Pin(engine,doc,meshId);var native=NativeFaces(mesh);
            foreach(var f in native){uint sfId=mesh.Surfaces[f.Material];var sf=(Surface)engine.Read(sfId);uint texture=sf.OrigTextureId;var change=effect.CloTextureEffects.LastOrDefault(t=>t.OldTexture.DataId==texture);if(change!=null)texture=change.NewTexture;uint palette=sf.OrigPaletteId;var key=(sfId,texture,palette);
                if(!map.TryGetValue(key,out int mat)){mat=materials.Count;map.Add(key,mat);materials.Add(new(){Index=mat,Name=$"Native {sfId:X8}/{texture:X8}",NativeSurfaceId=sfId,NativeTextureId=texture,NativePaletteId=palette,NativeClothingTableId=clothingTableId,UseNativeTexture=true});}
                var fitted=new Meshes.Face(f.Corners.Select(c=>new Meshes.Corner(Vector3.Transform(c.Position,Matrix(part.BindToActor)),Normal(c.Normal,Matrix(part.BindToActor)),c.UV)).ToList(),checked((short)mat));int id=triangles.Count;triangles.Add(Triangle(fitted,id,id,0,part.Index,$"NativePart_{part.Index}",part.Name));assignments.Add(new(){TriangleId=id,PartIndex=part.Index,Manual=true,NeedsReview=false});
            }
        }
        Need(triangles.Count>0,"Native donor contains no drawable replacement triangles.");ValidateTriangles(triangles,materials.Count);doc.Triangles=triangles;doc.Materials=materials;doc.Assignments=assignments;doc.SourceTransform=Identity;doc.SourceObjPath="";doc.SourceSHA256=Digest(Engine.Pack(ct));doc.NativeClothingTableId=clothingTableId;doc.PreserveBodyUnderlay=false;Pin(engine,doc,clothingTableId);foreach(var p in doc.Parts)p.FitTransform=Identity;
    }
    public static List<Meshes.Face> GetSourceFaces(ArmorBuilderDocument doc)=>doc.Triangles.Select(t=>Face(t,Matrix(doc.SourceTransform))).ToList();
    public static List<Meshes.Face> GetReferenceFaces(ArmorBuilderDocument doc,int partIndex,bool actorSpace=true)
    {var part=Part(doc,partIndex);return part.ReferenceTriangles.Select(t=>Face(t,actorSpace?Matrix(part.BindToActor):Matrix4x4.Identity)).ToList();}
    public static List<Meshes.Face> GetPartFaces(ArmorBuilderDocument doc,int partIndex)
    {
        var part=Part(doc,partIndex);var ids=doc.Assignments.Where(a=>a.PartIndex==partIndex).Select(a=>a.TriangleId).ToHashSet();var m=Matrix(doc.SourceTransform)*Matrix(part.ActorToBind)*Matrix(part.FitTransform);return doc.Triangles.Where(t=>ids.Contains(t.Id)).Select(t=>Face(t,m)).ToList();
    }
    private static ArmorBuilderPart Part(ArmorBuilderDocument d,int index)=>d.Parts.SingleOrDefault(p=>p.Index==index)??throw new InvalidDataException("Unknown native part index.");
    public static void SetSourceTransform(ArmorBuilderDocument doc,float[] values){Matrix(values);doc.SourceTransform=(float[])values.Clone();foreach(var a in doc.Assignments){a.NeedsReview=true;a.Distance=null;a.DistanceGap=null;}}
    public static void SetPartFit(ArmorBuilderDocument doc,int partIndex,float[] values){Matrix(values);Part(doc,partIndex).FitTransform=(float[])values.Clone();}
    public static void Reassign(ArmorBuilderDocument doc,IEnumerable<int> triangleIds,int partIndex)
    {
        if(partIndex!=-1)Part(doc,partIndex);var ids=triangleIds.Distinct().ToArray();Need(ids.Length>0&&ids.All(id=>doc.Triangles.Any(t=>t.Id==id)),"Select existing source triangles.");foreach(int id in ids){var a=doc.Assignments.Single(x=>x.TriangleId==id);a.PartIndex=partIndex;a.Manual=true;a.NeedsReview=partIndex<0;a.Distance=null;a.DistanceGap=null;}
    }
    public static ArmorPreviewFrame BuildPreviewFrame(Engine engine,ArmorBuilderDocument doc,uint animationId,int frame)
    {
        var setup=(Setup)engine.Read(doc.SetupId);Need(setup.Parts.Count==doc.Parts.Count,"Target Setup changed.");Animation? clip=animationId==0?null:(Animation)engine.Read(animationId);var pose=RigAnimationEditing.BuildPose(setup,clip,frame);return new(){SetupId=doc.SetupId,AnimationId=animationId,Frame=frame,Parts=doc.Parts.Select(p=>{var faces=GetPartFaces(doc,p.Index);return new ArmorPreviewPart{Index=p.Index,PartToActor=ToArray(pose[p.Index]),ArmorFaces=faces,ReferenceFaces=GetReferenceFaces(doc,p.Index,false),HasArmor=faces.Count>0,ShowNativeBody=faces.Count==0||(doc.PreserveBodyUnderlay&&p.PreserveBodyUnderlay)};}).ToList()};
    }

    public static void SuggestAssignments(ArmorBuilderDocument doc,ArmorAssignmentOptions? options=null)
    {
        options??=new();Need(double.IsFinite(options.MaximumDistance)&&options.MaximumDistance>0&&double.IsFinite(options.AmbiguityDistance)&&options.AmbiguityDistance>=0&&double.IsFinite(options.AmbiguityRatio)&&options.AmbiguityRatio>=0,"Invalid assignment thresholds.");
        var allowed=options.AllowedParts?.ToHashSet()??doc.Parts.Where(p=>p.Index<=16&&p.ReferenceTriangles.Count>0).Select(p=>p.Index).ToHashSet();Need(allowed.Count>0&&allowed.All(i=>doc.Parts.Any(p=>p.Index==i)),"Select drawable native bodyparts for assignment.");
        var references=doc.Parts.Where(p=>allowed.Contains(p.Index)).SelectMany(p=>GetReferenceFaces(doc,p.Index).Select(f=>new RefTri(p.Index,f.Corners[0].Position,f.Corners[1].Position,f.Corners[2].Position))).ToArray();Need(references.Length>0,"No donor surface triangles are available.");var tree=new Node(references);var transform=Matrix(doc.SourceTransform);var assignments=doc.Assignments.ToDictionary(a=>a.TriangleId);
        foreach(var triangle in doc.Triangles){var p=triangle.Corners.Select(c=>Vector3.Transform(V(c.Position),transform)).ToArray();var samples=p.Append((p[0]+p[1]+p[2])/3).ToArray();var queries=samples.Select(tree.NearestParts).ToArray();var nearest=queries[3].OrderBy(x=>x.Value).ThenBy(x=>x.Key).ToArray();int best=nearest[0].Key;double distance=Math.Sqrt(nearest[0].Value),second=nearest.Length>1?Math.Sqrt(nearest[1].Value):double.PositiveInfinity;var assignment=assignments[triangle.Id];bool manual=options.PreserveManual&&assignment.Manual&&assignment.PartIndex>=0;
            if(!manual)assignment.PartIndex=distance<=options.MaximumDistance?best:-1;assignment.Distance=distance;assignment.AlternativePart=nearest.Length>1?nearest[1].Key:-1;assignment.DistanceGap=double.IsFinite(second)?second-distance:null;assignment.Ambiguous=double.IsFinite(second)&&(second-distance<=options.AmbiguityDistance||second-distance<=Math.Max(distance,1e-8)*options.AmbiguityRatio);assignment.CrossesPartBoundary=queries.Select(q=>q.OrderBy(x=>x.Value).ThenBy(x=>x.Key).First().Key).Distinct().Count()>1;assignment.NeedsReview=assignment.PartIndex<0||assignment.Ambiguous||assignment.CrossesPartBoundary||(manual&&assignment.PartIndex!=best);if(!manual)assignment.Manual=false;
        }
    }
    private readonly record struct RefTri(int Part,Vector3 A,Vector3 B,Vector3 C)
    {public Vector3 Min=>Vector3.Min(A,Vector3.Min(B,C));public Vector3 Max=>Vector3.Max(A,Vector3.Max(B,C));public Vector3 Center=>(A+B+C)/3;}
    private sealed class Node
    {
        readonly Vector3 min,max;readonly Node? left,right;readonly RefTri[]? triangles;
        public Node(RefTri[] list){min=list.Select(t=>t.Min).Aggregate(Vector3.Min);max=list.Select(t=>t.Max).Aggregate(Vector3.Max);if(list.Length<=12){triangles=list;return;}var size=max-min;int axis=size.X>=size.Y&&size.X>=size.Z?0:size.Y>=size.Z?1:2;float Key(RefTri t)=>axis==0?t.Center.X:axis==1?t.Center.Y:t.Center.Z;var sorted=list.OrderBy(Key).ThenBy(t=>t.Part).ToArray();int half=sorted.Length/2;left=new(sorted[..half]);right=new(sorted[half..]);}
        double Bound(Vector3 p){double x=Math.Max(Math.Max(min.X-p.X,0),p.X-max.X),y=Math.Max(Math.Max(min.Y-p.Y,0),p.Y-max.Y),z=Math.Max(Math.Max(min.Z-p.Z,0),p.Z-max.Z);return x*x+y*y+z*z;}
        public Dictionary<int,double> NearestParts(Vector3 p){var result=new Dictionary<int,double>();Visit(p,result);return result;}
        void Visit(Vector3 p,Dictionary<int,double> values){double cutoff=values.Count<2?double.PositiveInfinity:values.Values.Order().Skip(1).First();if(Bound(p)>cutoff)return;if(triangles!=null){foreach(var t in triangles){double d=DistanceSquared(p,t.A,t.B,t.C);if(d<values.GetValueOrDefault(t.Part,double.PositiveInfinity))values[t.Part]=d;}return;}var first=left!;var second=right!;if(first.Bound(p)>second.Bound(p))(first,second)=(second,first);first.Visit(p,values);second.Visit(p,values);}
    }
    // Ericson closest-point regions, using double scalar arithmetic for comparisons.
    public static double DistanceSquared(Vector3 p,Vector3 a,Vector3 b,Vector3 c)
    {
        static double Dot(Vector3 x,Vector3 y)=>(double)x.X*y.X+(double)x.Y*y.Y+(double)x.Z*y.Z;static double D(Vector3 x)=>Dot(x,x);
        var ab=b-a;var ac=c-a;var ap=p-a;double d1=Dot(ab,ap),d2=Dot(ac,ap);if(d1<=0&&d2<=0)return D(ap);var bp=p-b;double d3=Dot(ab,bp),d4=Dot(ac,bp);if(d3>=0&&d4<=d3)return D(bp);double vc=d1*d4-d3*d2;if(vc<=0&&d1>=0&&d3<=0)return D(p-(a+ab*(float)(d1/(d1-d3))));var cp=p-c;double d5=Dot(ab,cp),d6=Dot(ac,cp);if(d6>=0&&d5<=d6)return D(cp);double vb=d5*d2-d1*d6;if(vb<=0&&d2>=0&&d6<=0)return D(p-(a+ac*(float)(d2/(d2-d6))));double va=d3*d6-d5*d4;if(va<=0&&d4-d3>=0&&d5-d6>=0)return D(p-(b+(c-b)*(float)((d4-d3)/((d4-d3)+(d5-d6)))));double denominator=va+vb+vc;Need(denominator>0,"Degenerate donor triangle.");return D(p-(a+ab*(float)(vb/denominator)+ac*(float)(vc/denominator)));
    }

    public static ArmorBuilderDocument Clone(ArmorBuilderDocument doc)=>JsonSerializer.Deserialize<ArmorBuilderDocument>(JsonSerializer.Serialize(doc,Json),Json)!;
    public static void Save(ArmorBuilderDocument doc,string path){Validate(doc);string full=Path.GetFullPath(path);Directory.CreateDirectory(Path.GetDirectoryName(full)!);string temp=full+"."+Guid.NewGuid().ToString("N")+".tmp";try{File.WriteAllText(temp,JsonSerializer.Serialize(doc,Json)+"\n",new UTF8Encoding(false));File.Move(temp,full,true);}finally{if(File.Exists(temp))File.Delete(temp);}}
    public static ArmorBuilderDocument Load(string path){Need(new FileInfo(path).Length<=128*1024*1024,"Armor session exceeds128MiB.");var doc=JsonSerializer.Deserialize<ArmorBuilderDocument>(File.ReadAllText(path),Json)??throw new InvalidDataException("Empty armor session.");Validate(doc);return doc;}
    public static void Validate(ArmorBuilderDocument doc)
    {
        Need(doc.Version==1&&doc.SetupId>>24==2&&doc.Parts.Count is >0 and <=256&&doc.Parts.Select(p=>p.Index).SequenceEqual(Enumerable.Range(0,doc.Parts.Count)),"Invalid armor session/part identities.");Matrix(doc.SourceTransform);Need(doc.Materials.Select(m=>m.Index).SequenceEqual(Enumerable.Range(0,doc.Materials.Count)),"Material slots must remain dense/source ordered.");ValidateTriangles(doc.Triangles,doc.Materials.Count);
        Need(doc.Assignments.Count==doc.Triangles.Count&&doc.Assignments.Select(a=>a.TriangleId).Distinct().Count()==doc.Triangles.Count&&doc.Assignments.All(a=>doc.Triangles.Any(t=>t.Id==a.TriangleId)&&a.PartIndex>=-1&&a.PartIndex<doc.Parts.Count&&(a.Distance==null||double.IsFinite(a.Distance.Value))&&(a.DistanceGap==null||double.IsFinite(a.DistanceGap.Value))),"Invalid or duplicate triangle assignment.");
        foreach(var part in doc.Parts){var bind=Matrix(part.BindToActor);var inverse=Matrix(part.ActorToBind);Need(ToArray(bind*inverse).Zip(Identity).All(p=>Math.Abs(p.First-p.Second)<.002),"Bind/inverse mismatch.");Matrix(part.FitTransform);ValidateTriangles(part.ReferenceTriangles,Math.Max(1,part.NativeSurfaceIds.Count));}
    }
    public static void VerifyNativeHashes(Engine engine,ArmorBuilderDocument doc)=>ValidateNative(doc,engine);
    public static void ValidateNative(ArmorBuilderDocument doc,Engine engine)
    {
        Validate(doc);Need(doc.NativeRecordHashes.Count>0,"Session has no native source binding.");
        foreach(var pin in doc.NativeRecordHashes){uint id=System.Convert.ToUInt32(pin.Key.StartsWith("0x",StringComparison.OrdinalIgnoreCase)?pin.Key[2..]:pin.Key,16);var current=new ArmorBuilderDocument();Pin(engine,current,id);Need(current.NativeRecordHashes[JsonFiles.Hex(id)]==pin.Value,$"Native source changed: {id:X8}.");}
        var expected=Create(engine,doc.SetupId,doc.AnimationId,doc.BindFrame);Need(expected.AnimationId==doc.AnimationId,"Session bind animation changed.");
        foreach(var p in doc.Parts){var q=expected.Parts[p.Index];Need(p.NativeMeshId==q.NativeMeshId&&p.NativeSurfaceIds.SequenceEqual(q.NativeSurfaceIds)&&p.BindToActor.SequenceEqual(q.BindToActor)&&p.ActorToBind.SequenceEqual(q.ActorToBind),$"Native part/bind matrix changed: {p.Index}.");Need(p.ReferenceTriangles.Count==q.ReferenceTriangles.Count,$"Native reference triangle count changed: {p.Index}.");for(int i=0;i<p.ReferenceTriangles.Count;i++){var a=p.ReferenceTriangles[i];var b=q.ReferenceTriangles[i];Need(a.Material==b.Material&&a.Corners.Zip(b.Corners).All(c=>c.First.Position.SequenceEqual(c.Second.Position)&&c.First.Normal.SequenceEqual(c.Second.Normal)&&c.First.UV.SequenceEqual(c.Second.UV)),$"Native reference geometry changed: part{p.Index} triangle{i}.");}}
    }
    private static void ValidateTriangles(List<ArmorBuilderTriangle> triangles,int materials)
    {
        Need(triangles.Count<=100000&&triangles.Select(t=>t.Id).SequenceEqual(Enumerable.Range(0,triangles.Count)),"Triangle identities must remain dense and source ordered.");foreach(var t in triangles){Need(t.Material>=0&&t.Material<materials&&t.Corners.Count==3,"Invalid triangle/material identity.");var f=Face(t,Matrix4x4.Identity);Need(Vector3.Cross(f.Corners[1].Position-f.Corners[0].Position,f.Corners[2].Position-f.Corners[0].Position).LengthSquared()>=1e-14f,"Zero-area source triangle.");}
    }
    public static void ExportMannequin(ArmorBuilderDocument doc,string newFolder)
    {
        Need(!Directory.Exists(newFolder)&&!File.Exists(newFolder),"Choose a new mannequin folder.");Validate(doc);Directory.CreateDirectory(newFolder);var faces=new List<Meshes.Face>();foreach(var part in doc.Parts)foreach(var f in GetReferenceFaces(doc,part.Index))faces.Add(f with{Material=checked((short)part.Index)});WriteObj(faces,Path.Combine(newFolder,"Native-Mannequin.obj"),"Native-Mannequin.mtl");File.WriteAllText(Path.Combine(newFolder,"Native-Mannequin.mtl"),string.Join("\n",doc.Parts.Select(p=>$"newmtl ac_slot_{p.Index}\nKd 0.65 0.68 0.72\nd 1\n")));File.WriteAllText(Path.Combine(newFolder,"reference.json"),JsonSerializer.Serialize(new{doc.SetupId,doc.AnimationId,doc.BindFrame,doc.NativeRecordHashes,PartNames=doc.Parts.Select(p=>new{p.Index,p.Name,p.NativeMeshId,p.BindToActor})},Json));
    }
    public static void WriteObj(IEnumerable<Meshes.Face> faces,string path,string? materialLibrary=null)
    {
        using var w=new StreamWriter(path,false,new UTF8Encoding(false));w.WriteLine("# Native local coordinates, Zup; OBJ V flipped from native once.");if(materialLibrary!=null)w.WriteLine("mtllib "+materialLibrary);int index=1;foreach(var f in faces){Need(f.Corners.Count==3,"Only complete triangles can be exported.");w.WriteLine("usemtl ac_slot_"+f.Material);foreach(var c in f.Corners){w.WriteLine(FormattableString.Invariant($"v {c.Position.X:R} {c.Position.Y:R} {c.Position.Z:R}"));w.WriteLine(FormattableString.Invariant($"vt {c.UV.X:R} {1-c.UV.Y:R}"));w.WriteLine(FormattableString.Invariant($"vn {c.Normal.X:R} {c.Normal.Y:R} {c.Normal.Z:R}"));}w.WriteLine($"f {index}/{index}/{index} {index+1}/{index+1}/{index+1} {index+2}/{index+2}/{index+2}");index+=3;}
    }
    private static float[] ToArrayCompat(this Matrix4x4 m)=>ToArray(m);
}
