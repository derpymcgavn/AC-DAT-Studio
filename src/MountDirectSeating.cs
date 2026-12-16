using System.Numerics;
using System.Text.Json;
using DatReaderWriter.DBObjs;

namespace ACAssetTool;

/// <summary>Fits the sampled rider to the actual animated DAT back triangles without changing native gait poses.</summary>
public static class MountDirectSeating
{
    public sealed record ContactReport(string Key,string Method,int RemovedTackParts,int Frames,float MinimumOriginalGap,float MaximumOriginalGap,float MinimumFinalGap,float MaximumFinalGap,float MaximumRiderShift,int SurfaceMisses,float MaximumRiderRollRadians,float MaximumRollFrameStep,float MaximumLoopRollStep,int LegIkFrames,float MaximumLegIkCorrection,float MaximumLegBoneLengthError,float[] LeftFootPlantOffset,float[] RightFootPlantOffset)
    {public bool ContinuityReviewRequired=>MaximumRollFrameStep>.1f||MaximumLoopRollStep>MaximumRollFrameStep+.005f;}
    public sealed record Report(bool Passed,string BakeFile,string InputBakeHash,string ToolAssemblyHash,List<ContactReport> Profiles);
    private readonly struct Triangle
    {
        public readonly Vector3 A,B,C;
        public readonly float MinX,MaxX,MinY,MaxY;
        public readonly double Area,Zx,Zy;
        public Triangle(Vector3 a,Vector3 b,Vector3 c)
        {
            A=a;B=b;C=c;MinX=Math.Min(a.X,Math.Min(b.X,c.X));MaxX=Math.Max(a.X,Math.Max(b.X,c.X));MinY=Math.Min(a.Y,Math.Min(b.Y,c.Y));MaxY=Math.Max(a.Y,Math.Max(b.Y,c.Y));
            double ux=(double)b.X-a.X,uy=(double)b.Y-a.Y,uz=(double)b.Z-a.Z,vx=(double)c.X-a.X,vy=(double)c.Y-a.Y,vz=(double)c.Z-a.Z;
            Area=ux*vy-uy*vx;Zx=-(uy*vz-uz*vy)/Area;Zy=-(uz*vx-ux*vz)/Area;
        }
        public Vector3 Point(int index)=>index==0?A:index==1?B:C;
        public double Z(float x,float y)=>A.Z+Zx*((double)x-A.X)+Zy*((double)y-A.Y);
        public bool Contains(Vector3 p)
        {
            double sign=Area>0?1:-1,epsilon=Math.Max(1e-14,Math.Abs(Area)*.000001);
            static double Edge(Vector3 a,Vector3 b,Vector3 point)=>((double)b.X-a.X)*((double)point.Y-a.Y)-((double)b.Y-a.Y)*((double)point.X-a.X);
            return Edge(A,B,p)*sign>=-epsilon&&Edge(B,C,p)*sign>=-epsilon&&Edge(C,A,p)*sign>=-epsilon;
        }
    }
    private static readonly Dictionary<string,int> Seats=new(StringComparer.OrdinalIgnoreCase)
    {
        ["gromnie"]=0,["cow"]=0,["auroch"]=0,["chicken"]=0,["rabbit"]=0,["grievver"]=0,
        ["mukkir"]=1,["shreth"]=0,["mattekar"]=0,["reedshark"]=0,["siraluun"]=0
    };
    private const float Clearance=.008f;

    public static Report CreateBake(string source,string bakePath,string newFolder)
    {
        if(Directory.Exists(newFolder)||File.Exists(newFolder))throw new IOException("Choose a new direct-seat output folder.");
        var document=MountAssets.Load(bakePath);
        string inputHash=Engine.Hash(bakePath),toolHash=Engine.Hash(typeof(MountDirectSeating).Assembly.Location);
        document.PoseSourceHashes["Adapters/Direct-seat input bake.json"]=inputHash;
        document.PoseSourceHashes["Adapters/Direct-seat tool assembly"]=toolHash;
        using var engine=new Engine(source);
        if(!Engine.Hash(Path.Combine(source,"client_portal.dat")).Equals(document.SourcePortalHash,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("The source DAT does not match the sampled bake.");
        var meshes=new Dictionary<uint,GfxObj>();
        GfxObj Mesh(uint id)=>meshes.TryGetValue(id,out var found)?found:meshes[id]=(GfxObj)engine.Read(id);
        var reports=new List<ContactReport>();
        foreach(var profile in document.Profiles)
        {
            string key=string.IsNullOrWhiteSpace(profile.BaseProfileKey)?profile.Key.EndsWith("-female",StringComparison.OrdinalIgnoreCase)?profile.Key[..^7]:profile.Key:profile.BaseProfileKey;
            if(profile.SeatPartIndex==null&&!Seats.ContainsKey(key)&&key is not ("carenziskates" or "asheron" or "baelzharon" or "festivuscarpet" or "isinduledisc"))throw new InvalidDataException("No validated direct-seat rule exists for mount profile '"+profile.Key+"'.");
            profile.BaseProfileKey=key;profile.VariantName="Native";
            int removed=profile.Parts.Count(p=>p.ObjFile!=null);
            int[] kept=profile.Parts.Select((p,i)=>(p,i)).Where(x=>x.p.ObjFile==null).Select(x=>x.i).ToArray();
            if(kept.Take(profile.RiderPartCount).Where((index,i)=>index!=i).Any())throw new InvalidDataException("Generated tack unexpectedly occupies a rider slot.");
            foreach(var clip in profile.Clips)clip.Frames=clip.Frames.Select(frame=>kept.Select(index=>frame[index]).ToList()).ToList();
            profile.Parts=kept.Select(index=>profile.Parts[index]).ToList();
            float minBefore=float.PositiveInfinity,maxBefore=float.NegativeInfinity,minAfter=float.PositiveInfinity,maxAfter=float.NegativeInfinity,maxShift=0;
            int frames=0,misses=0,ikFrames=0;float maxIkCorrection=0,maxBoneError=0;
            var rolls=new List<float>();
            var clipStarts=profile.Clips.Select(c=>c.Frames[0]).ToHashSet();
            Vector3[] footPlant=[Vector3.Zero,Vector3.Zero];
            if(key=="carenziskates")
            {
                int mountParts=((Setup)engine.Read(profile.MountSetupId)).Parts.Count;
                for(int side=0;side<2;side++)
                {
                    int heel=side==0?3:7,toe=heel+1,back=profile.RiderPartCount+side*mountParts+1;
                    bool Supports(Vector3 delta)
                    {
                        foreach(var testFrame in profile.Clips.SelectMany(c=>c.Frames))
                        {
                            var oldHeel=testFrame[heel].Position;var oldToe=testFrame[toe].Position;
                            try
                            {
                                testFrame[heel].Position=Vec(V(oldHeel)+delta);testFrame[toe].Position=Vec(V(oldToe)+delta);
                                if(!ContactGap(profile,testFrame,[heel,toe],WorldTriangles(profile,testFrame,back,Mesh),Mesh,out _))return false;
                            }
                            finally{testFrame[heel].Position=oldHeel;testFrame[toe].Position=oldToe;}
                        }
                        return true;
                    }
                    if(Supports(Vector3.Zero))continue;
                    // A constant body-specific plant avoids a new per-frame lateral
                    // wobble. Keep the source foot orientation and both bone lengths.
                    bool found=false;
                    foreach(float amount in Enumerable.Range(1,12).Select(i=>i*.01f))
                    {
                        foreach(float sign in new[]{1f,-1f})
                        {
                            var candidate=Vector3.UnitY*(amount*sign);
                            if(!Supports(candidate))continue;
                            var inset=Vector3.UnitY*(Math.Min(.12f,amount+.01f)*sign);
                            footPlant[side]=Supports(inset)?inset:candidate;found=true;break;
                        }
                        if(found)break;
                    }
                    if(!found)throw new InvalidDataException($"The native {profile.RiderKey} foot needs a reviewed skate stance beyond the bounded12cm planting search.");
                }
                if(footPlant.Any(v=>v!=Vector3.Zero))ValidateLegMap();
            }
            string method="Preserved native carry/platform pose";
            foreach(var frame in profile.Clips.SelectMany(c=>c.Frames))
            {
                frames++;
                float riderRoll=0;
                if(profile.SeatPartIndex is { } explicitSeat||Seats.ContainsKey(key))
                {
                    int seat=profile.SeatPartIndex??Seats[key];
                    method="Bareback: actual animated seat-part triangles to pelvis underside";
                    int mountPart=profile.RiderPartCount+seat;
                    var surface=WorldTriangles(profile,frame,mountPart,Mesh);
                    if(!ContactGap(profile,frame,[0],surface,Mesh,out float before))throw new InvalidDataException($"The sampled {profile.Key} pelvis has no overlap with its native seat-part surface (frame{frames}).");
                    float shift=Clearance-before;
                    ShiftRider(profile,frame,shift);
                    _=ContactGap(profile,frame,[0],surface,Mesh,out float after);
                    Record(before,after,shift);
                }
                else if(key=="carenziskates")
                {
                    method=new[]{3,4,7,8}.Any(part=>profile.Parts[part].MeshId==0x010001EC)
                        ?"Native spectral foot-slot anchors: source placeholder triangles aligned to animated Carenzi backs; no visible boot contact is claimed"
                        :"Bare Carenzi backs: bounded rider roll, height and source-length knee flex fit both boot soles to animated native back triangles";
                    int mountParts=((Setup)engine.Read(profile.MountSetupId)).Parts.Count;
                    bool plantedLeg=footPlant.Any(v=>v!=Vector3.Zero);
                    for(int side=0;side<2;side++)
                    {
                        var delta=footPlant[side];maxIkCorrection=Math.Max(maxIkCorrection,delta.Length());
                        maxBoneError=Math.Max(maxBoneError,side==0?MountSkateLegIk.MoveFoot(frame,1,2,3,4,25,delta):MountSkateLegIk.MoveFoot(frame,5,6,7,8,26,delta));
                    }
                    var contacts=new List<float>();
                    var surfaces=new List<List<Triangle>>();
                    foreach(var (heel,toe,mountPart) in new[]{(3,4,profile.RiderPartCount+1),(7,8,profile.RiderPartCount+mountParts+1)})
                    {
                        var surface=WorldTriangles(profile,frame,mountPart,Mesh);surfaces.Add(surface);
                        if(!ContactGap(profile,frame,[heel,toe],surface,Mesh,out float gap)){misses++;continue;}
                        contacts.Add(gap);
                    }
                    if(contacts.Count!=2)throw new InvalidDataException($"A Carenzi boot is outside its native back surface in {profile.Key}, stored frame{frames}.");
                    var original=frame.Take(profile.RiderPartCount).Select(t=>new TransformEdit {Position=t.Position.ToArray(),Rotation=t.Rotation.ToArray()}).ToArray();
                    // Roll about the support line between the boots. A pelvis pivot
                    // would slide both feet sideways off the narrow animated backs.
                    Vector3 pivot=(V(frame[3].Position)+V(frame[7].Position))*.5f;
                    pivot.Z=(Vertices(profile,frame,3,Mesh).Concat(Vertices(profile,frame,4,Mesh)).Min(v=>v.Z)+Vertices(profile,frame,7,Mesh).Concat(Vertices(profile,frame,8,Mesh)).Min(v=>v.Z))*.5f;
                    float[] GapAt(float angle)
                    {
                        var rotation=Quaternion.CreateFromAxisAngle(Vector3.UnitY,angle);
                        for(int i=0;i<original.Length;i++)
                        {
                            var position=Vector3.Transform(V(original[i].Position)-pivot,rotation)+pivot;
                            var orientation=Quaternion.Normalize(rotation*Q(original[i].Rotation));
                            frame[i].Position=[position.X,position.Y,position.Z];frame[i].Rotation=[orientation.X,orientation.Y,orientation.Z,orientation.W];
                        }
                        if(!ContactGap(profile,frame,[3,4],surfaces[0],Mesh,out float left)||!ContactGap(profile,frame,[7,8],surfaces[1],Mesh,out float right))throw new InvalidDataException("A rolled Carenzi boot loses its native back contact.");
                        return [left,right];
                    }
                    riderRoll=rolls.Count>0&&!clipStarts.Contains(frame)?rolls[^1]:0;
                    float preferredRoll=riderRoll;
                    float[] fitted;
                    bool legIk=false;
                    try{fitted=GapAt(riderRoll);}catch(InvalidDataException){riderRoll=0;fitted=contacts.ToArray();}
                    for(int iteration=0;iteration<9;iteration++)
                    {
                        try
                        {
                        float difference=fitted[0]-fitted[1];if(Math.Abs(difference)<.00002f)break;
                        float test=Math.Min(.349f,riderRoll+.001f);var testGaps=GapAt(test);
                        float derivative=(testGaps[0]-testGaps[1]-difference)/(test-riderRoll);
                        if(!float.IsFinite(derivative)||Math.Abs(derivative)<.05f)break;
                        riderRoll=Math.Clamp(riderRoll-difference/derivative,-.348f,.348f);
                        fitted=GapAt(riderRoll);
                        }
                        catch(InvalidDataException){break;}
                    }
                    if(Math.Abs(fitted[0]-fitted[1])>.00002f)
                    {
                        var samples=new List<(float Angle,float[] Gaps)>();
                        foreach(float candidate in Enumerable.Range(-14,29).Select(i=>i*.0248f))
                        {
                            try{samples.Add((candidate,GapAt(candidate)));}catch(InvalidDataException){ }
                        }
                        var brackets=samples.Zip(samples.Skip(1)).Where(pair=>(pair.First.Gaps[0]-pair.First.Gaps[1])*(pair.Second.Gaps[0]-pair.Second.Gaps[1])<=0).OrderBy(pair=>Math.Abs((pair.First.Angle+pair.Second.Angle)*.5f-preferredRoll)).ToArray();
                        bool solved=false;
                        foreach(var bracket in brackets)
                        {
                            var low=bracket.First;var high=bracket.Second;
                            for(int iteration=0;iteration<20;iteration++)
                            {
                                float midpoint=(low.Angle+high.Angle)*.5f;var gaps=GapAt(midpoint);float difference=gaps[0]-gaps[1];
                                if(Math.Abs(difference)<.00002f){riderRoll=midpoint;fitted=gaps;solved=true;break;}
                                if((low.Gaps[0]-low.Gaps[1])*difference<=0)high=(midpoint,gaps);else low=(midpoint,gaps);
                            }
                            if(solved)break;
                        }
                        if(!solved)
                        {
                            if(samples.Count==0)throw new InvalidDataException("No bounded native rider roll keeps both feet on the skate backs.");
                            var best=samples.OrderBy(s=>Math.Abs(s.Gaps[0]-s.Gaps[1])).ThenBy(s=>Math.Abs(s.Angle-preferredRoll)).First();
                            riderRoll=best.Angle;fitted=best.Gaps;legIk=true;
                        }
                    }
                    fitted=GapAt(riderRoll);
                    float shift=Clearance-(legIk?fitted.Max():fitted.Average());
                    ShiftRider(profile,frame,shift);
                    if(legIk)
                    {
                        ValidateLegMap();
                        for(int side=0;side<2;side++)
                        {
                            float correction=Math.Max(0,Clearance-fitted[side]-shift);
                            maxIkCorrection=Math.Max(maxIkCorrection,correction);
                            maxBoneError=Math.Max(maxBoneError,side==0?MountSkateLegIk.RaiseFoot(frame,1,2,3,4,25,correction):MountSkateLegIk.RaiseFoot(frame,5,6,7,8,26,correction));
                        }
                    }
                    if(legIk||plantedLeg)ikFrames++;
                    for(int side=0;side<2;side++)
                    {
                        if(!ContactGap(profile,frame,side==0?[3,4]:[7,8],surfaces[side],Mesh,out float actualGap))throw new InvalidDataException("A corrected skate foot lost its source back contact.");
                        Record(contacts[side],actualGap,shift);
                    }
                }
                rolls.Add(riderRoll);
            }
            if(float.IsPositiveInfinity(minBefore))minBefore=maxBefore=minAfter=maxAfter=0;
            float maxRollStep=0,maxLoopStep=0;int offset=0;
            foreach(var clip in profile.Clips)
            {
                for(int i=1;i<clip.Frames.Count;i++)maxRollStep=Math.Max(maxRollStep,Math.Abs(rolls[offset+i]-rolls[offset+i-1]));
                maxLoopStep=Math.Max(maxLoopStep,Math.Abs(rolls[offset+clip.Frames.Count-1]-rolls[offset]));offset+=clip.Frames.Count;
            }
            reports.Add(new(profile.Key,method,removed,frames,minBefore,maxBefore,minAfter,maxAfter,maxShift,misses,rolls.Max(v=>Math.Abs(v)),maxRollStep,maxLoopStep,ikFrames,maxIkCorrection,maxBoneError,Vec(footPlant[0]),Vec(footPlant[1])));
            void ValidateLegMap()
            {
                var sourceRider=(Setup)engine.Read(profile.RiderSetupId);
                if(sourceRider.ParentIndex.Count<27||sourceRider.ParentIndex[2]!=1||sourceRider.ParentIndex[3]!=2||sourceRider.ParentIndex[4]!=3||sourceRider.ParentIndex[25]!=2||sourceRider.ParentIndex[6]!=5||sourceRider.ParentIndex[7]!=6||sourceRider.ParentIndex[8]!=7||sourceRider.ParentIndex[26]!=6)throw new InvalidDataException("This native body needs an explicit skate leg/overlay anatomy map.");
            }
            void Record(float before,float after,float shift)
            {
                minBefore=Math.Min(minBefore,before);maxBefore=Math.Max(maxBefore,before);minAfter=Math.Min(minAfter,after);maxAfter=Math.Max(maxAfter,after);maxShift=Math.Max(maxShift,Math.Abs(shift));
            }
        }
        Directory.CreateDirectory(newFolder);
        string output=Path.Combine(newFolder,"mount-bake.json");
        using(var stream=File.Create(output))JsonSerializer.Serialize(stream,document,new JsonSerializerOptions(JsonFiles.Options){WriteIndented=false});
        var report=new Report(reports.All(r=>r.SurfaceMisses==0&&(r.Method.StartsWith("Preserved",StringComparison.Ordinal)||r.MinimumFinalGap>=.0079f&&r.MaximumFinalGap<=.0081f)&&r.MaximumRiderRollRadians<=.349f&&r.MaximumLegBoneLengthError<=.00002f),output,inputHash,toolHash,reports);
        JsonFiles.Write(Path.Combine(newFolder,"direct-seat-report.json"),report);
        _=MountAssets.Load(output);
        return report;
    }

    private static float[] Vec(Vector3 v)=>[v.X,v.Y,v.Z];
    private static void ShiftRider(MountBakeProfile p,List<TransformEdit> frame,float amount)
    {
        if(!float.IsFinite(amount)||Math.Abs(amount)>2)throw new InvalidDataException("Direct seating requires an excessive or invalid rider correction.");
        for(int index=0;index<p.RiderPartCount;index++)frame[index].Position[2]+=amount;
    }

    internal static IReadOnlyList<string> VerifyContacts(string source,string bakePath)
    {
        var document=MountAssets.Load(bakePath);using var engine=new Engine(source);var checks=new List<string>();
        var meshes=new Dictionary<uint,GfxObj>();GfxObj Mesh(uint id)=>meshes.TryGetValue(id,out var value)?value:meshes[id]=(GfxObj)engine.Read(id);
        foreach(var p in document.Profiles)
        {
            string key=string.IsNullOrWhiteSpace(p.BaseProfileKey)?p.Key.EndsWith("-female",StringComparison.OrdinalIgnoreCase)?p.Key[..^7]:p.Key:p.BaseProfileKey;
            float minimum=float.PositiveInfinity,maximum=float.NegativeInfinity;int contacts=0;
            void CheckContact(List<TransformEdit> frame,int[] parts,int back)
            {
                if(!ContactGap(p,frame,parts,WorldTriangles(p,frame,back,Mesh),Mesh,out float gap)||Math.Abs(gap-Clearance)>.0001f)throw new InvalidDataException($"Reopened direct-seat {p.Key} has an invalid boot/pelvis clearance: {gap}.");
                minimum=Math.Min(minimum,gap);maximum=Math.Max(maximum,gap);contacts++;
            }
            foreach(var frame in p.Clips.SelectMany(c=>c.Frames))
            {
                if(p.SeatPartIndex is { } seat)CheckContact(frame,[0],p.RiderPartCount+seat);
                else if(Seats.TryGetValue(key,out seat))CheckContact(frame,[0],p.RiderPartCount+seat);
                else if(key=="carenziskates")
                {
                    int count=((Setup)engine.Read(p.MountSetupId)).Parts.Count;
                    CheckContact(frame,[3,4],p.RiderPartCount+1);CheckContact(frame,[7,8],p.RiderPartCount+count+1);
                }
            }
            if(contacts>0)
            {
                bool placeholder=key=="carenziskates"&&new[]{3,4,7,8}.Any(part=>p.Parts[part].MeshId==0x010001EC);
                checks.Add($"{p.Key}: reopened{contacts} {(placeholder?"native placeholder/anchor supports (not visible boots)":"native drawn-mesh contacts")} remain8mm (range{minimum:R}..{maximum:R})");
            }
        }
        return checks;
    }

    private static IEnumerable<Vector3> Vertices(MountBakeProfile p,List<TransformEdit> frame,int part,Func<uint,GfxObj> mesh)
    {
        uint id=p.Parts[part].MeshId;
        if(id==0)throw new InvalidDataException("A direct-seat contact slot has no drawing geometry.");
        var scale=V(p.Parts[part].Scale);var transform=frame[part];var rotation=Quaternion.Normalize(Q(transform.Rotation));var origin=V(transform.Position);
        return mesh(id).VertexArray.Vertices.Values.Select(v=>Vector3.Transform(v.Origin*scale,rotation)+origin);
    }

    private static bool ContactGap(MountBakeProfile p,List<TransformEdit> frame,int[] contactParts,List<Triangle> surface,Func<uint,GfxObj> mesh,out float gap)
    {
        gap=float.PositiveInfinity;
        foreach(int part in contactParts)
        foreach(var contact in WorldTriangles(p,frame,part,mesh))
        foreach(var back in surface)
        {
            if(Math.Abs(contact.Area)<1e-9f||Math.Abs(back.Area)<1e-9f||contact.MaxX<back.MinX||back.MaxX<contact.MinX||contact.MaxY<back.MinY||back.MaxY<contact.MinY)continue;
            // The vertical gap is affine over each projected triangle overlap.
            // Its minimum occurs at a contained vertex or an edge intersection.
            // This exact overlap avoids contact jumps when a mesh vertex crosses a back edge.
            for(int i=0;i<3;i++)
            {
                var point=contact.Point(i);if(back.Contains(point))gap=Math.Min(gap,(float)(point.Z-back.Z(point.X,point.Y)));
                point=back.Point(i);if(contact.Contains(point))gap=Math.Min(gap,(float)(contact.Z(point.X,point.Y)-point.Z));
                var a=contact.Point(i);var direction=contact.Point((i+1)%3)-a;
                for(int j=0;j<3;j++)
                {
                    var b=back.Point(j);var edge=back.Point((j+1)%3)-b;float denominator=Cross(direction,edge);
                    if(Math.Abs(denominator)<1e-10f)continue;
                    float t=Cross(b-a,edge)/denominator,u=Cross(b-a,direction)/denominator;
                    if(t<-.000001f||t>1.000001f||u<-.000001f||u>1.000001f)continue;
                    var intersection=a+direction*t;gap=Math.Min(gap,(float)(contact.Z(intersection.X,intersection.Y)-back.Z(intersection.X,intersection.Y)));
                }
            }
        }
        return float.IsFinite(gap);
    }

    private static List<Triangle> WorldTriangles(MountBakeProfile p,List<TransformEdit> frame,int part,Func<uint,GfxObj> read)
    {
        uint id=p.Parts[part].MeshId;var triangles=new List<Triangle>();if(id==0)return triangles;
        var mesh=read(id);var scale=V(p.Parts[part].Scale);var pose=frame[part];var rotation=Quaternion.Normalize(Q(pose.Rotation));var origin=V(pose.Position);
        Vector3 At(int index)=>Vector3.Transform(mesh.VertexArray.Vertices[unchecked((ushort)index)].Origin*scale,rotation)+origin;
        foreach(var polygon in mesh.Polygons.Values)
        {
            if(polygon.VertexIds.Count<3)continue;var a=At(polygon.VertexIds[0]);
            for(int index=1;index<polygon.VertexIds.Count-1;index++)
            {
                triangles.Add(new(a,At(polygon.VertexIds[index]),At(polygon.VertexIds[index+1])));
            }
        }
        return triangles;
    }

    private static Vector3 V(float[] value)=>new(value[0],value[1],value[2]);
    private static Quaternion Q(float[] value)=>new(value[0],value[1],value[2],value[3]);
    private static float Cross(Vector3 a,Vector3 b)=>a.X*b.Y-a.Y*b.X;
}
