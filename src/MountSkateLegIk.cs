using System.Numerics;

namespace ACAssetTool;

/// <summary>Small native knee flex for a planted skate foot, preserving source bone lengths.</summary>
internal static class MountSkateLegIk
{
    public static float RaiseFoot(List<TransformEdit> frames,int hip,int knee,int ankle,int toe,int kneeOverlay,float rise)
    {
        if(!float.IsFinite(rise)||rise<-.0001f||rise>.15f)throw new InvalidDataException("A native skate leg needs an excessive foot correction.");
        if(rise<=.000001f)return 0;
        return MoveFoot(frames,hip,knee,ankle,toe,kneeOverlay,Vector3.UnitZ*rise);
    }
    public static float MoveFoot(List<TransformEdit> frames,int hip,int knee,int ankle,int toe,int kneeOverlay,Vector3 delta)
    {
        if(!float.IsFinite(delta.X)||!float.IsFinite(delta.Y)||!float.IsFinite(delta.Z)||delta.Length()>.15f)throw new InvalidDataException("A native skate leg needs an excessive foot planting correction.");
        if(delta.LengthSquared()<1e-12f)return 0;
        Vector3 h=V(frames[hip].Position),k=V(frames[knee].Position),a=V(frames[ankle].Position),target=a+delta;
        float upper=Vector3.Distance(h,k),lower=Vector3.Distance(k,a),distance=Vector3.Distance(h,target);
        if(upper<.01f||lower<.01f||distance<=Math.Abs(upper-lower)+.00001f||distance>=upper+lower-.000001f)throw new InvalidDataException("The native skate leg cannot reach its planted foot without changing bone lengths.");
        var direction=Vector3.Normalize(target-h);var bend=k-h-direction*Vector3.Dot(k-h,direction);
        if(bend.LengthSquared()<1e-10f){bend=Vector3.Transform(Vector3.UnitY,Q(frames[0].Rotation));bend-=direction*Vector3.Dot(bend,direction);}
        if(bend.LengthSquared()<1e-10f)throw new InvalidDataException("The native skate knee bend plane is singular.");
        bend=Vector3.Normalize(bend);float along=(upper*upper-lower*lower+distance*distance)/(2*distance);
        var joint=h+direction*along+bend*MathF.Sqrt(Math.Max(0,upper*upper-along*along));
        var turnUpper=FromTo(k-h,joint-h);var turnLower=FromTo(a-k,target-joint);
        frames[hip].Rotation=Array(Quaternion.Normalize(turnUpper*Q(frames[hip].Rotation)));
        frames[knee].Position=Array(joint);frames[knee].Rotation=Array(Quaternion.Normalize(turnLower*Q(frames[knee].Rotation)));
        frames[ankle].Position=Array(target);frames[toe].Position=Array(V(frames[toe].Position)+delta);
        frames[kneeOverlay].Position=Array(joint+Vector3.Transform(V(frames[kneeOverlay].Position)-k,turnLower));
        frames[kneeOverlay].Rotation=Array(Quaternion.Normalize(turnLower*Q(frames[kneeOverlay].Rotation)));
        float error=Math.Max(Math.Abs(Vector3.Distance(h,joint)-upper),Math.Abs(Vector3.Distance(joint,target)-lower));
        if(error>.00002f)throw new InvalidDataException("Native skate leg IK changed a source bone length.");return error;
    }
    private static Quaternion FromTo(Vector3 from,Vector3 to)
    {
        from=Vector3.Normalize(from);to=Vector3.Normalize(to);float dot=Math.Clamp(Vector3.Dot(from,to),-1,1);
        if(dot<-.999999f){var axis=Vector3.Cross(from,Math.Abs(from.X)<.8f?Vector3.UnitX:Vector3.UnitY);return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis),MathF.PI);}
        return Quaternion.Normalize(new Quaternion(Vector3.Cross(from,to),1+dot));
    }
    private static Vector3 V(float[] a)=>new(a[0],a[1],a[2]);
    private static Quaternion Q(float[] a)=>Quaternion.Normalize(new(a[0],a[1],a[2],a[3]));
    private static float[] Array(Vector3 a)=>[a.X,a.Y,a.Z];
    private static float[] Array(Quaternion a)=>[a.X,a.Y,a.Z,a.W];
}
