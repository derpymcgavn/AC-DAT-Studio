using System.Numerics;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Types;

namespace ACAssetTool;

/// <summary>Native-body hanging articulation; only the two arms and their real helper attachments change.</summary>
internal static class ZefirHangingPose
{
    internal sealed record Arm(int HoldingKey,int Shoulder,int Elbow,int Hand,Vector3 NativeGripPoint);
    internal sealed record Result(List<TransformEdit> Parts,Arm Left,Arm Right,int LeftTarget,int RightTarget,Dictionary<int,int> ExtraParents,float MaximumBoneError,float MaximumGripError,float MaximumElbowBend);

    internal static Result Fit(Setup body,List<TransformEdit> nativeReady,float nativeScale,Vector3 firstFoot,Vector3 secondFoot)
    {
        int count=body.Parts.Count;
        if(nativeReady.Count!=count||count<17)throw new InvalidDataException("The hanging body needs its complete native primary anatomy.");
        Arm ReadArm(int key)
        {
            var holding=body.HoldingLocations.SingleOrDefault(p=>(int)p.Key==key).Value;
            if(holding==null)throw new InvalidDataException("The native rider is missing a hand holding frame.");
            int hand=checked((int)holding.PartId),elbow=hand-1,shoulder=hand-2;
            if(hand is not (12 or 15)||body.ParentIndex.Count!=count||unchecked((int)body.ParentIndex[hand])!=elbow||unchecked((int)body.ParentIndex[elbow])!=shoulder)throw new InvalidDataException("This native hand needs a reviewed shoulder/elbow anatomy map.");
            return new(key,shoulder,elbow,hand,holding.Frame.Origin);
        }
        var left=ReadArm(2);var right=ReadArm(1);var arms=new[]{left,right};var feet=new[]{firstFoot,secondFoot};
        var ready=nativeReady.Select(Clone).ToList();var midShoulders=(V(ready[left.Shoulder].Position)+V(ready[right.Shoulder].Position))*.5f;
        Vector3 midFeet=(firstFoot+secondFoot)*.5f;
        float Cost(int first,int second)
        {
            var a=V(ready[left.Shoulder].Position)-midShoulders-(feet[first]-midFeet);var b=V(ready[right.Shoulder].Position)-midShoulders-(feet[second]-midFeet);return a.X*a.X+a.Y*a.Y+b.X*b.X+b.Y*b.Y;
        }
        int[] targets=Cost(0,1)<=Cost(1,0)?[0,1]:[1,0];
        var handRotations=new Quaternion[2];var wrists=new Vector3[2];
        Vector3 shift=new(midFeet.X-midShoulders.X,midFeet.Y-midShoulders.Y,0);
        float z=float.NegativeInfinity;
        for(int side=0;side<2;side++)
        {
            var arm=arms[side];var shoulder=V(ready[arm.Shoulder].Position);var elbow=V(ready[arm.Elbow].Position);var hand=V(ready[arm.Hand].Position);
            handRotations[side]=Quaternion.Normalize(FromTo(hand-elbow,Vector3.UnitZ)*Q(ready[arm.Hand].Rotation));
            wrists[side]=feet[targets[side]]-Vector3.Transform(arm.NativeGripPoint*nativeScale,handRotations[side]);
            float reach=.94f*(Vector3.Distance(shoulder,elbow)+Vector3.Distance(elbow,hand));var horizontal=wrists[side]-shoulder-shift;
            float square=reach*reach-horizontal.X*horizontal.X-horizontal.Y*horizontal.Y;
            if(square<=.01f)throw new InvalidDataException("The native Zefir foot spacing exceeds this body's bounded arm reach.");
            z=Math.Max(z,wrists[side].Z-shoulder.Z-MathF.Sqrt(square));
        }
        shift.Z=z;
        foreach(var part in ready)part.Position=A(V(part.Position)+shift);
        var original=ready.Select(Clone).ToList();float maxBone=0,maxGrip=0,maxBend=0;
        for(int side=0;side<2;side++)
        {
            var arm=arms[side];var shoulder=V(original[arm.Shoulder].Position);var oldElbow=V(original[arm.Elbow].Position);var oldHand=V(original[arm.Hand].Position);
            float upper=Vector3.Distance(shoulder,oldElbow),lower=Vector3.Distance(oldElbow,oldHand);Quaternion upperTurn=Quaternion.Identity,lowerTurn=Quaternion.Identity;Vector3 elbow=oldElbow,hand=oldHand;
            // Keep the original wrist-to-forearm orientation. Its real holding
            // offset changes the wrist target slightly, so solve to convergence.
            for(int iteration=0;iteration<60;iteration++)
            {
                hand=feet[targets[side]]-Vector3.Transform(arm.NativeGripPoint*nativeScale,handRotations[side]);
                var direction=hand-shoulder;float distance=direction.Length();
                if(distance<=Math.Abs(upper-lower)+.0001f||distance>=upper+lower-.00001f)throw new InvalidDataException("The hanging wrist cannot be reached without stretching the native arm.");
                direction/=distance;var bend=oldElbow-shoulder-direction*Vector3.Dot(oldElbow-shoulder,direction);
                if(bend.LengthSquared()<upper*upper*.0001f)
                {
                    bend=shoulder-midShoulders-shift; bend.Z=0;bend+=Vector3.UnitY*(.2f*nativeScale);bend-=direction*Vector3.Dot(bend,direction);
                }
                if(bend.LengthSquared()<1e-10f)throw new InvalidDataException("The native elbow bend plane is singular.");
                bend=Vector3.Normalize(bend);float along=(upper*upper-lower*lower+distance*distance)/(2*distance);
                elbow=shoulder+direction*along+bend*MathF.Sqrt(Math.Max(0,upper*upper-along*along));
                var oldNormal=Vector3.Cross(oldElbow-shoulder,oldHand-oldElbow);var newNormal=Vector3.Cross(elbow-shoulder,hand-elbow);
                if(oldNormal.LengthSquared()<1e-9f)oldNormal=Vector3.Cross(oldHand-oldElbow,Vector3.Transform(Vector3.UnitY,Q(original[arm.Elbow].Rotation)));
                upperTurn=BoneTurn(oldElbow-shoulder,elbow-shoulder,oldNormal,newNormal);lowerTurn=BoneTurn(oldHand-oldElbow,hand-elbow,oldNormal,newNormal);
                var goal=Quaternion.Normalize(lowerTurn*Q(original[arm.Hand].Rotation));
                float error=Vector3.Distance(hand+Vector3.Transform(arm.NativeGripPoint*nativeScale,goal),feet[targets[side]]);
                if(error<.000001f){handRotations[side]=goal;break;}
                handRotations[side]=Quaternion.Normalize(Quaternion.Slerp(handRotations[side],goal,.5f));
                if(iteration==59)throw new InvalidDataException($"The native palm/holding grip did not converge on the source foot (hand{arm.Hand}, residual{error:R}m).");
            }
            ready[arm.Shoulder].Rotation=A(Quaternion.Normalize(upperTurn*Q(original[arm.Shoulder].Rotation)));
            ready[arm.Elbow].Position=A(elbow);ready[arm.Elbow].Rotation=A(Quaternion.Normalize(lowerTurn*Q(original[arm.Elbow].Rotation)));
            ready[arm.Hand].Position=A(hand);ready[arm.Hand].Rotation=A(handRotations[side]);
            maxBone=Math.Max(maxBone,Math.Max(Math.Abs(Vector3.Distance(shoulder,elbow)-upper),Math.Abs(Vector3.Distance(elbow,hand)-lower)));
            maxGrip=Math.Max(maxGrip,Vector3.Distance(hand+Vector3.Transform(arm.NativeGripPoint*nativeScale,handRotations[side]),feet[targets[side]]));
            maxBend=Math.Max(maxBend,MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(elbow-shoulder),Vector3.Normalize(hand-elbow)),-1,1)));
        }
        var extraParents=new Dictionary<int,int>();
        for(int extra=17;extra<count;extra++)
        {
            int parent=extra;var seen=new HashSet<int>();
            while(parent>16)
            {
                if(!seen.Add(parent)||parent>=body.ParentIndex.Count)throw new InvalidDataException("A native helper attachment has a cyclic or invalid parent chain.");
                parent=unchecked((int)body.ParentIndex[parent]);if(parent<0||parent>=count)throw new InvalidDataException("A native helper attachment has no primary parent.");
            }
            extraParents.Add(extra,parent);
            if(!arms.Any(a=>parent==a.Shoulder||parent==a.Elbow||parent==a.Hand))continue;
            if(!Matrix4x4.Invert(Matrix(original[parent]),out var inverse))throw new InvalidDataException("The native arm attachment frame is singular.");
            ready[extra]=Pose(Matrix(original[extra])*inverse*Matrix(ready[parent]));
        }
        if(maxBone>.00002f||maxGrip>.00005f||maxBend>2.6f)throw new InvalidDataException("The hanging fit exceeds the bounded native arm/contact limits.");
        return new(ready,left,right,targets[0],targets[1],extraParents,maxBone,maxGrip,maxBend);
    }

    internal static Matrix4x4 Matrix(TransformEdit t){var m=Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(Q(t.Rotation)));m.Translation=V(t.Position);return m;}
    internal static TransformEdit Pose(Matrix4x4 m)
    {
        if(!Matrix4x4.Decompose(m,out var scale,out var q,out var p)||Vector3.DistanceSquared(scale,Vector3.One)>.00001f)throw new InvalidDataException("Hanging articulation contains unexpected scale or shear.");
        return new(){Position=A(p),Rotation=A(Quaternion.Normalize(q))};
    }
    internal static TransformEdit Clone(TransformEdit t)=>new(){Position=[..t.Position],Rotation=[..t.Rotation]};
    internal static Vector3 V(float[] a)=>new(a[0],a[1],a[2]);
    internal static Quaternion Q(float[] a)=>new(a[0],a[1],a[2],a[3]);
    internal static float[] A(Vector3 v)=>[v.X,v.Y,v.Z];
    internal static float[] A(Quaternion q)=>[q.X,q.Y,q.Z,q.W];
    private static Quaternion FromTo(Vector3 from,Vector3 to)
    {
        double fn=Math.Sqrt((double)from.X*from.X+(double)from.Y*from.Y+(double)from.Z*from.Z),tn=Math.Sqrt((double)to.X*to.X+(double)to.Y*to.Y+(double)to.Z*to.Z);
        if(fn<1e-10||tn<1e-10)throw new InvalidDataException("A native arm direction is degenerate.");
        double ax=from.X/fn,ay=from.Y/fn,az=from.Z/fn,bx=to.X/tn,by=to.Y/tn,bz=to.Z/tn,dot=Math.Clamp(ax*bx+ay*by+az*bz,-1,1);
        if(dot<-.999999999){var axis=Vector3.Cross(from,Math.Abs(from.X)<.8f?Vector3.UnitX:Vector3.UnitY);return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis),MathF.PI);}
        double x=ay*bz-az*by,y=az*bx-ax*bz,z=ax*by-ay*bx,w=1+dot,n=Math.Sqrt(x*x+y*y+z*z+w*w);
        return new((float)(x/n),(float)(y/n),(float)(z/n),(float)(w/n));
    }
    private static Quaternion BoneTurn(Vector3 from,Vector3 to,Vector3 oldNormal,Vector3 newNormal)
    {
        static Matrix4x4 Basis(Vector3 direction,Vector3 normal)
        {
            var z=Vector3.Normalize(direction);var x=normal-z*Vector3.Dot(normal,z);if(x.LengthSquared()<1e-12f)throw new InvalidDataException("The native arm plane is degenerate.");x=Vector3.Normalize(x);var y=Vector3.Normalize(Vector3.Cross(z,x));
            return new(x.X,x.Y,x.Z,0,y.X,y.Y,y.Z,0,z.X,z.Y,z.Z,0,0,0,0,1);
        }
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(Matrix4x4.Transpose(Basis(from,oldNormal))*Basis(to,newNormal)));
    }
}
