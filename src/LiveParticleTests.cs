using System.Numerics;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Types;

namespace ACAssetTool;

public static class LiveParticleTests
{
    public static IReadOnlyList<string> Run(string source,string folder)
    {
        if(Directory.Exists(folder))throw new IOException("Choose a new live-particle test folder.");Directory.CreateDirectory(folder);
        var results=new List<string>();using var engine=new Engine(source);
        var hashes=Engine.DatNames.ToDictionary(n=>n,n=>Engine.Hash(Path.Combine(source,n)));
        var e=Emitter();e.InitialParticles=2;var delayed=new ParticleSimulation(e){Delay=0.5};delayed.Reset(Matrix4x4.Identity);
        delayed.Step(0.49,Matrix4x4.Identity);Check(delayed.TotalEmitted==0,"Delay suppresses the initial burst and normal emission");
        delayed.Step(0.02,Matrix4x4.Identity);Check(delayed.TotalEmitted==2&&delayed.Particles.All(p=>p.Age<0.02),"Initial particles activate at their delayed start time");
        e=Emitter();var interval=new ParticleSimulation(e);interval.Step(1,Matrix4x4.Identity);
        Check(interval.TotalEmitted==4,"Birth interval 0.25 produces four particles in one second");
        e.TotalParticles=3;var total=new ParticleSimulation(e);total.Step(2,Matrix4x4.Identity);
        Check(total.TotalEmitted==3,"Total particle count stops subsequent births");
        e=Emitter();e.TotalSeconds=0.6;var duration=new ParticleSimulation(e);duration.Step(2,Matrix4x4.Identity);
        Check(duration.TotalEmitted==2,"Emission duration stops births while existing particles remain alive");
        e=Emitter();e.Birthrate=0;e.InitialParticles=10000;e.MaxParticles=10000;var bounded=new ParticleSimulation(e);bounded.Step(5,Matrix4x4.Identity);
        Check(bounded.Capacity==600&&bounded.Particles.Count<=600,"Zero birth interval and huge bursts remain within the preview cap");
        var lowerCap=new ParticleSimulation(e,limit:7);lowerCap.Step(1,Matrix4x4.Identity);
        Check(lowerCap.Capacity==7&&lowerCap.Particles.Count<=7,"Caller particle limits also bound the initial burst");
        var sparks=Emitter();sparks.MaxParticles=1;sparks.Birthrate=0.001;sparks.Lifespan=0.001;var rapid=new ParticleSimulation(sparks);rapid.Step(ParticleSimulation.FixedStep,Matrix4x4.Identity);
        Check(rapid.TotalEmitted==8&&rapid.Particles.Count==1,"Short-lived particles can expire and respawn within a preview tick without disappearing");
        sparks.Birthrate=0;var zeroInterval=new ParticleSimulation(sparks);zeroInterval.Step(ParticleSimulation.FixedStep,Matrix4x4.Identity);
        Check(zeroInterval.Particles.Count==1,"Zero-interval short-lived particles remain visible while respecting the live cap");
        e=Emitter();e.InitialParticles=3;e.TotalParticles=3;e.Lifespan=1;var expires=new ParticleSimulation(e);expires.Step(1.01,Matrix4x4.Identity);
        Check(expires.Particles.Count==0&&expires.IsComplete,"Expired particles finish an emitter whose total count is exhausted");
        e=Emitter();e.InitialParticles=1;e.TotalParticles=1;e.Lifespan=2;e.StartScale=2;e.FinalScale=4;e.StartTrans=0.2f;e.FinalTrans=0.8f;
        var fades=new ParticleSimulation(e);fades.Step(1,Matrix4x4.Identity);var mid=fades.Particles.Single();
        Check(Near(mid.Scale,3)&&Near(mid.Opacity,0.5f),"Scale and transparency interpolate over particle lifespan");

        e=Emitter();e.InitialParticles=1;e.TotalParticles=1;e.A=Vector3.UnitX;e.MinA=e.MaxA=1;e.ParticleType=ParticleType.LocalVelocity;
        var rotated=Matrix4x4.CreateRotationZ(MathF.PI/2);var local=new ParticleSimulation(e);local.Step(1,rotated);
        e.ParticleType=ParticleType.GlobalVelocity;var global=new ParticleSimulation(e);global.Step(1,rotated);
        Check(Vector3.Distance(local.Particles.Single().Position,Vector3.UnitY)<1e-4f&&Vector3.Distance(global.Particles.Single().Position,Vector3.UnitX)<1e-4f,"Local velocity rotates with the animated anchor while global velocity retains world axes");
        e.A=Vector3.Zero;e.IsParentLocal=false;var trail=new ParticleSimulation(e);trail.Reset(Matrix4x4.Identity);trail.Step(1,Matrix4x4.CreateTranslation(10,0,0));
        e.IsParentLocal=true;var follows=new ParticleSimulation(e);follows.Reset(Matrix4x4.Identity);follows.Step(1,Matrix4x4.CreateTranslation(10,0,0));
        Check(Near(trail.Particles.Single().Position.X,0)&&Near(follows.Particles.Single().Position.X,10),"World particles leave a trail and parent-local particles follow the moving source");

        e=Emitter();e.EmitterType=EmitterType.BirthratePerMeter;e.Birthrate=0.5;var distance=new ParticleSimulation(e);distance.Reset(Matrix4x4.Identity);distance.Step(1,Matrix4x4.CreateTranslation(2,0,0));
        var stationary=new ParticleSimulation(e);stationary.Step(10,Matrix4x4.Identity);
        Check(distance.TotalEmitted==4&&stationary.TotalEmitted==0,"Distance emission counts traveled AC units and does not emit from elapsed time alone");
        e=Emitter();e.MinOffset=0.05f;e.MaxOffset=0.2f;e.LifespanRand=0.5;e.ScaleRand=0.2f;
        Matrix4x4 Animated(double t)=>Matrix4x4.CreateRotationZ((float)t)*Matrix4x4.CreateTranslation((float)Math.Sin(t),0,(float)Math.Cos(t));
        var singleStep=new ParticleSimulation(e);singleStep.Step(2,Animated);var partitioned=new ParticleSimulation(e);for(int i=0;i<120;i++)partitioned.Step(1.0/60,Animated);
        Check(Equal(singleStep.Particles,partitioned.Particles),"Animated-source playback is deterministic across rendering frame partitions");
        partitioned.Seek(2,Animated);Check(Equal(singleStep.Particles,partitioned.Particles),"Seeking replays the same seeded particles and animated anchors");
        var prior=singleStep.Particles.ToArray();e.InitialParticles=99;Check(Equal(prior,singleStep.Particles),"Preview copies emitter settings without retaining a mutable form reference");
        foreach(var type in Enum.GetValues<ParticleType>().Where(t=>(int)t<13))
        {
            var sample=Emitter();sample.ParticleType=type;sample.InitialParticles=2;sample.TotalParticles=2;sample.MinA=sample.MaxA=sample.MinB=sample.MaxB=sample.MinC=sample.MaxC=1;
            sample.A=new(1,2,3);sample.B=new(0.5f,1,0.25f);sample.C=new(0.2f,0.4f,0.6f);
            var simulation=new ParticleSimulation(sample);simulation.Step(1.3,Animated);
            Check(simulation.Particles.All(p=>Finite(p.Position)&&float.IsFinite(p.Scale)&&float.IsFinite(p.Opacity)&&float.IsFinite(p.Orientation.LengthSquared())),$"Motion model {(int)type} produces finite drawable snapshots");
        }
        bool invalid=false;try{singleStep.Step(double.NaN,Matrix4x4.Identity);}catch(ArgumentOutOfRangeException){invalid=true;}
        Check(invalid,"Invalid elapsed time is rejected before simulation advances");

        var sourceEmitter=(ParticleEmitter)engine.Read(0x32000004);var sourceSprite=ParticlePreviewAssets.GetSprite(engine,new Dictionary<uint,DBObj>(),sourceEmitter);
        Check(sourceSprite.Image!=null&&sourceSprite.ModelId==sourceEmitter.HwGfxObjId.DataId&&sourceSprite.Width>0&&sourceSprite.Height>0,"Retail particle preview resolves its hardware mesh, real image, and physical dimensions");
        var fallbackEmitter=ParticleEditing.Copy(sourceEmitter);fallbackEmitter.HwGfxObjId=0x01FFFFFE;
        var software=ParticlePreviewAssets.GetSprite(engine,new Dictionary<uint,DBObj>(),fallbackEmitter);
        Check(software.Image!=null&&software.ModelId==sourceEmitter.GfxObjId.DataId,"Missing hardware geometry falls back to the software particle mesh");
        var staged=SyntheticSprite();var syntheticEmitter=Emitter();syntheticEmitter.HwGfxObjId=0x0100F001;
        var sprite=ParticlePreviewAssets.GetSprite(engine,staged,syntheticEmitter);var pixel=PixelImage.FromBitmap(sprite.Image!);
        Check(Near(sprite.Width,2)&&Near(sprite.Height,3),"Billboard dimensions preserve the physical U/V aspect ratio in a vertical source mesh");
        Check(sprite.SurfaceId==0x0800F001&&pixel.Bgra[2]==255&&pixel.Bgra[1]==0&&sprite.PaletteId==0x0400F001,"Actual drawable material and its staged override palette determine indexed sprite colors");
        Check(sprite.Image!.IsFrozen&&sprite.Additive&&sprite.Luminous&&Near(sprite.Opacity,0.75f),"Sprite assets include frozen images and source blend, lighting, and opacity flags");
        ((Palette)staged[0x0400F001]).Colors[1].Red=0;((Palette)staged[0x0400F001]).Colors[1].Green=255;
        var recolored=PixelImage.FromBitmap(ParticlePreviewAssets.GetSprite(engine,staged,syntheticEmitter).Image!);
        Check(recolored.Bgra[1]==255&&recolored.Bgra[2]==0,"Palette edits refresh particle colors even when record IDs stay the same");
        ((RenderSurface)staged[0x0600F001]).SourceData=[0];
        Check(PixelImage.FromBitmap(ParticlePreviewAssets.GetSprite(engine,staged,syntheticEmitter).Image!).Bgra[1]==0,"Edited staged image bytes replace source pixels");
        syntheticEmitter.HwGfxObjId=0x01FFFFFE;
        Check(ParticlePreviewAssets.GetSprite(engine,staged,syntheticEmitter).Image==null,"Missing drawable particle data yields an explicitly described marker");

        string projectFolder=Path.Combine(folder,"project");var project=engine.Export(sourceEmitter.Id,projectFolder);
        var record=project.Records.Single(r=>JsonFiles.Id(r.Id)==sourceSprite.ImageId);record.GuidedTrueColor=true;
        string paintedPath=Engine.SafePath(projectFolder,record.TextureAliases.FirstOrDefault()?.File??record.Texture!);
        var painted=PixelImage.LoadPng(paintedPath);for(int i=0;i<painted.Bgra.Length;i+=4){painted.Bgra[i]=17;painted.Bgra[i+1]=219;painted.Bgra[i+2]=37;painted.Bgra[i+3]=255;}painted.SavePng(paintedPath);
        JsonFiles.Write(Path.Combine(projectFolder,"project.json"),project);string manifestHash=Engine.Hash(Path.Combine(projectFolder,"project.json"));
        var editedObjects=engine.PreviewObjects(projectFolder);var editedSprite=ParticlePreviewAssets.GetSprite(engine,editedObjects,(ParticleEmitter)editedObjects[sourceEmitter.Id]);var editedPixel=PixelImage.FromBitmap(editedSprite.Image!);
        Check(editedPixel.Bgra[0]==17&&editedPixel.Bgra[1]==219&&editedPixel.Bgra[2]==37,"Particle previews consume PNG alias edits through Engine.PreviewObjects");
        Check(manifestHash==Engine.Hash(Path.Combine(projectFolder,"project.json")),"Resolving staged sprite assets does not save or mutate the project manifest");
        results.AddRange(ParticleEditorWindow.VerifyLiveEditing(source,projectFolder,sourceEmitter.Id));
        results.AddRange(AnimatedParticlePreview.VerifyBindings(source));
        Check(hashes.All(p=>p.Value==Engine.Hash(Path.Combine(source,p.Key))),"Simulation and staged particle rendering leave all four source DATs byte-for-byte unchanged");
        JsonFiles.Write(Path.Combine(folder,"live-particle-test-results.json"),results);return results;

        void Check(bool passed,string message){if(!passed)throw new InvalidDataException("Live particle regression failed: "+message);results.Add(message);Console.WriteLine("PASS: "+message);}
    }

    private static ParticleEmitter Emitter()=>new(){Id=0x3200F001,EmitterType=EmitterType.BirthratePerSec,ParticleType=ParticleType.GlobalVelocity,Birthrate=0.25,MaxParticles=100,Lifespan=10,StartScale=1,FinalScale=1};
    private static bool Near(float a,float b)=>Math.Abs(a-b)<1e-4;
    private static bool Finite(Vector3 p)=>float.IsFinite(p.X)&&float.IsFinite(p.Y)&&float.IsFinite(p.Z);
    private static bool Equal(IReadOnlyList<ParticleSnapshot> a,IReadOnlyList<ParticleSnapshot> b)=>a.Count==b.Count&&a.Zip(b).All(p=>p.First.Id==p.Second.Id&&Vector3.Distance(p.First.Position,p.Second.Position)<1e-4&&Near(p.First.Scale,p.Second.Scale)&&Near(p.First.Opacity,p.Second.Opacity)&&Math.Abs(p.First.Age-p.Second.Age)<1e-7);
    private static Dictionary<uint,DBObj> SyntheticSprite()
    {
        var mesh=new GfxObj {Id=0x0100F001,Surfaces=[0x0800F002,0x0800F001],VertexArray=new VertexArray()};
        Vector3[] positions=[new(0,0,0),new(2,0,0),new(2,0,3),new(0,0,3)];Vector2[] uvs=[new(0,0),new(1,0),new(1,1),new(0,1)];
        for(ushort i=0;i<4;i++)mesh.VertexArray.Vertices[i]=new SWVertex {Origin=positions[i],Normal=Vector3.UnitY,UVs=[new Vec2Duv {U=uvs[i].X,V=uvs[i].Y}]};
        mesh.Polygons[0]=new Polygon {VertexIds=[0,1,2,3],PosSurface=1,NegSurface=1,PosUVIndices=[0,0,0,0],NegUVIndices=[0,0,0,0]};
        var material=new Surface {Id=0x0800F001,Type=SurfaceType.Base1Image|SurfaceType.Additive|SurfaceType.Luminous,OrigTextureId=0x0500F001,OrigPaletteId=0x0400F001,Translucency=0.25f};
        var texture=new SurfaceTexture {Id=0x0500F001,Textures=[0x0600F001]};
        var image=new RenderSurface {Id=0x0600F001,Width=1,Height=1,Format=PixelFormat.PFID_P8,DefaultPaletteId=0x0400F002,SourceData=[1]};
        var palette=new Palette {Id=0x0400F001,Colors=[new ColorARGB {Alpha=255},new ColorARGB {Alpha=255,Red=255}]};
        return new DBObj[]{mesh,material,texture,image,palette}.ToDictionary(o=>o.Id);
    }
}
