using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace ACAssetTool;

/// <summary>
/// Reuses billboard geometry, brushes, and materials across frames. Sorted input order remains the model
/// order for transparent drawing. Slots follow draw order rather than particle IDs so sorting needs no
/// per-frame remove/reinsert of every model. This helper owns only its target group's children.
/// </summary>
public sealed class ParticleRenderCache
{
    private static readonly PointCollection Uvs=MakeUvs();
    private static readonly Int32Collection Indices=MakeIndices();
    private readonly List<Entry> pool=[];
    public Model3DGroup Models { get; }
    public int CachedSpriteCount=>pool.Count;
    public int VisibleCount { get; private set; }
    /// <summary>Cumulative allocations since construction, including intentional cache clears.</summary>
    public int CreatedModelCount { get; private set; }
    public int CreatedBrushCount { get; private set; }

    private sealed class Entry
    {
        public readonly MeshGeometry3D Mesh;
        public readonly GeometryModel3D Model;
        public readonly EmissiveMaterial Material;
        public Brush Brush;
        public ParticleSprite Sprite;
        public Entry(ParticleSprite sprite)
        {
            Sprite=sprite;Brush=NewBrush(sprite);
            Mesh=new MeshGeometry3D {Positions=new Point3DCollection {new(),new(),new(),new()},TextureCoordinates=Uvs,TriangleIndices=Indices};
            Material=new EmissiveMaterial(Brush);Model=new GeometryModel3D(Mesh,Material){BackMaterial=Material};
        }
    }
    public ParticleRenderCache():this(new Model3DGroup()){ }
    public ParticleRenderCache(Model3DGroup models)
    {
        ArgumentNullException.ThrowIfNull(models);
        if(models.IsFrozen)throw new ArgumentException("The particle model group must remain mutable.",nameof(models));
        Models=models;
    }

    /// <summary>Input is already sorted back to front. Right/up are camera-facing unit directions.</summary>
    public void Render(IEnumerable<(ParticleSnapshot Particle,ParticleSprite Sprite)> sorted,Vector3D right,Vector3D up)
    {
        ArgumentNullException.ThrowIfNull(sorted);
        if(!Finite(right)||!Finite(up)||right.LengthSquared<1e-12||up.LengthSquared<1e-12){Hide();return;}
        int used=0;
        foreach(var item in sorted)
        {
            if(used>=ParticleSimulation.HardLimit)break;
            var p=item.Particle;var sprite=item.Sprite;
            if(sprite==null||!float.IsFinite(p.Position.X)||!float.IsFinite(p.Position.Y)||!float.IsFinite(p.Position.Z)||!float.IsFinite(p.Scale)||!float.IsFinite(p.Opacity)||!float.IsFinite(sprite.Width)||!float.IsFinite(sprite.Height)||!float.IsFinite(sprite.Opacity))continue;
            double opacity=Math.Clamp((double)p.Opacity*sprite.Opacity,0,1),width=Math.Clamp((double)sprite.Width*p.Scale,0,10000),height=Math.Clamp((double)sprite.Height*p.Scale,0,10000);
            if(opacity<0.002||p.Scale<=0||width<=0||height<=0)continue;
            Entry entry;
            if(used==pool.Count){entry=new(sprite);pool.Add(entry);CreatedModelCount++;CreatedBrushCount++;}
            else entry=pool[used];
            if(!ReferenceEquals(entry.Sprite,sprite))
            {
                // Palette/image refreshes can produce a new source bitmap while the material kind is
                // unchanged. Update the existing brush instead of allocating a brush for each frame.
                if(sprite.Image!=null&&entry.Brush is ImageBrush image)image.ImageSource=sprite.Image;
                else if(sprite.Image==null&&entry.Brush is SolidColorBrush color)color.Color=sprite.Color;
                else{entry.Brush=NewBrush(sprite);entry.Material.Brush=entry.Brush;CreatedBrushCount++;}
                entry.Sprite=sprite;
            }
            if(entry.Brush.Opacity!=opacity)entry.Brush.Opacity=opacity;
            var rotation=p.Orientation;
            double roll=Math.Atan2(2*((double)rotation.W*rotation.Z+(double)rotation.X*rotation.Y),1-2*((double)rotation.Y*rotation.Y+(double)rotation.Z*rotation.Z));
            if(!double.IsFinite(roll))roll=0;
            double cos=Math.Cos(roll),sin=Math.Sin(roll);var r=(right*cos+up*sin)*(width/2);var u=(up*cos-right*sin)*(height/2);var center=new Point3D(p.Position.X,p.Position.Y,p.Position.Z);
            var points=entry.Mesh.Positions;points[0]=center-r-u;points[1]=center+r-u;points[2]=center+r+u;points[3]=center-r+u;
            if(used>=Models.Children.Count)Models.Children.Add(entry.Model);
            else if(!ReferenceEquals(Models.Children[used],entry.Model))Models.Children[used]=entry.Model;
            used++;
        }
        while(Models.Children.Count>used)Models.Children.RemoveAt(Models.Children.Count-1);
        VisibleCount=used;
    }
    /// <summary>Hides all sprites while retaining the bounded pool for the next frame.</summary>
    public void Hide(){Models.Children.Clear();VisibleCount=0;}
    /// <summary>Releases this scene's cached geometry and source bitmap references.</summary>
    public void Clear(){Hide();pool.Clear();}
    private static Brush NewBrush(ParticleSprite sprite)=>sprite.Image!=null?new ImageBrush(sprite.Image):new SolidColorBrush(sprite.Color);
    private static bool Finite(Vector3D value)=>double.IsFinite(value.X)&&double.IsFinite(value.Y)&&double.IsFinite(value.Z);
    private static PointCollection MakeUvs(){var result=new PointCollection {new(0,1),new(1,1),new(1,0),new(0,0)};result.Freeze();return result;}
    private static Int32Collection MakeIndices(){var result=new Int32Collection {0,1,2,0,2,3};result.Freeze();return result;}
}
