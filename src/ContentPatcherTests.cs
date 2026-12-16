using System.Security.Cryptography;
using System.Text.Json;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Types;

namespace ACAssetTool;

public static class ContentPatcherTests
{
    public static IReadOnlyList<string> Run(string dats,string folder)
    {
        folder=Path.GetFullPath(folder);Directory.CreateDirectory(folder);string fixtures=Path.Combine(folder,"content-fixtures");
        if(Directory.Exists(fixtures))throw new IOException("Choose a fresh content test folder.");Directory.CreateDirectory(fixtures);
        var checks=new List<string>();var sourceBefore=Engine.DatNames.ToDictionary(n=>n,n=>Engine.Hash(Path.Combine(dats,n)));
        using var engine=new Engine(dats);uint nativePaletteId=engine.Dats.Portal.GetAllIdsOfType<Palette>().First();
        if(!engine.Dats.Portal.TryGetFileBytes(nativePaletteId,out var nativePaletteBytes))throw new InvalidDataException("Missing native test palette.");
        string nativePaletteHash=Convert.ToHexString(SHA256.HashData(nativePaletteBytes));
        string catalogPath=Path.Combine(fixtures,"catalog.json");
        var catalog=new ContentCatalog{Title="Patcher typed remapping fixture"};
        foreach(string slug in new[]{"amber","violet"})
        {
            string packageDir=Path.Combine(fixtures,slug);Directory.CreateDirectory(packageDir);
            var palette=new Palette{Id=0x0400F001,Colors=[new ColorARGB{Alpha=255,Red=(byte)(slug=="amber"?220:80),Green=60,Blue=200}]};
            var set=new PalSet{Id=0x0F00F001,Palettes=[palette.Id,nativePaletteId]};
            var package=new ContentPackage{Id=slug,Roots=[JsonFiles.Hex(set.Id)],ExternalReferences=[new ContentExternalReference{Id=JsonFiles.Hex(nativePaletteId),Sha256=nativePaletteHash}]};
            foreach(string name in Engine.DatNames.Skip(1))if(engine.Database(name).TryGetFileBytes(nativePaletteId,out var extra))package.ExternalReferences.Add(new ContentExternalReference{Id=JsonFiles.Hex(nativePaletteId),Database=name,Sha256=Convert.ToHexString(SHA256.HashData(extra))});
            foreach(var obj in new DBObj[]{palette,set})
            {
                string file=$"{obj.Id:X8}.bin";byte[] bytes=Engine.Pack(obj);File.WriteAllBytes(Path.Combine(packageDir,file),bytes);
                package.Records.Add(new ContentPackageRecord{Id=JsonFiles.Hex(obj.Id),File=file,Sha256=Convert.ToHexString(SHA256.HashData(bytes))});
            }
            JsonFiles.Write(Path.Combine(packageDir,"package.json"),package);catalog.Items.Add(new ContentCatalogItem{Id=slug,Name=slug,Package=$"{slug}/package.json"});
        }
        JsonFiles.Write(catalogPath,catalog);
        var plan=ContentPatcher.Plan(dats,catalogPath,["violet","amber"]);
        Check(plan.SelectedItems.SequenceEqual(new[]{"amber","violet"}),"Package selection order is canonical and deterministic");
        Check(plan.Entries.Count==4&&plan.Entries.Select(e=>e.TargetId).Distinct().Count()==4,"Packages sharing authored IDs allocate distinct logical target IDs");
        var occupied=engine.Dats.Portal.Tree.Select(e=>e.Id).Concat(engine.Dats.HighRes.Tree.Select(e=>e.Id)).ToHashSet();
        Check(plan.Entries.All(e=>!occupied.Contains(JsonFiles.Id(e.TargetId))),"Allocator skips every existing portal and highres record");
        uint expected=0x04008000;while(occupied.Contains(expected))expected++;
        Check(JsonFiles.Id(plan.Entries.First(e=>e.PackageId=="amber"&&e.SourceId=="0x0400F001").TargetId)==expected,"Ascending allocation uses the first valid free custom palette ID");
        foreach(string slug in new[]{"amber","violet"})
        {
            uint setId=JsonFiles.Id(plan.Entries.Single(e=>e.PackageId==slug&&e.SourceId=="0x0F00F001").TargetId);
            uint palId=JsonFiles.Id(plan.Entries.Single(e=>e.PackageId==slug&&e.SourceId=="0x0400F001").TargetId);
            var set=(PalSet)ContentPatcher.Parse(setId,ContentPatcher.PlannedBytesForTests(plan,slug,"0x0F00F001"));
            Check(set.Palettes[0].DataId==palId&&set.Palettes[1].DataId==nativePaletteId,$"{slug}: owned palette link relocates while native palette stays fixed");
        }
        var hook=new ReplaceObjectHook{PartId=0x0100F001};var animation=new Animation{Id=0x0300F001,PartFrames=[new AnimationFrame(0){Hooks=[hook]}]};
        Check(ContentPatcher.EnumerateReferences(animation).Contains(0x0100F001u),"Packed mesh references inside animation hooks are discovered");
        ContentPatcher.RemapForTests(animation,new Dictionary<uint,uint>{{0x0100F001,0x01008001},{animation.Id,0x03008001}});
        Check(hook.PartId.DataId==0x01008001&&animation.Id==0x03008001,"Typed packed animation hook links and record identity relocate together");
        var degradeMesh=new GfxObj{Id=0x0100F001,Flags=GfxObjFlags.HasDIDDegrade,DIDDegrade=0x11000001};
        Check(ContentPatcher.EnumerateReferences(degradeMesh).Contains(0x11000001u),"Known scalar mesh LOD/degrade links are discovered for external fingerprinting");
        ContentPatcher.RemapForTests(degradeMesh,new Dictionary<uint,uint>{{degradeMesh.Id,0x01008001},{0x11000001,0x11008001}});
        Check(degradeMesh.DIDDegrade==0x11008001,"A typed mesh's known scalar LOD link follows its relocation map");
        var lod=new GfxObjDegradeInfo{Id=0x1100F001,Degrades=[new GfxObjInfo{Id=0x0100F001,MinDist=0,IdealDist=10,MaxDist=100,DegradeMode=0},new GfxObjInfo{Id=0,DegradeMode=1,MinDist=float.MaxValue,IdealDist=float.MaxValue,MaxDist=float.MaxValue}]};
        var lodParsed=(GfxObjDegradeInfo)ContentPatcher.Parse(lod.Id,Engine.Pack(lod));
        Check(ContentPatcher.EnumerateReferences(lodParsed).Contains(0x0100F001u),"Typed LOD tables discover their complete mesh route links");
        ContentPatcher.RemapForTests(lodParsed,new Dictionary<uint,uint>{{lodParsed.Id,0x11008001},{0x0100F001,0x01008001}});
        var lodReparsed=(GfxObjDegradeInfo)ContentPatcher.Parse(0x11008001,Engine.Pack(lodParsed));
        Check(lodReparsed.Id==0x11008001&&lodReparsed.Degrades[0].Id.DataId==0x01008001&&lodReparsed.Degrades[0].IdealDist==10&&lodReparsed.Degrades[0].MaxDist==100,"LOD record identity and mesh links relocate without changing transition distances");
        Check(lodReparsed.Degrades[1].Id.DataId==0&&lodReparsed.Degrades[1].DegradeMode==1&&lodReparsed.Degrades[1].MinDist==float.MaxValue&&lodReparsed.Degrades[1].IdealDist==float.MaxValue&&lodReparsed.Degrades[1].MaxDist==float.MaxValue,"Native zero-mesh LOD end sentinels preserve their mode and maximum finite distances");
        lod.Id=0x11010000;Reject(()=>ContentPatcher.Parse(lod.Id,Engine.Pack(lod)),"LOD allocation rejects IDs outside the compressed 16-bit type range");
        var clothes=new ClothingTable{Id=0x1000F001};
        var clonedPart=new CloObjectEffect{ModelId=0x0100F001,CloTextureEffects=[new CloTextureEffect{OldTexture=0x0500F001,NewTexture=0x0500F002}]};
        var nativePart=new CloObjectEffect{ModelId=0,CloTextureEffects=[new CloTextureEffect{OldTexture=0x0500F001,NewTexture=0x0500F002}]};
        clothes.ClothingBaseEffects.Add(clothes.Id,new ClothingBaseEffect{CloObjectEffects=[clonedPart]});
        clothes.ClothingBaseEffects.Add(0x02000001,new ClothingBaseEffect{CloObjectEffects=[nativePart]});
        Check(ContentPatcher.EnumerateReferences(clothes).Contains(clothes.Id),"Native clothing ground/self keys are accepted as self references");
        ContentPatcher.RemapForTests(clothes,new Dictionary<uint,uint>{{clothes.Id,0x10008001},{0x0100F001,0x01008001},{0x0500F001,0x05008001},{0x0500F002,0x05008002}});
        Check(clothes.ClothingBaseEffects.Keys.Any(k=>k.DataId==clothes.Id)&&clothes.ClothingBaseEffects.Keys.Any(k=>k.DataId==0x02000001),"Clothing self keys relocate while native player body keys stay fixed");
        Check(clonedPart.CloTextureEffects[0].OldTexture.DataId==0x05008001&&nativePart.CloTextureEffects[0].OldTexture.DataId==0x0500F001&&nativePart.CloTextureEffects[0].NewTexture.DataId==0x05008002,"Texture match keys follow cloned meshes but retain native-body substitution semantics");
        string unchangedOutput=Path.Combine(folder,"tampered-plan-must-not-build");plan.Entries[0].TargetId="0x04000001";
        Reject(()=>ContentPatcher.Build(plan,unchangedOutput),"Public plan mutation is rejected before publication");Check(!Directory.Exists(unchangedOutput),"A rejected plan creates no output or DAT copies");
        var unsigned=new ContentPatchPlan{SourceFolder=dats,CatalogPath=catalogPath,SelectedItems=["amber"]};
        Reject(()=>ContentPatcher.Build(unsigned,Path.Combine(folder,"unreviewed-must-not-build")),"A manually constructed or deserialized plan requires a fresh review");
        var authored=catalog.Items[0];string originalPackage=authored.Package;authored.Package="../../outside.json";JsonFiles.Write(catalogPath,catalog);
        Reject(()=>ContentPatcher.LoadCatalog(catalogPath),"Catalog paths cannot escape their package root");authored.Package=originalPackage;JsonFiles.Write(catalogPath,catalog);
        var fresh=ContentPatcher.Plan(dats,catalogPath,["amber"]);string alteredFile=Path.Combine(fixtures,"amber","0400F001.bin");byte[] preserved=File.ReadAllBytes(alteredFile);var edited=preserved.ToArray();edited[^1]^=1;File.WriteAllBytes(alteredFile,edited);
        string alteredOutput=Path.Combine(folder,"changed-package-must-not-build");Reject(()=>ContentPatcher.Build(fresh,alteredOutput),"Payload changes after review are rejected by fingerprint");Check(!Directory.Exists(alteredOutput),"Changed package rejection leaves destination absent");File.WriteAllBytes(alteredFile,preserved);
        var wrong=JsonFiles.Read<ContentPackage>(Path.Combine(fixtures,"amber","package.json"));string correctHash=wrong.ExternalReferences[0].Sha256;wrong.ExternalReferences[0].Sha256=new string('0',64);JsonFiles.Write(Path.Combine(fixtures,"amber","package.json"),wrong);
        Reject(()=>ContentPatcher.Plan(dats,catalogPath,["amber"]),"A mismatched shared native dependency is rejected");wrong.ExternalReferences[0].Sha256=correctHash;JsonFiles.Write(Path.Combine(fixtures,"amber","package.json"),wrong);
        wrong.Records.Add(new ContentPackageRecord{Id=wrong.Records[0].Id,Database="client_highres.dat",File=wrong.Records[0].File,Sha256=wrong.Records[0].Sha256});JsonFiles.Write(Path.Combine(fixtures,"amber","package.json"),wrong);
        Reject(()=>ContentPatcher.Plan(dats,catalogPath,["amber"]),"Unsafe bundled cross-DAT duplicate logical IDs are rejected");
        Check(Engine.DatNames.All(n=>Engine.Hash(Path.Combine(dats,n))==sourceBefore[n]),"Planning and every rejection leave all source DAT fingerprints unchanged");
        JsonFiles.Write(Path.Combine(folder,"content-patcher-tests.json"),new{Passed=true,Count=checks.Count,Checks=checks,SourceFolder=Path.GetFullPath(dats),SourceHashes=sourceBefore,ActualFullDatBuildExecuted=false,FullBuildValidation="Run content-build with the real catalog for atomic publication and full original-payload/metadata readback.",ToolAssemblySHA256=Engine.Hash(typeof(ContentPatcher).Assembly.Location)});
        return checks;

        void Check(bool condition,string text){if(!condition)throw new InvalidDataException("Content patcher test failed: "+text);checks.Add(text);}
        void Reject(Action action,string text){try{action();}catch(Exception ex)when(ex is InvalidDataException or IOException){checks.Add(text);return;}throw new InvalidDataException("Expected rejection: "+text);}
    }
}
