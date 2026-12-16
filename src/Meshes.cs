using System.Globalization;
using System.Numerics;
using System.Text;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Types;

namespace ACAssetTool;

public static class Meshes
{
    public readonly record struct Corner(Vector3 Position, Vector3 Normal, Vector2 UV)
    {
        public static Corner Lerp(Corner a, Corner b, float t)
        {
            var n = Vector3.Lerp(a.Normal, b.Normal, t);
            return new(Vector3.Lerp(a.Position,b.Position,t), n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : a.Normal, Vector2.Lerp(a.UV,b.UV,t));
        }
    }
    public sealed record Face(List<Corner> Corners, short Material);
    private static string F(float n) => n.ToString("R", CultureInfo.InvariantCulture);

    public static void Export(GfxObj model, string path)
    {
        using var writer = new StreamWriter(path, false, new UTF8Encoding(false));
        writer.WriteLine("# ACAssetTool. AC local coordinates, Z up. UV V is flipped for OBJ.");
        writer.WriteLine($"mtllib {Path.GetFileNameWithoutExtension(path)}.mtl");
        int index = 1;
        foreach (var polygon in model.Polygons.Values)
        {
            if (!polygon.Stippling.HasFlag(StipplingType.NoPos)) WriteSide(polygon, false);
            if (polygon.SidesType == CullMode.Clockwise && !polygon.Stippling.HasFlag(StipplingType.NoNeg)) WriteSide(polygon, true);
        }
        void WriteSide(Polygon polygon, bool back)
        {
            var order = Enumerable.Range(0, polygon.VertexIds.Count);
            if (back) order = order.Reverse();
            var ids = new List<int>();
            foreach (int k in order)
            {
                var vertex = model.VertexArray.Vertices[unchecked((ushort)polygon.VertexIds[k])];
                var uvs = back ? polygon.NegUVIndices : polygon.PosUVIndices;
                var uv = k < uvs.Count && uvs[k] < vertex.UVs.Count ? vertex.UVs[uvs[k]] : new Vec2Duv();
                var p = vertex.Origin; var n = back ? -vertex.Normal : vertex.Normal;
                writer.WriteLine($"v {F(p.X)} {F(p.Y)} {F(p.Z)}");
                writer.WriteLine($"vt {F(uv.U)} {F(1 - uv.V)}");
                writer.WriteLine($"vn {F(n.X)} {F(n.Y)} {F(n.Z)}");
                ids.Add(index++);
            }
            var material = back ? polygon.NegSurface : polygon.PosSurface;
            writer.WriteLine($"usemtl ac_slot_{material}");
            writer.WriteLine("f " + string.Join(" ", ids.Select(i => $"{i}/{i}/{i}")));
        }
    }

    public static List<Face> Parse(string path, int materialCount)
    {
        var positions = new List<Vector3>(); var normals = new List<Vector3>(); var uvs = new List<Vector2>(); var faces = new List<Face>();
        short material = 0; int lineNumber = 0;
        foreach (var raw in File.ReadLines(path))
        {
            lineNumber++;
            var line = raw.Split('#')[0].Trim(); if (line.Length == 0) continue;
            var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            try
            {
                switch (fields[0])
                {
                    case "v": positions.Add(new(N(fields[1]),N(fields[2]),N(fields[3]))); break;
                    case "vt": uvs.Add(new(N(fields[1]),1-N(fields[2]))); break;
                    case "vn": normals.Add(new(N(fields[1]),N(fields[2]),N(fields[3]))); break;
                    case "usemtl":
                        if (!fields[1].StartsWith("ac_slot_", StringComparison.Ordinal) || !short.TryParse(fields[1][8..], out material))
                        {
                            if (materialCount == 1) material = 0;
                            else throw new InvalidDataException("Use material names ac_slot_0, ac_slot_1, etc. matching the exported material slots.");
                        }
                        if (material < 0 || material >= materialCount) throw new InvalidDataException("Material slot is outside this mesh's surface list.");
                        break;
                    case "f":
                        if (fields.Length < 4 || fields.Length > 256) throw new InvalidDataException("Faces must have 3–255 corners.");
                        var corners = new List<Corner>();
                        for (int j = 1; j < fields.Length; j++)
                        {
                            var tuple = fields[j].Split('/');
                            var p = positions[Index(tuple[0],positions.Count)];
                            var uv = tuple.Length > 1 && tuple[1].Length > 0 ? uvs[Index(tuple[1],uvs.Count)] : Vector2.Zero;
                            var n = tuple.Length > 2 && tuple[2].Length > 0 ? normals[Index(tuple[2],normals.Count)] : Vector3.Zero;
                            corners.Add(new(p,n,uv));
                        }
                        var faceNormal = Vector3.Cross(corners[1].Position-corners[0].Position,corners[2].Position-corners[0].Position);
                        if (faceNormal.LengthSquared() < 1e-14f) throw new InvalidDataException("Degenerate face; triangulate and remove zero-area faces in Blender.");
                        faceNormal = Vector3.Normalize(faceNormal);
                        for (int j = 0; j < corners.Count; j++)
                        {
                            if (Math.Abs(Vector3.Dot(faceNormal,corners[j].Position-corners[0].Position)) > 0.001f) throw new InvalidDataException("Nonplanar face. Triangulate the OBJ before importing.");
                            var cross = Vector3.Cross(corners[(j+1)%corners.Count].Position-corners[j].Position,corners[(j+2)%corners.Count].Position-corners[(j+1)%corners.Count].Position);
                            if (Vector3.Dot(cross,faceNormal) < -1e-7f) throw new InvalidDataException("Concave face. Triangulate the OBJ before importing.");
                            var c = corners[j]; corners[j] = c with { Normal = c.Normal.LengthSquared() < 1e-12f ? faceNormal : Vector3.Normalize(c.Normal) };
                        }
                        for (int j = 1; j < corners.Count-1; j++) faces.Add(new([corners[0],corners[j],corners[j+1]],material));
                        break;
                }
            }
            catch (Exception e) { throw new InvalidDataException($"{Path.GetFileName(path)} line {lineNumber}: {e.Message}",e); }
            if (positions.Count > 32767 || faces.Count > 10000) throw new InvalidDataException("Keep each rigid part below 32,767 vertices and 10,000 triangles.");
        }
        if (faces.Count == 0) throw new InvalidDataException("OBJ contains no faces.");
        return faces;
    }
    private static float N(string s)
    {
        var n = float.Parse(s,CultureInfo.InvariantCulture);
        if (!float.IsFinite(n) || Math.Abs(n)>100000) throw new InvalidDataException("Invalid or excessively large mesh coordinate.");
        return n;
    }
    private static int Index(string s, int count)
    {
        var n = int.Parse(s,CultureInfo.InvariantCulture); var index = n>0 ? n-1 : count+n;
        if (n==0 || index<0 || index>=count) throw new InvalidDataException("Invalid OBJ index.");
        return index;
    }

    public static void Import(GfxObj target, string path)
    {
        var faces = Parse(path,target.Surfaces.Count);
        target.VertexArray = new VertexArray { VertexType = VertexType.CSWVertexType };
        target.Polygons.Clear(); target.PhysicsPolygons.Clear(); target.PhysicsBSP = null!;
        target.Flags = GfxObjFlags.HasDrawing; // New visual geometry uses setup collision primitives.
        target.DIDDegrade = 0;
        // The retail rigid-mesh renderer constructs its draw buffers from the
        // polygon array, not a geometrically partitioned drawing BSP. Stock
        // weapons use BpIn terminals containing noncoplanar polygons. Preserve
        // the authored triangles instead of cutting them against split planes.
        // This is a drawing-only import, never a physics/cell/portal BSP builder.
        var terminal = new DrawingBSPNode
        {
            Type = (BSPNodeType)0x4270496E, // Native "BpIn": polygon terminal, no children.
            SplittingPlane = PlaneOf(faces[0]),
            BoundingSphere = Bounds(faces)
        };
        var vertices = new Dictionary<Corner, ushort>();
        foreach (var face in faces) terminal.Polygons.Add(AddFace(target, face, vertices));
        target.DrawingBSP = new DrawingBSPTree { Root = terminal };
        target.SortCenter = Bounds(faces).Origin;
    }

    private const float Epsilon = 0.00001f;
    private static Plane PlaneOf(Face face)
    {
        var a=face.Corners[0].Position;var n=Vector3.Zero;
        // Use a stable finite plane even though a terminal's polygon list does
        // not have to be coplanar. This also supports future convex OBJ faces.
        for(int i=1;i<face.Corners.Count-1;i++)
        {
            var candidate=Vector3.Cross(face.Corners[i].Position-a,face.Corners[i+1].Position-a);
            if(candidate.LengthSquared()>n.LengthSquared())n=candidate;
        }
        if(n.LengthSquared()<1e-18f)throw new InvalidDataException("Drawing terminal has a degenerate reference face.");
        n=Vector3.Normalize(n);return new(n,-Vector3.Dot(n,a));
    }
    private static ushort AddFace(GfxObj target, Face face, Dictionary<Corner, ushort> vertices)
    {
        if(target.Polygons.Count>=65535)throw new InvalidDataException("Drawing output exceeds AC's per-part polygon index limit.");
        var poly=new Polygon { PosSurface=face.Material,NegSurface=face.Material,SidesType=CullMode.CounterClockwise,Stippling=StipplingType.NoNeg };
        foreach(var c in face.Corners)
        {
            // Exact complete-corner identity preserves UV seams and hard edges.
            // No positional tolerance, normal averaging or face removal occurs.
            if(!vertices.TryGetValue(c,out ushort id))
            {
                if(target.VertexArray.Vertices.Count>=32767)throw new InvalidDataException("Drawing output exceeds AC's per-part vertex index limit.");
                id=(ushort)target.VertexArray.Vertices.Count;
                target.VertexArray.Vertices[id]=new SWVertex { Origin=c.Position,Normal=c.Normal,UVs=[new Vec2Duv { U=c.UV.X,V=c.UV.Y }] };
                vertices.Add(c,id);
            }
            poly.VertexIds.Add((short)id);poly.PosUVIndices.Add(0);
        }
        ushort polygonId=(ushort)target.Polygons.Count;target.Polygons[polygonId]=poly;return polygonId;
    }
    private static Sphere Bounds(List<Face> faces)
    {
        var points=faces.SelectMany(f=>f.Corners).Select(c=>c.Position).ToArray();
        var min=points.Aggregate(Vector3.Min);var max=points.Aggregate(Vector3.Max);var center=(min+max)*0.5f;
        return new Sphere { Origin=center,Radius=points.Max(p=>Vector3.Distance(center,p))+Epsilon };
    }
}
