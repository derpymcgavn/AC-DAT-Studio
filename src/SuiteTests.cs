using System.Text.Json.Nodes;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Lib.IO;

namespace ACAssetTool;

public static class SuiteTests
{
    public static void Run(string dats,string folder)
    {
        if(Directory.Exists(folder))throw new IOException("Choose a new suite-test folder.");Directory.CreateDirectory(folder);
        var passed=new List<string>();
        void Check(bool result,string label){if(!result)throw new InvalidDataException("Suite test failed: "+label);passed.Add(label);Console.WriteLine("PASS: "+label);}
        using var engine=new Engine(dats,Console.WriteLine);
        var hashes=Engine.DatNames.ToDictionary(n=>n,n=>Engine.Hash(Path.Combine(dats,n)));
        passed.AddRange(PaletteTests.Run(engine.Dats,Path.Combine(folder,"palette-tests")));
        passed.AddRange(RigTests.Run(engine,Path.Combine(folder,"rig-tests")));
        passed.AddRange(RecordSafetyTests.Run(engine,Path.Combine(folder,"record-tests")));
        uint paletteId=engine.Dats.Portal.GetAllIdsOfType<Palette>().First();const uint animationId=0x03000514;
        uint paletteSetId=engine.Dats.Portal.GetAllIdsOfType<PalSet>().First();
        string assetFolder=Path.Combine(folder,"assets");var project=engine.Export(new[]{paletteId,animationId,paletteSetId},assetFolder);
        var paletteRecord=project.Records.Single(r=>JsonFiles.Id(r.Id)==paletteId);paletteRecord.Palette!.Colors[0]="#7F12A3E5";
        var animationRecord=project.Records.Single(r=>JsonFiles.Id(r.Id)==animationId);animationRecord.Animation!.Frames[0].Parts[0].Position[0]+=0.01f;
        JsonFiles.Write(Path.Combine(assetFolder,"project.json"),project);
        var preserveFolder=Path.Combine(folder,"edited");engine.Build(assetFolder,preserveFolder,true);
        using(var check=new Engine(preserveFolder))
        {
            Check(PaletteEditing.FormatColor(check.Dats.Get<Palette>(paletteId)!.Colors[0])=="#7F12A3E5","Palette colors edited at existing IDs in copied DATs");
            engine.Dats.Portal.TryGetFileBytes(paletteSetId,out var before);check.Dats.Portal.TryGetFileBytes(paletteSetId,out var after);
            Check(before!=null&&after!=null&&before.SequenceEqual(after),"Preserve-ID builds leave unedited exported dependencies byte-identical");
            var clip=check.Dats.Get<Animation>(animationId)!;
            Check(Math.Abs(clip.PartFrames[0].Frames[0].Origin.X-animationRecord.Animation.Frames[0].Parts[0].Position[0])<0.00001,"Animation frame transform edited at existing ID");
        }
        var cloneFolder=Path.Combine(folder,"cloned");var ids=engine.Build(assetFolder,cloneFolder);
        using(var check=new Engine(cloneFolder))
        {
            Check(check.Dats.Get<Palette>(JsonFiles.Id(ids[JsonFiles.Hex(paletteId)]))!=null,"Multi-root palette and animation cloned to new IDs");
            Check(Engine.Pack(check.Dats.Get<Animation>(animationId)!).SequenceEqual(Engine.Pack(engine.Dats.Get<Animation>(animationId)!)),"Clone build retains original animation bytes");
        }
        // Known cell and localization records use the same in-app structured document editor.
        uint landId=engine.Dats.Cell.Tree.First(e=>(e.Id&0xFFFF)==0xFFFF).Id;
        string cellFolder=Path.Combine(folder,"cell-project");var cp=RecordWorkspace.Export(engine,new[]{landId},cellFolder,"client_cell_1.dat",Console.WriteLine);
        Check(cp.Records[0].RecordJson!=null,"Cell terrain record has a verified structured editor document");
        var cellPath=Path.Combine(cellFolder,cp.Records[0].RecordJson!);var cellJson=JsonNode.Parse(File.ReadAllText(cellPath))!;
        var height=Convert.FromBase64String(cellJson["$fields"]!["Height"]!["$bytes"]!.GetValue<string>());height[0]=(byte)(height[0]==255?254:height[0]+1);
        cellJson["$fields"]!["Height"]!["$bytes"]=Convert.ToBase64String(height);File.WriteAllText(cellPath,cellJson.ToJsonString(JsonFiles.Options));
        var cellBuild=Path.Combine(folder,"cell-build");engine.Build(cellFolder,cellBuild,true);
        using(var check=new Engine(cellBuild))Check(check.Dats.Cell.Get<LandBlock>(landId)!.Height[0]==height[0],"Structured terrain height edit survives cell DAT readback");
        uint stringId=engine.Dats.Local.GetAllIdsOfType<StringTable>().First();
        string localFolder=Path.Combine(folder,"local-project");var lp=RecordWorkspace.Export(engine,new[]{stringId},localFolder,"client_local_English.dat",Console.WriteLine);
        Check(lp.Records[0].RecordJson!=null,"Localization record has a verified structured editor document");
        var localPath=Path.Combine(localFolder,lp.Records[0].RecordJson!);var localJson=JsonNode.Parse(File.ReadAllText(localPath))!;
        Check(ChangeFirstText(localJson),"A localization string is editable in structured record JSON");
        File.WriteAllText(localPath,localJson.ToJsonString(JsonFiles.Options));
        var localBuild=Path.Combine(folder,"local-build");engine.Build(localFolder,localBuild,true);
        using(var check=new Engine(localBuild))Check(check.Inspect("client_local_English.dat",stringId).Contains(" [studio test]"),"Localization string edit survives language DAT readback");
        // Palette and indexed-pixel edits in one workspace must use the edited palette
        // during quantization, including when the texture itself lives in highres.dat.
        const uint indexedId=0x06003797;var comboFolder=Path.Combine(folder,"palette-texture-project");var combo=engine.Export(indexedId,comboFolder);
        var imageRecord=combo.Records.Single(r=>JsonFiles.Id(r.Id)==indexedId);var render=(RenderSurface)engine.Read(indexedId);
        var comboPalette=combo.Records.Single(r=>JsonFiles.Id(r.Id)==render.DefaultPaletteId);
        comboPalette.Palette!.Colors[1]="#FF13A7D1";JsonFiles.Write(Path.Combine(comboFolder,"project.json"),combo);
        var png=Path.Combine(comboFolder,imageRecord.Texture!);var pixels=PixelImage.LoadPng(png);new byte[]{209,167,19,255}.CopyTo(pixels.Bgra,0);pixels.SavePng(png);
        var comboBuild=Path.Combine(folder,"palette-texture-build");engine.Build(comboFolder,comboBuild,true);
        using(var check=new Engine(comboBuild))
        {
            var imported=check.Dats.Get<RenderSurface>(indexedId)!;int index=imported.Format==DatReaderWriter.Enums.PixelFormat.PFID_P8?imported.SourceData[0]:BitConverter.ToUInt16(imported.SourceData,0);
            Check(index==1&&PaletteEditing.FormatColor(check.Dats.Get<Palette>(render.DefaultPaletteId)!.Colors[1])=="#FF13A7D1","Simultaneous palette and indexed-PNG edit quantizes against edited colors");
        }
        var protectedPalette=engine.Dats.Get<Palette>(paletteId)!;var badDocument=RecordCodec.Export(protectedPalette).Replace(typeof(Palette).FullName!,"System.IO.FileInfo",StringComparison.Ordinal);
        bool badType=false;try{RecordCodec.Apply(protectedPalette,badDocument);}catch(InvalidDataException){badType=true;}
        Check(badType,"Structured record editor rejects arbitrary CLR type activation");
        foreach(var name in Engine.DatNames)Check(hashes[name]==Engine.Hash(Path.Combine(dats,name)),"Source hash unchanged: "+name);
        JsonFiles.Write(Path.Combine(folder,"suite-test-results.json"),new {Passed=true,Checks=passed,Limitations="Offscreen preview is tested separately. Original-client gameplay, custom skeleton authoring and visual world editing remain outside this validation."});
        Console.WriteLine($"SUITE TESTS PASSED: {passed.Count} checks.");
    }
    private static bool ChangeFirstText(JsonNode node)
    {
        if(node is JsonObject obj)
        {
            if(obj["$fields"] is JsonObject fields&&fields["Value"] is JsonValue text&&text.TryGetValue<string>(out var value)) {fields["Value"]=value+" [studio test]";return true;}
            foreach(var pair in obj)if(pair.Value!=null&&ChangeFirstText(pair.Value))return true;
        }
        else if(node is JsonArray array)foreach(var item in array)if(item!=null&&ChangeFirstText(item))return true;
        return false;
    }
}
