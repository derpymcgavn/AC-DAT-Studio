using System.Collections;
using System.Reflection;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DatReaderWriter;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Lib.Attributes;
using DatReaderWriter.Lib.IO;
using DatReaderWriter.Lib.IO.DatBTree;
using DatReaderWriter.Types;

namespace ACAssetTool;

/// <summary>Data-only selectable packages. All writes are to a new verified DAT folder.</summary>
public static class ContentPatcher
{
    private sealed record PreparedRecord(string PackageId, string Database, uint SourceId, uint TargetId, string Mode, byte[] Bytes, IReadOnlyList<uint>? MergeKeys = null);
    private sealed record PreparedPackage(string Id, Dictionary<uint,uint> Map, JsonObject? ServerTemplate, string Notes, List<PreparedContentCompanion> Companions, List<string> RuntimeRequirements, string ServerMode, string? ExpectedServerTemplate);
    private sealed record Prepared(ContentPatchPlan PublicPlan, List<PreparedRecord> Records, List<PreparedPackage> Packages);
    private sealed record Seal(string Snapshot,List<PreparedRecord> Records);
    private static readonly ConditionalWeakTable<ContentPatchPlan,Seal> Plans = new();
    private static readonly HashSet<uint> Supported = [1,2,3,4,5,6,7,8,9,0x0F,0x10,0x11,0x32,0x33,0x34];
    private static readonly Regex Slug = new("^[a-z0-9]+(?:-[a-z0-9]+)*$", RegexOptions.CultureInvariant);
    private static string Snapshot(ContentPatchPlan plan) => JsonSerializer.Serialize(plan, JsonFiles.Options);
    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static string Fingerprint(IEnumerable<string> lines) => Digest(Encoding.UTF8.GetBytes(string.Join("\n",lines)));
    private static void Need([DoesNotReturnIf(false)] bool condition,string message) { if(!condition)throw new InvalidDataException(message); }
    private static bool Sha(string? text) => text is {Length:64} && text.All(Uri.IsHexDigit);
    private static string FileHash(string path,string? expected,string description)
    {
        Need(Sha(expected),$"{description}: a SHA-256 fingerprint is required.");
        Need(File.Exists(path),$"{description}: missing file {Path.GetFileName(path)}.");
        string actual=Engine.Hash(path);Need(actual.Equals(expected,StringComparison.OrdinalIgnoreCase),$"{description}: package file fingerprint differs.");return actual;
    }
    private static uint Id(string text)
    {
        try{return JsonFiles.Id(text);}catch(Exception ex)when(ex is FormatException or OverflowException or ArgumentException){throw new InvalidDataException($"Invalid hexadecimal DAT ID: {text}.",ex);}
    }
    private static void DatabaseName(string name,bool writable)
    {
        Need(Engine.DatNames.Contains(name,StringComparer.Ordinal),$"Unknown DAT file: {name}.");
        if(writable)Need(name is "client_portal.dat" or "client_highres.dat","Content packages currently write only portal and highres records.");
    }

    public static ContentCatalog LoadCatalog(string catalogPath)
    {
        catalogPath=Path.GetFullPath(catalogPath);Engine.RejectReparseAncestors(catalogPath);
        Need(File.Exists(catalogPath),"Choose a content catalog JSON file.");
        Need(new FileInfo(catalogPath).Length<=8*1024*1024,"The content catalog is too large.");
        var catalog=JsonFiles.Read<ContentCatalog>(catalogPath);
        Need(catalog.SchemaVersion is 1 or 2 && catalog.Items is {Count:>0 and <=1000},"Unsupported or empty content catalog. Use the matching Content Patcher release.");
        Need(!string.IsNullOrWhiteSpace(catalog.Title),"The content catalog needs a title.");
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);string root=Path.GetDirectoryName(catalogPath)!;
        foreach(var item in catalog.Items)
        {
            Need(item!=null&&Slug.IsMatch(item.Id??"")&&seen.Add(item.Id!),"Catalog item IDs must be unique lowercase slugs.");
            Need(!string.IsNullOrWhiteSpace(item!.Name)&&!string.IsNullOrWhiteSpace(item.Package),"Catalog items need a name and package path.");
            Need(File.Exists(Engine.SafePath(root,item.Package)), $"Missing package for {item.Name}.");
            var package = JsonFiles.Read<ContentPackage>(Engine.SafePath(root,item.Package));
            item.RuntimeRequirements = package.RuntimeRequirements ?? [];
            if(!string.IsNullOrWhiteSpace(item.PreviewImage))Need(File.Exists(Engine.SafePath(root,item.PreviewImage)), $"Missing preview for {item.Name}.");
        }
        return catalog;
    }

    public static ContentPatchPlan Plan(string datFolder,string catalogPath,IEnumerable<string> selectedIds,Action<string>? log=null)
    {
        var prepared=Prepare(datFolder,catalogPath,selectedIds,log??(_=>{}));
        Plans.Add(prepared.PublicPlan,new Seal(Snapshot(prepared.PublicPlan),prepared.Records));return prepared.PublicPlan;
    }

    private static Prepared Prepare(string datFolder,string catalogPath,IEnumerable<string> selectedIds,Action<string> log)
    {
        datFolder=Path.GetFullPath(datFolder);catalogPath=Path.GetFullPath(catalogPath);
        Engine.RejectReparseAncestors(datFolder);var catalog=LoadCatalog(catalogPath);
        Need(selectedIds!=null,"Select at least one item.");var selected=selectedIds!.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        Need(selected.Length>0,"Select at least one item.");
        Need(selected.All(s=>catalog.Items.Any(i=>i.Id==s)),"The selection contains an unknown catalog item.");
        var plan=new ContentPatchPlan{SourceFolder=datFolder,CatalogPath=catalogPath,SelectedItems=selected.ToList()};
        plan.PackageFingerprints["$catalog"]=Engine.Hash(catalogPath);
        using var engine=new Engine(datFolder);
        foreach(string name in Engine.DatNames){log($"Checking {name}…");plan.SourceHashes[name]=Engine.Hash(Path.Combine(datFolder,name));}
        var occupied=engine.Dats.Portal.Tree.Select(e=>e.Id).Concat(engine.Dats.HighRes.Tree.Select(e=>e.Id)).ToHashSet();
        var allocated=occupied.ToHashSet();var next=new Dictionary<uint,uint>();
        var packages=new List<(ContentPackage Package,string Root,string Manifest,List<(ContentPackageRecord Record,uint Id,DBObj Object)> Objects)>();
        var fixedTargets=new Dictionary<(string Database,uint Id),string>();
        string catalogRoot=Path.GetDirectoryName(catalogPath)!;
        foreach(string selectedId in selected)
        {
            var item=catalog.Items.Single(i=>i.Id==selectedId);string manifest=Engine.SafePath(catalogRoot,item.Package);
            Need(new FileInfo(manifest).Length<=16*1024*1024,$"Package {item.Name} is too large.");
            var package=JsonFiles.Read<ContentPackage>(manifest);string root=Path.GetDirectoryName(manifest)!;
            Need(package.SchemaVersion is 1 or 2 && package.Id==selectedId&&package.Records is {Count:>0 and <=100000}&&package.Roots is {Count:>0}&&package.ExternalReferences!=null,$"Unsupported or incomplete package: {item.Name}.");
            var objectRows=new List<(ContentPackageRecord Record,uint Id,DBObj Object)>();var ids=new HashSet<uint>();var physicalIds=new HashSet<(string Database,uint Id)>();
            foreach(var record in package.Records)
            {
                Need(record!=null,$"Missing record in {item.Name}.");DatabaseName(record!.Database,true);uint id=Id(record.Id);
                Need(Supported.Contains(id>>24),$"{item.Name}: record type {id>>24:X2} is not supported for relocation.");
                Need(record.Database!="client_highres.dat"||(id>>24) is 6 or 7,"Only image records can be bundled in highres DATs.");
                Need(physicalIds.Add((record.Database,id)),$"{item.Name}: duplicate physical record {record.Database}:{id:X8}.");
                if(!ids.Add(id))
                    Need((id>>24) is 6 or 7 && objectRows.All(r=>r.Id!=id||r.Record.Mode==record.Mode),$"{item.Name}: only matching portal/highres image variants may share a source ID and mode.");
                Need(record.Mode is "add" or "replace" || ContentMerges.IsMerge(record.Mode),$"{item.Name}: unsupported content record mode.");
                string path=Engine.SafePath(root,record.File);FileHash(path,record.Sha256,$"{item.Name} record {id:X8}");
                Need(new FileInfo(path).Length is >0 and <=64*1024*1024,$"Record {id:X8} has an unsupported size.");
                byte[] bytes=File.ReadAllBytes(path);Need(Digest(bytes).Equals(record.Sha256,StringComparison.OrdinalIgnoreCase),"Record changed while being read.");DBObj obj=Parse(id,bytes);
                if(record.Mode!="add")
                {
                    Need(Sha(record.ExpectedOriginalSha256),$"Replacement {id:X8} requires the original record fingerprint.");
                    Need(engine.Database(record.Database).TryGetFileBytes(id,out var original)&&Digest(original).Equals(record.ExpectedOriginalSha256,StringComparison.OrdinalIgnoreCase),$"{item.Name}: replacement {id:X8} does not match the expected source version. Choose a compatible DAT set.");
                    if(fixedTargets.TryGetValue((record.Database,id),out var otherMode))
                        Need(ContentMerges.IsMerge(record.Mode)&&otherMode==record.Mode,$"Two selected packages replace {record.Database}:{id:X8}. Choose one appearance.");
                    else fixedTargets.Add((record.Database,id),record.Mode);
                    if(ContentMerges.IsMerge(record.Mode))
                    {
                        var baseObject=Parse(id,original);
                        _=ContentMerges.Apply(baseObject,obj,record.Mode,record.MergeKeys);
                    }
                    allocated.Add(id);
                }
                objectRows.Add((record,id,obj));
            }
            Need(package.Roots.Select(Id).All(ids.Contains),$"{item.Name}: every root must be included in its package.");
            packages.Add((package,root,manifest,objectRows));
        }
        var output=new List<PreparedRecord>();var preparedPackages=new List<PreparedPackage>();
        var serverWcids=new HashSet<uint>();var serverNames=new HashSet<string>(StringComparer.Ordinal);
        foreach(var row in packages)
        {
            var package=row.Package;log($"Planning {package.Id}…");var fingerprint=new List<string>{"manifest="+Engine.Hash(row.Manifest)};
            var objects=row.Objects.GroupBy(r=>r.Id).ToDictionary(g=>g.Key,g=>g.OrderBy(r=>r.Record.Database=="client_highres.dat"?0:1).First().Object);var map=new Dictionary<uint,uint>();
            foreach(var record in row.Objects.OrderBy(r=>r.Id).DistinctBy(r=>r.Id))
            {
                uint target=record.Id;
                if(record.Record.Mode=="add")
                {
                    uint type=record.Id>>24,maximum=(type<<24)|((type is 5 or 6 or 7)?0x00FFFFFFu:0x0000FFFFu);
                    uint candidate=next.GetValueOrDefault(type,(type<<24)|0x8000u);
                    while(candidate<=maximum&&allocated.Contains(candidate))candidate++;
                    Need(candidate<=maximum,$"No valid free IDs remain for DAT type {type:X2}.");target=candidate;allocated.Add(target);next[type]=candidate+1;
                }
                map.Add(record.Id,target);
            }
            foreach(var record in row.Objects.OrderBy(r=>r.Id).ThenBy(r=>r.Record.Database,StringComparer.Ordinal))fingerprint.Add($"record={record.Record.Database}:{record.Id:X8}:{record.Record.Sha256.ToUpperInvariant()}");
            var external=new Dictionary<(string Database,uint Id),string>();
            foreach(var reference in package.ExternalReferences)
            {
                Need(reference!=null,$"{package.Id}: missing external reference.");DatabaseName(reference!.Database,false);uint id=Id(reference.Id);
                Need(Sha(reference.Sha256)&&external.TryAdd((reference.Database,id),reference.Sha256.ToUpperInvariant()),$"{package.Id}: invalid or duplicate external reference {id:X8}.");
                Need(engine.Database(reference.Database).TryGetFileBytes(id,out var bytes)&&Digest(bytes).Equals(reference.Sha256,StringComparison.OrdinalIgnoreCase),$"{package.Id}: required native/shared record {reference.Database}:{id:X8} differs or is missing. This package needs a compatible DAT set.");
                Need(!fixedTargets.TryGetValue((reference.Database,id),out var fixedMode)||ContentMerges.IsMerge(fixedMode)||row.Objects.Any(r=>r.Id==id&&r.Record.Database==reference.Database&&r.Record.Mode=="replace"),$"{package.Id}: another selected appearance replaces required shared record {reference.Database}:{id:X8}. Build these as separate compatible packages.");
                fingerprint.Add($"external={reference.Database}:{id:X8}:{reference.Sha256.ToUpperInvariant()}");
            }
            void RequireExternal(uint id)
            {
                Need(external.Keys.Any(k=>k.Id==id&&k.Database is "client_portal.dat" or "client_highres.dat"),$"{package.Id}: dependency {id:X8} is not bundled or fingerprinted in the asset DAT namespace.");
                // Pin every physical variant, including the highres image counterpart.
                foreach(string name in Engine.DatNames.Take(2))
                    if(engine.Database(name).Tree.HasFile(id))Need(external.ContainsKey((name,id)),$"{package.Id}: external dependency {name}:{id:X8} also exists and must be fingerprinted.");
            }
            foreach(var obj in row.Objects.Select(r=>r.Object))
            {
                foreach(uint dependency in EnumerateReferences(obj))if(!objects.ContainsKey(dependency))RequireExternal(dependency);
                // Body texture substitutions match an existing native texture, even when
                // a separate, same-numbered texture is deliberately included as new art.
                if(obj is ClothingTable clothes)
                    foreach(var part in clothes.ClothingBaseEffects.Values.SelectMany(b=>b.CloObjectEffects))
                        if(part.ModelId.DataId==0||!objects.ContainsKey(part.ModelId.DataId))
                            foreach(var texture in part.CloTextureEffects)RequireExternal(texture.OldTexture);
                ValidateObject(obj,obj,id=>objects.GetValueOrDefault(id)??ReadNative(engine,id));
            }
            JsonObject? server=null;string? expectedServer=null;
            if(package.ServerTemplate!=null)
            {
                string template=Engine.SafePath(row.Root,package.ServerTemplate);string hash=FileHash(template,package.ServerTemplateSha256,$"{package.Id} ACE binding template");
                Need(new FileInfo(template).Length<=4*1024*1024,"ACE binding template is too large.");
                server=JsonNode.Parse(File.ReadAllText(template)) as JsonObject??throw new InvalidDataException("An ACE binding template must be a JSON object.");
                Need(server["DID"] is JsonObject,$"{package.Id}: an ACE binding template requires a DID object.");
                var did=(JsonObject)server["DID"]!;
                foreach(var property in did.ToArray())
                {
                    Need(uint.TryParse(property.Key,out uint propertyType),"ACE DID property keys must be numeric.");uint id=property.Value?.GetValue<uint>()??throw new InvalidDataException("Missing ACE DID value.");
                    if(ContentServerData.IsDatReference(propertyType,id))
                    {
                        if(!objects.ContainsKey(id))RequireExternal(id);
                        did[property.Key]=map.GetValueOrDefault(id,id);
                    }
                }
                fingerprint.Add("template="+hash);
                _=ContentServerData.RenderInsertOnlySql(server.ToJsonString(JsonFiles.Options));
                Need(package.ServerTemplateMode is "insert" or "update-appearance","Unsupported server template mode.");
                if(package.ServerTemplateMode=="update-appearance")
                {
                    Need(package.ExpectedServerTemplate!=null,"A native appearance update requires its original server definition.");
                    string before=Engine.SafePath(row.Root,package.ExpectedServerTemplate!);
                    fingerprint.Add("server-before="+FileHash(before,package.ExpectedServerTemplateSha256,"Native server appearance baseline"));
                    expectedServer=File.ReadAllText(before);_=ContentAppearanceSql.Render(expectedServer,server.ToJsonString(JsonFiles.Options));
                }
                Need(serverWcids.Add(server["Wcid"]!.GetValue<uint>())&&serverNames.Add(server["ClassName"]!.GetValue<string>()),"Two selected packages use the same ACE WCID or class name. Choose unique server item identities before combining these packages.");
                plan.Warnings.Add($"{package.Id}: matching ACE DID bindings are exported; its server WCID is retained. Review/install the server definition and distribute this exact mapped DAT pack to every player on that shard.");
            }
            else if(map.Any(p=>p.Key!=p.Value)&&package.Records.Any(r=>Id(r.Id)>>24 is 2 or 0x10))
                plan.Warnings.Add($"{package.Id}: relocated setup/clothing IDs need matching server item bindings. No complete ACE binding template is included.");
            Need(package.RuntimeRequirements != null && package.CompanionFiles != null, "Invalid server support metadata.");
            foreach(string feature in package.RuntimeRequirements)
            {
                Need(Regex.IsMatch(feature,"^[a-z0-9][a-z0-9.-]{0,100}$"), "Invalid server feature identifier.");
                plan.Warnings.Add($"{package.Id}: requires server feature {feature}. Review the included server support files before using this item.");
            }
            var companions=ContentCompanions.Prepare(package,row.Root,map,RequireExternal);
            foreach(var file in companions)fingerprint.Add($"companion={file.OutputPath}:{file.SourceSha256.ToUpperInvariant()}");
            // Keep each package's source ID namespace separate; two unrelated packs
            // are free to have authored their mesh as 0100F000, for example.
            foreach(var record in row.Objects.OrderBy(r=>r.Id))
            {
                var baseline=Parse(record.Id,Engine.Pack(record.Object));
                Remap(record.Object,map,objects.Keys.ToHashSet());
                DBObj authored=record.Object;
                if(ContentMerges.IsMerge(record.Record.Mode))
                {
                    Need(engine.Database(record.Record.Database).TryGetFileBytes(record.Id,out var nativeBytes),"Native merge source disappeared.");
                    authored=ContentMerges.Apply(Parse(record.Id,nativeBytes),record.Object,record.Record.Mode,record.Record.MergeKeys);
                }
                byte[] bytes=Engine.Pack(authored);var reparsed=Parse(map[record.Id],bytes);
                ValidateObject(reparsed,baseline,id=>objects.Values.FirstOrDefault(o=>o.Id==id)??ReadNative(engine,id),checkRig:false);
                output.Add(new PreparedRecord(package.Id,record.Record.Database,record.Id,map[record.Id],record.Record.Mode,bytes,record.Record.MergeKeys));
                plan.Entries.Add(new ContentPatchEntry{PackageId=package.Id,Database=record.Record.Database,SourceId=JsonFiles.Hex(record.Id),TargetId=JsonFiles.Hex(map[record.Id]),Action=record.Record.Mode,Bytes=bytes.Length});
            }
            plan.PackageFingerprints[package.Id]=Fingerprint(fingerprint.Order(StringComparer.Ordinal));
            preparedPackages.Add(new PreparedPackage(package.Id,map,server,package.Notes,companions,package.RuntimeRequirements,package.ServerTemplateMode,expectedServer));
        }
        // Several items may share the same native attachment socket or actor FX table.
        // Merge their declared keys once; conflicting keys remain an error.
        output=output.GroupBy(r=>(r.Database,r.TargetId)).Select(group=>
        {
            var records=group.ToArray();var first=records[0];if(records.Length==1)return first;
            Need(records.All(r=>ContentMerges.IsMerge(r.Mode)&&r.Mode==first.Mode),"Selected package target IDs conflict.");
            DBObj combined=Parse(first.TargetId,first.Bytes);
            foreach(var record in records.Skip(1))combined=ContentMerges.Apply(combined,Parse(record.TargetId,record.Bytes),record.Mode,record.MergeKeys!);
            return first with {PackageId=string.Join(",",records.Select(r=>r.PackageId)),Bytes=Engine.Pack(combined)};
        }).ToList();
        Need(output.Select(r=>(r.Database,r.TargetId)).Distinct().Count()==output.Count,"Selected package target IDs conflict.");
        int added=output.Count(r=>r.Mode=="add"),replaced=output.Count-added;
        plan.Summary=$"{selected.Length} selected item(s); {added:N0} new records and {replaced:N0} verified updates to existing records. Source DATs stay unchanged. A separate matched DAT pack and per-item ID maps will be written.";
        plan.Warnings.Add("ID allocation is per shard build. Players must use the identical built pack; independently allocating IDs on each player's client can disagree with the server.");
        if(replaced>0)plan.Warnings.Add("Appearance replacements keep their original IDs and require the exact source record version shown by the package.");
        return new Prepared(plan,output,preparedPackages);
    }

    public static ContentPatchResult Build(ContentPatchPlan plan,string outputFolder,Action<string>? log=null)
    {
        log??=_=>{};ArgumentNullException.ThrowIfNull(plan);
        if(!Plans.TryGetValue(plan,out var seal))throw new InvalidDataException("Prepare a fresh patch plan in this process before building.");
        Need(Snapshot(plan)==seal.Snapshot,"The reviewed patch plan was modified. Plan the selection again.");
        outputFolder=Path.GetFullPath(outputFolder);string source=Path.GetFullPath(plan.SourceFolder),catalogRoot=Path.GetDirectoryName(Path.GetFullPath(plan.CatalogPath))!;
        Need(!Directory.Exists(outputFolder)&&!File.Exists(outputFolder),"Choose a new, empty output folder. Existing folders are never overwritten.");
        Need(!Within(outputFolder,source)&&!Within(source,outputFolder)&&!Within(outputFolder,catalogRoot)&&!Within(catalogRoot,outputFolder),"Choose an output folder separate from the source DATs and content catalog.");
        Engine.RejectReparseAncestors(outputFolder);
        var prepared=Prepare(plan.SourceFolder,plan.CatalogPath,plan.SelectedItems,log);
        Need(Snapshot(prepared.PublicPlan)==seal.Snapshot,"Source DATs, selected package files or catalog changed after the plan. Review a new plan.");
        string parent=Path.GetDirectoryName(outputFolder)!;Directory.CreateDirectory(parent);string staging=Path.Combine(parent,".ac-content-patch-"+Guid.NewGuid().ToString("N"));
        var locks=new List<FileStream>();
        try
        {
            // Deny concurrent source writes/deletes while the matched set is copied.
            foreach(string name in Engine.DatNames)locks.Add(new FileStream(Path.Combine(source,name),FileMode.Open,FileAccess.Read,FileShare.Read));
            using var engine=new Engine(source);
            foreach(string name in Engine.DatNames)Need(Engine.Hash(Path.Combine(source,name))==plan.SourceHashes[name],"Source DATs changed before copying. Plan again.");
            Directory.CreateDirectory(staging);
            foreach(string name in Engine.DatNames){log($"Copying {name}…");File.Copy(Path.Combine(source,name),Path.Combine(staging,name));}
            foreach(string databaseName in Engine.DatNames.Take(2))
            {
                var changes=prepared.Records.Where(r=>r.Database==databaseName).ToArray();if(changes.Length==0)continue;
                var sourceDb=engine.Database(databaseName);using var allocator=new AssetBlockAllocator(new DatDatabaseOptions{FilePath=Path.Combine(staging,databaseName),AccessType=DatAccessType.ReadWrite});
                var changed=changes.Select(r=>r.TargetId).ToHashSet();var entries=sourceDb.Tree.Where(e=>!changed.Contains(e.Id)).ToList();
                foreach(var record in changes)
                {
                    bool exists=sourceDb.Tree.TryGetFile(record.TargetId,out var original);Need(exists==(record.Mode!="add"),"An allocated DAT target changed before writing.");
                    var entry=exists?original:new DatBTreeFile{Id=record.TargetId,Version=2,Iteration=sourceDb.Iteration.CurrentIteration};
                    entry.Offset=allocator.WriteBlock(record.Bytes,record.Bytes.Length);entry.Size=(uint)record.Bytes.Length;entry.Flags&=~DatBTreeFileFlags.IsCompressed;
                    if(!exists)entry.Date=DateTime.UtcNow;entries.Add(entry);
                }
                log($"Writing {databaseName} index…");DatIndexWriter.Write(allocator,entries);
            }
            long originals=0;
            using(var check=new Engine(staging))
            {
                foreach(var record in prepared.Records)
                {
                    Need(check.Database(record.Database).TryGetFileBytes(record.TargetId,out var bytes)&&bytes.SequenceEqual(record.Bytes),$"Written record failed readback: {record.Database}:{record.TargetId:X8}.");Parse(record.TargetId,bytes);
                }
                var changed=prepared.Records.Select(r=>(r.Database,r.TargetId)).ToHashSet();
                foreach(string name in Engine.DatNames)
                {
                    log($"Verifying original {name} records…");var before=engine.Database(name);var after=check.Database(name);
                    foreach(var entry in before.Tree)
                    {
                        originals++;if(changed.Contains((name,entry.Id)))continue;
                        Need(after.Tree.TryGetFile(entry.Id,out var actual)&&entry.Offset==actual.Offset&&entry.Size==actual.Size&&entry.Flags==actual.Flags&&entry.Version==actual.Version&&entry.RawDate==actual.RawDate&&entry.Iteration==actual.Iteration,$"Unchanged metadata failed verification: {name}:{entry.Id:X8}.");
                        Need(before.TryGetFileBytes(entry.Id,out var a,false)&&after.TryGetFileBytes(entry.Id,out var b,false)&&a.SequenceEqual(b),$"Unchanged payload failed verification: {name}:{entry.Id:X8}.");
                    }
                    Need(after.Tree.Count()==before.Tree.Count()+prepared.Records.Count(r=>r.Database==name&&r.Mode=="add"),$"Unexpected record count in {name}.");
                }
            }
            foreach(var package in prepared.Packages)
            {
                Directory.CreateDirectory(Path.Combine(staging,"item-id-maps"));JsonFiles.Write(Path.Combine(staging,"item-id-maps",package.Id+".json"),package.Map.ToDictionary(p=>JsonFiles.Hex(p.Key),p=>JsonFiles.Hex(p.Value)));
                if(package.ServerTemplate!=null)
                {
                    Directory.CreateDirectory(Path.Combine(staging,"server-bindings"));string binding=Path.Combine(staging,"server-bindings",package.Id+".json");
                    File.WriteAllText(binding,package.ServerTemplate.ToJsonString(JsonFiles.Options));
                    if(package.ServerMode=="update-appearance")
                    {
                        File.WriteAllText(Path.Combine(staging,"server-bindings",package.Id+".before.json"),package.ExpectedServerTemplate!);
                        File.WriteAllText(Path.Combine(staging,"server-bindings",package.Id+".sql"),ContentAppearanceSql.Render(package.ExpectedServerTemplate!,package.ServerTemplate.ToJsonString(JsonFiles.Options)));
                    }
                    else ContentServerData.WriteInsertOnlySql(binding,Path.Combine(staging,"server-bindings",package.Id+".sql"));
                }
                foreach(var file in package.Companions)
                {
                    string supportRoot=Path.Combine(staging,"server-support",package.Id);
                    string path=Engine.SafePath(supportRoot,file.OutputPath);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllBytes(path,file.Bytes);
                    Need(Engine.Hash(path)==Digest(file.Bytes),"Server support export readback failed.");
                }
            }
            var requiredFeatures=prepared.Packages.SelectMany(p=>p.RuntimeRequirements).Distinct().Order(StringComparer.Ordinal).ToArray();
            JsonFiles.Write(Path.Combine(staging,"server-requirements.json"),new{RequiredFeatures=requiredFeatures,AutomaticallyInstalled=false,SupportFiles=prepared.Packages.SelectMany(p=>p.Companions.Select(f=>new{Package=p.Id,Path=f.OutputPath,SourceSHA256=f.SourceSha256,OutputSHA256=Digest(f.Bytes)})).ToArray()});
            var finalHashes=Engine.DatNames.ToDictionary(n=>n,n=>Engine.Hash(Path.Combine(staging,n)));
            JsonFiles.Write(Path.Combine(staging,"patch-plan.json"),plan);
            JsonFiles.Write(Path.Combine(staging,"patch-report.json"),new{Passed=true,SchemaVersion=2,SelectedItems=plan.SelectedItems,plan.Entries,plan.SourceHashes,plan.PackageFingerprints,FinalHashes=finalHashes,AddedRecords=prepared.Records.Count(r=>r.Mode=="add"),UpdatedRecords=prepared.Records.Count(r=>r.Mode!="add"),OriginalEntriesVerified=originals,AllUnchangedPayloadsAndMetadataExact=true,AllChangedRecordsRoundTripAndReadbackExact=true,SourceDatsUnchanged=true,NoWorldOrShardWrites=true,ServerExportsGeneratedButNotInstalled=true,RequiredServerFeatures=requiredFeatures,InGameVisualVerified=false,PackageNotes=prepared.Packages.ToDictionary(p=>p.Id,p=>p.Notes),Warnings=plan.Warnings});
            File.WriteAllText(Path.Combine(staging,"READ-ME-FIRST.txt"),"Verified content DAT pack\n\n"+plan.Summary+"\n\n"+string.Join("\n",plan.Warnings)+"\n\nOriginal DATs were read-only. To undo, return to the original DAT folder. This output is not installed automatically.\n\nserver-bindings/*.json contains remapped ACE property bindings; matching *.sql files are guarded item inserts or appearance-only updates for existing native items. No SQL is run by this application. The shard owner must review the full item definition and WCID, apply the matching definition, and distribute this exact built pack to all players. Inserts reject existing WCIDs. Native appearance updates check their original appearance and preserve gameplay properties. Do not independently remap on players' PCs.\n\nPortal and highres image variants share one mapped logical ID and retain their individual payloads. Native script-table and attachment-socket updates merge only declared keys. server-requirements.json lists required ACE features; server-support contains remapped data and source references for manual integration. No source code is compiled or executed by the patcher. Actual in-game testing remains required.\n");
            foreach(string name in Engine.DatNames)Need(Engine.Hash(Path.Combine(source,name))==plan.SourceHashes[name],"Source DAT fingerprint changed during the build.");
            Directory.Move(staging,outputFolder);log("Verified content pack complete.");
            return new ContentPatchResult{Passed=true,OutputFolder=outputFolder,AddedRecords=prepared.Records.Count(r=>r.Mode=="add"),ReplacedRecords=prepared.Records.Count(r=>r.Mode!="add"),ReportPath=Path.Combine(outputFolder,"patch-report.json")};
        }
        catch
        {
            if(Directory.Exists(staging))File.WriteAllText(Path.Combine(staging,"BUILD-FAILED.txt"),"Incomplete patch build. Do not use these DAT files. The source DATs were not modified.");throw;
        }
        finally{foreach(var stream in locks)stream.Dispose();}
    }

    internal static byte[] PlannedBytesForTests(ContentPatchPlan plan,string packageId,string sourceId,string? database=null)
    {
        Need(Plans.TryGetValue(plan,out var seal),"Missing test plan.");return seal!.Records.Single(r=>r.PackageId==packageId&&r.SourceId==Id(sourceId)&&(database==null||r.Database==database)).Bytes.ToArray();
    }
    internal static void RemapForTests(DBObj obj,IReadOnlyDictionary<uint,uint> map)=>Remap(obj,map,map.Keys.ToHashSet());

    private static bool Within(string path,string root)=>path.Equals(root,StringComparison.OrdinalIgnoreCase)||path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    private static DBObj? ReadNative(Engine engine,uint id){try{return engine.Read(id);}catch{return null;}}
    public static DBObj Parse(uint id,byte[] bytes)
    {
        DBObj obj=(id>>24) switch{1=>new GfxObj(),2=>new Setup(),3=>new Animation(),4=>new Palette(),5=>new SurfaceTexture(),6 or 7=>new RenderSurface(),8=>new Surface(),9=>new MotionTable(),0x0F=>new PalSet(),0x10=>new ClothingTable(),0x11=>new GfxObjDegradeInfo(),0x32=>new ParticleEmitter(),0x33=>new PhysicsScript(),0x34=>new PhysicsScriptTable(),_=>throw new InvalidDataException($"Record {id:X8} cannot be safely relocated by this patcher.")};
        if(obj.GetType().GetCustomAttribute<DBObjTypeAttribute>() is { } attribute)Need(id>=attribute.FirstId&&id<=attribute.LastId,$"Record {id:X8} is outside its valid DAT type range.");
        Need(obj.Unpack(new DatBinReader(bytes)), $"Cannot parse record {id:X8}.");
        Need(!obj.HeaderFlags.HasFlag(DBObjHeaderFlags.HasId)||obj.Id==id,$"Record header ID differs from package ID {id:X8}.");obj.Id=id;
        Need(Engine.Pack(obj).SequenceEqual(bytes),$"Record {id:X8} is not losslessly supported; use a compatible package authoring tool.");return obj;
    }
    private static void ValidateObject(DBObj obj,DBObj original,Func<uint,DBObj?> resolve,bool checkRig=true)
    {
        PaletteEditing.Validate(obj);RigAnimationEditing.Validate(obj);SetupCollisionEditing.Validate(obj,original);ParticleEditing.Validate(obj,original);DatValidation.Validate(obj,original);
        if(obj is GfxObjDegradeInfo degrade)
        {
            foreach(var route in degrade.Degrades)
            {
                Need(route.Id.DataId==0||route.Id.DataId>>24==1,"A nonzero mesh LOD route must reference a GfxObj record.");
                Need(float.IsFinite(route.MinDist)&&float.IsFinite(route.IdealDist)&&float.IsFinite(route.MaxDist),"Mesh LOD distances must be finite.");
            }
        }
        if(checkRig)RigAnimationEditing.ValidateCompatibility(obj,resolve,original,resolve);
        if(obj is ClothingTable clothes)
            foreach(var row in clothes.ClothingBaseEffects)
            {
                Need(row.Value.CloObjectEffects.Select(p=>p.Index).Distinct().Count()==row.Value.CloObjectEffects.Count,"Duplicate clothing body part index.");
                if(row.Key.DataId>>24==2&&resolve(row.Key) is Setup setup)
                    Need(row.Value.CloObjectEffects.All(p=>p.Index<setup.Parts.Count),$"Clothing part index exceeds setup {row.Key.DataId:X8}.");
            }
    }

    /// <summary>All typed DAT links, including packed hook links and indexed-image palette IDs.</summary>
    public static IEnumerable<uint> EnumerateReferences(DBObj obj)
    {
        var refs=new HashSet<uint>();void Add(object value){uint id=ReferenceId(value);if(id!=0)refs.Add(id);}
        var seen=new HashSet<object>(ReferenceEqualityComparer.Instance);
        if(obj is ClothingTable clothes)
        {
            foreach(var row in clothes.ClothingBaseEffects)
            {
                // Native clothing tables can have a ground/self entry keyed by
                // their own 10xxxxxx ID despite the field's Setup generic type.
                if(row.Key.DataId==clothes.Id)refs.Add(row.Key.DataId);
                else {ValidateReferenceType(row.Key);if(row.Key.DataId!=0)refs.Add(row.Key.DataId);}
                Walk(row.Value,Add,seen);
            }
            Walk(clothes.ClothingSubPalEffects,Add,seen);
        }
        else Walk(obj,Add,seen);
        if(obj is RenderSurface image&&image.Format is PixelFormat.PFID_P8 or PixelFormat.PFID_INDEX16&&image.DefaultPaletteId!=0)refs.Add(image.DefaultPaletteId);
        if(obj is GfxObj mesh&&mesh.Flags.HasFlag(GfxObjFlags.HasDIDDegrade)&&mesh.DIDDegrade!=0)refs.Add(mesh.DIDDegrade);
        return refs.Order().ToArray();
    }
    private static uint ReferenceId(object value)=>value switch{QualifiedDataId id=>id.DataId,PackedQualifiedDataId packed=>packed.DataId,_=>0};
    private static void Walk(object? value,Action<object> reference,HashSet<object> seen)
    {
        if(value==null||value is string||value is byte[]||value.GetType().IsPrimitive||value.GetType().IsEnum)return;
        if(value is QualifiedDataId or PackedQualifiedDataId){if(!seen.Add(value))return;ValidateReferenceType(value);reference(value);return;}
        if(!value.GetType().IsValueType&&!seen.Add(value))return;
        if(value is IDictionary dictionary){foreach(DictionaryEntry pair in dictionary){Walk(pair.Key,reference,seen);Walk(pair.Value,reference,seen);}return;}
        if(value is IEnumerable sequence){foreach(var item in sequence)Walk(item,reference,seen);return;}
        foreach(var field in value.GetType().GetFields(BindingFlags.Public|BindingFlags.Instance))Walk(field.GetValue(value),reference,seen);
    }
    private static void ValidateReferenceType(object value)
    {
        uint id=ReferenceId(value);if(id==0)return;Type[] args=value.GetType().GetGenericArguments();
        if(args.Length==1&&args[0].GetCustomAttribute<DBObjTypeAttribute>() is { } attribute)
            Need(id>=attribute.FirstId&&id<=attribute.LastId,$"DAT link {id:X8} has the wrong type for {args[0].Name}.");
    }
    private static void Remap(DBObj obj,IReadOnlyDictionary<uint,uint> map,IReadOnlySet<uint> owned)
    {
        uint M(uint id)=>map.GetValueOrDefault(id,id);
        void Reference(object value){if(value is QualifiedDataId id)id.DataId=M(id.DataId);else if(value is PackedQualifiedDataId packed)packed.DataId=M(packed.DataId);}
        if(obj is ClothingTable clothes)
        {
            var rows=clothes.ClothingBaseEffects.ToArray();clothes.ClothingBaseEffects.Clear();
            foreach(var row in rows)
            {
                var key=(QualifiedDataId<Setup>)M(row.Key);Need(!clothes.ClothingBaseEffects.Keys.Any(k=>k.DataId==key.DataId),"Relocated clothing setup keys conflict.");
                foreach(var part in row.Value.CloObjectEffects)
                {
                    bool replacedMesh=part.ModelId.DataId!=0&&owned.Contains(part.ModelId.DataId);part.ModelId=M(part.ModelId);
                    foreach(var texture in part.CloTextureEffects){if(replacedMesh)texture.OldTexture=M(texture.OldTexture);texture.NewTexture=M(texture.NewTexture);}
                }
                clothes.ClothingBaseEffects.Add(key,row.Value);
            }
            Walk(clothes.ClothingSubPalEffects,Reference,new HashSet<object>(ReferenceEqualityComparer.Instance));
        }
        else Walk(obj,Reference,new HashSet<object>(ReferenceEqualityComparer.Instance));
        if(obj is RenderSurface image&&image.Format is PixelFormat.PFID_P8 or PixelFormat.PFID_INDEX16)image.DefaultPaletteId=M(image.DefaultPaletteId);
        if(obj is GfxObj mesh&&mesh.Flags.HasFlag(GfxObjFlags.HasDIDDegrade))mesh.DIDDegrade=M(mesh.DIDDegrade);
        obj.Id=M(obj.Id);
    }
}
