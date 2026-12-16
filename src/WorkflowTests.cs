using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;

namespace ACAssetTool;

public static class WorkflowTests
{
    public static void Run(string source,string folder)
    {
        if(Directory.Exists(folder))throw new IOException("Choose a new workflow-test folder.");Directory.CreateDirectory(folder);
        var checks=new List<string>();void Check(bool value,string label){if(!value)throw new InvalidDataException("Workflow test failed: "+label);checks.Add(label);Console.WriteLine("PASS: "+label);}
        using var engine=new Engine(source,Console.WriteLine);var before=Engine.DatNames.ToDictionary(n=>n,n=>Engine.Hash(Path.Combine(source,n)));
        checks.AddRange(ParticleTests.Run(engine,Path.Combine(folder,"particle-records")));
        var png=Path.Combine(folder,"paint.png");var paint=new PixelImage(2,2,new byte[16]);for(int i=0;i<16;i+=4)new byte[]{209,167,19,255}.CopyTo(paint.Bgra,i);paint.SavePng(png);
        var obj=Path.Combine(folder,"prop.obj");File.WriteAllText(obj,"v 0 0 0\nv 1 0 0\nv 0 1 0\nvt 0 0\nvt 1 0\nvt 0 1\nusemtl PaintedProp\nf 1/1 2/2 3/3\n");
        var setup=engine.Dats.Portal.GetAllIdsOfType<Setup>().Select(id=>engine.Dats.Get<Setup>(id)).First(s=>s!=null&&s.Parts.Count>=2)!;
        var setupFolder=Path.Combine(folder,"setup-project");var setupProject=engine.Export(setup.Id,setupFolder);
        var setupRecord=setupProject.Records.Single(r=>JsonFiles.Id(r.Id)==setup.Id);uint originalMesh=JsonFiles.Id(setupRecord.Setup!.Parts[0]);
        setupRecord.Setup.Parts[1]=setupRecord.Setup.Parts[0];JsonFiles.Write(Path.Combine(setupFolder,"project.json"),setupProject);
        var options=new ObjImportOptions {FitToReference=true,UseTrueColorTextures=true};
        var preview=GuidedAssets.PreviewSetupPart(source,setupFolder,setup.Id,0,obj,options,png);Check(preview.Mesh.Polygons.Count>0,"OBJ fit/geometry preview succeeds before changing the project");
        var change=GuidedAssets.ReplaceSetupPart(source,setupFolder,setup.Id,0,obj,options,png);
        var staged=engine.PreviewObjects(setupFolder);var stagedSetup=(Setup)staged[setup.Id];
        Check(stagedSetup.Parts[0].DataId!=stagedSetup.Parts[1].DataId,"Guided OBJ replacement isolates the selected shared part slot");
        Check(StudioPreview.Load(engine,stagedSetup,staged:staged).Model.Children.Count>1,"Edited project can preview before any DAT build");
        var setupBuild=Path.Combine(folder,"setup-build");engine.Build(setupFolder,setupBuild,true);
        using(var built=new Engine(setupBuild))
        {
            var result=built.Dats.Get<Setup>(setup.Id)!;Check(result.Parts[0].DataId==JsonFiles.Id(change.NewModelId!)&&result.Parts[1].DataId==originalMesh,"Preserve-ID build attaches the staged mesh only to the chosen slot");
            engine.Dats.Portal.TryGetFileBytes(originalMesh,out var a);built.Dats.Portal.TryGetFileBytes(originalMesh,out var b);Check(a!=null&&b!=null&&a.SequenceEqual(b),"Original shared mesh record stays byte-identical");
            var mesh=built.Dats.Get<GfxObj>(result.Parts[0])!;var surface=built.Dats.Get<Surface>(mesh.Surfaces[0])!;var set=built.Dats.Get<SurfaceTexture>(surface.OrigTextureId)!;var image=built.Dats.Get<RenderSurface>(set.Textures[0])!;
            Check(image.Format==PixelFormat.PFID_A8R8G8B8&&image.SourceData.Take(4).SequenceEqual(new byte[]{209,167,19,255}),"Guided OBJ PNG preserves full painted color through private material/image records");
        }
        uint clothingId=engine.Dats.Portal.GetAllIdsOfType<ClothingTable>().First();var clothFolder=Path.Combine(folder,"clothing-project");engine.Export(clothingId,clothFolder);
        var slots=GuidedAssets.GetClothingTextures(source,clothFolder,clothingId);var selected=slots.First();
        var clothChange=GuidedAssets.ReplaceClothingTexture(source,clothFolder,clothingId,JsonFiles.Id(selected.OldTextureId),png,true,preserveDyeColors:false);
        Check(clothChange.ReplacedUses>0,"Clothing PNG replacement selects actual body/part texture swaps");
        var clothBuild=Path.Combine(folder,"clothing-build");var clothMap=engine.Build(clothFolder,clothBuild);
        var changedProject=JsonFiles.Read<AssetProject>(Path.Combine(clothFolder,"project.json"));
        using(var built=new Engine(clothBuild))
        {
            var cloth=built.Dats.Get<ClothingTable>(JsonFiles.Id(clothMap[JsonFiles.Hex(clothingId)]))!;
            foreach(var item in changedProject.Records.Single(r=>JsonFiles.Id(r.Id)==clothingId).Clothing!.SelectMany(b=>b.Parts).SelectMany(p=>p.TextureSwaps).Where(t=>JsonFiles.Id(t.OldTexture)==JsonFiles.Id(selected.OldTextureId)))
            {
                var texture=built.Dats.Get<SurfaceTexture>(JsonFiles.Id(clothMap[item.NewTexture]))!;
                Check(texture.Textures.All(id=> {var image=built.Dats.Get<RenderSurface>(id)!;return image.Format==PixelFormat.PFID_A8R8G8B8&&image.SourceData.Take(4).SequenceEqual(new byte[]{209,167,19,255});}),"Every clothing resolution variant receives the selected PNG");
            }
            Check(cloth.ClothingBaseEffects.Count>0,"Clothing body variants remain available after guided replacement");
        }
        var emitter=engine.Dats.Portal.GetAllIdsOfType<ParticleEmitter>().Select(id=>engine.Dats.Get<ParticleEmitter>(id)).First(p=>p!=null&&p.GfxObjId.DataId!=0)!;
        var fxFolder=Path.Combine(folder,"fx-project");var fxProject=engine.Export(emitter.Id,fxFolder);var fx=fxProject.Records.Single(r=>JsonFiles.Id(r.Id)==emitter.Id);
        fx.Particle!.Birthrate=0.125;fx.Particle.Lifespan=1.25;JsonFiles.Write(Path.Combine(fxFolder,"project.json"),fxProject);
        var fxBuild=Path.Combine(folder,"fx-build");var fxMap=engine.Build(fxFolder,fxBuild);
        using(var built=new Engine(fxBuild))
        {
            var result=built.Dats.Get<ParticleEmitter>(JsonFiles.Id(fxMap[JsonFiles.Hex(emitter.Id)]))!;
            Check(result.Birthrate==0.125&&result.Lifespan==1.25&&result.Unknown==emitter.Unknown,"Particle timing/lifetime edits survive DAT clone and preserve unknown fields");
            Check(result.GfxObjId.DataId==JsonFiles.Id(fxMap[JsonFiles.Hex(emitter.GfxObjId)]),"Particle emitter clones and links its sprite mesh/material/texture dependencies");
        }
        var recordFolder=Path.Combine(folder,"fx-record-project");var recordProject=RecordWorkspace.Export(engine,new[]{emitter.Id},recordFolder,"client_portal.dat",Console.WriteLine);var record=recordProject.Records.Single();
        Check(record.RecordJson!=null,"Particle record workspace has a lossless structured document");
        ParticleEditing.Export(emitter,record);record.Particle!.Lifespan=2.5;record.ParticleDocumentHash=Engine.Hash(Engine.SafePath(recordFolder,record.RecordJson!));JsonFiles.Write(Path.Combine(recordFolder,"project.json"),recordProject);
        var recordBuild=Path.Combine(folder,"fx-record-build");engine.Build(recordFolder,recordBuild,true);
        using(var built=new Engine(recordBuild))Check(built.Dats.Get<ParticleEmitter>(emitter.Id)!.Lifespan==2.5,"Particle editor metadata also builds in existing-ID record workspaces");
        File.AppendAllText(Engine.SafePath(recordFolder,record.RecordJson!),"\n ");bool staleRejected=false;
        try{engine.Build(recordFolder,Path.Combine(folder,"stale-must-not-build"),true);}catch(InvalidDataException ex)when(ex.Message.Contains("changed after the FX editor")){staleRejected=true;}
        Check(staleRejected,"Structured JSON changes after an FX save require a fresh review before building");
        foreach(var name in Engine.DatNames)Check(before[name]==Engine.Hash(Path.Combine(source,name)),"Source DAT unchanged: "+name);
        JsonFiles.Write(Path.Combine(folder,"workflow-test-results.json"),new {Passed=true,Checks=checks,Limits="GUI render checks are separate. Original-client gameplay and exact particle rendering are not verified. Imported OBJ targets an existing rigid setup part, not new animation bones."});
        Console.WriteLine($"WORKFLOW TESTS PASSED: {checks.Count} checks.");
    }
}
