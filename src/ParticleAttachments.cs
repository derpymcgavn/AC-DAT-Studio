using System.Numerics;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Types;
using Animation = DatReaderWriter.DBObjs.Animation;

namespace ACAssetTool;

public sealed partial class AssetRecord
{
    public SetupParticleBinding? SetupParticles { get; set; }
    public GuidedParticleScriptEdit? GuidedParticleScript { get; set; }
}
public sealed class SetupParticleBinding
{
    public string ScriptId { get; set; } = "";
    public string OriginalScriptId { get; set; } = "0x00000000";
}
public sealed class GuidedParticleScriptEdit
{
    public uint OwnerSetupId { get; set; }
    public bool ClearTemplate { get; set; }
    public List<GuidedParticleAttachment> Attachments { get; set; } = [];
}
public sealed class ParticleAttachmentOptions
{
    public string? AttachmentId { get; set; }
    public int PartIndex { get; set; }
    public uint EmitterId { get; set; }
    public double Delay { get; set; }
    public float[] Position { get; set; } = [0,0,0];
    public float[] RotationDegrees { get; set; } = [0,0,0];
}
public sealed class GuidedParticleAttachment
{
    public string Id { get; set; } = "";
    public uint SetupId { get; set; }
    public int PartIndex { get; set; }
    public uint EmitterId { get; set; }
    public uint EmitterRecordId { get; set; }
    public double Delay { get; set; }
    public float[] Position { get; set; } = [0,0,0];
    public float[] RotationDegrees { get; set; } = [0,0,0];
}
public sealed class ParticleAttachmentPreview
{
    public string Summary { get; init; } = "";
    public List<string> Warnings { get; init; } = [];
}

public static class ParticleAttachments
{
    public static IReadOnlyList<GuidedParticleAttachment> GetAttachments(string source,string folder,uint setupId)=>GuidedAssets.GetParticlesCore(source,folder,setupId);
    public static ParticleAttachmentPreview Preview(string source,string folder,uint setupId,ParticleAttachmentOptions options)=>GuidedAssets.PreviewParticleCore(source,folder,setupId,options);
    public static GuidedChangeResult Attach(string source,string folder,uint setupId,ParticleAttachmentOptions options)=>GuidedAssets.AttachParticleCore(source,folder,setupId,options);
    public static GuidedChangeResult Remove(string source,string folder,uint setupId,string attachmentId)=>GuidedAssets.RemoveParticleCore(source,folder,setupId,attachmentId);

    public static Frame Offset(float[] position,float[] degrees)
    {
        Vector3 V(float[] values)
        {
            if(values==null||values.Length!=3||values.Any(v=>!float.IsFinite(v)||Math.Abs(v)>1000000))throw new InvalidDataException("Attachment coordinates must have three finite XYZ values within ±1,000,000.");
            return new(values[0],values[1],values[2]);
        }
        var p=V(position);var r=V(degrees)*(MathF.PI/180);
        var rotation=Matrix4x4.CreateRotationX(r.X)*Matrix4x4.CreateRotationY(r.Y)*Matrix4x4.CreateRotationZ(r.Z);
        return new Frame {Origin=p,Orientation=Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(rotation))};
    }
    internal static void ValidateOptions(ParticleAttachmentOptions options,int partCount)
    {
        if(options.PartIndex< -1||options.PartIndex>=partCount)throw new InvalidDataException($"Choose the whole object (-1) or a setup part from 0 to {partCount-1}.");
        if(options.EmitterId>>24!=0x32)throw new InvalidDataException("Choose a particle emitter (32xxxxxx).");
        if(!double.IsFinite(options.Delay)||options.Delay<0||options.Delay>86400)throw new InvalidDataException("Particle start delay must be between 0 and 86,400 seconds.");
        Offset(options.Position,options.RotationDegrees);
    }
    internal static void ApplyScript(DBObj obj,AssetRecord record)
    {
        if(obj is not PhysicsScript script||record.GuidedParticleScript is not { } edit)return;
        if(edit.ClearTemplate)script.ScriptData=[];
        if(edit.Attachments.Count==0)return;
        double previous=-1;
        var baseHandles=new HashSet<uint>();
        foreach(var data in script.ScriptData)
        {
            if(!double.IsFinite(data.StartTime)||data.StartTime<previous)throw new InvalidDataException("The base physics script has unsorted/invalid event times. Resolve them before adding guided effects.");
            if(data.Hook.GetType().GetField("EmitterId")?.GetValue(data.Hook) is uint handle)baseHandles.Add(handle);
            previous=data.StartTime;
        }
        var ids=new HashSet<string>();var handles=new HashSet<uint>();
        foreach(var attachment in edit.Attachments)
        {
            if(!ids.Add(attachment.Id)||string.IsNullOrEmpty(attachment.Id)||!handles.Add(attachment.EmitterId)||attachment.EmitterId==0)throw new InvalidDataException("Guided effects need unique attachment IDs and nonzero runtime handles.");
            if(baseHandles.Contains(attachment.EmitterId))throw new InvalidDataException("A guided particle handle collides with an existing base-script hook.");
            ValidateOptions(new() {PartIndex=attachment.PartIndex,EmitterId=attachment.EmitterRecordId,Delay=attachment.Delay,Position=attachment.Position,RotationDegrees=attachment.RotationDegrees},int.MaxValue);
            script.ScriptData.Add(new PhysicsScriptData {StartTime=attachment.Delay,Hook=new CreateParticleHook {EmitterInfoId=attachment.EmitterRecordId,PartIndex=unchecked((uint)attachment.PartIndex),EmitterId=attachment.EmitterId,Offset=Offset(attachment.Position,attachment.RotationDegrees),Direction=AnimationHookDir.Forward}});
        }
        // Stable insertion keeps the relative order of existing hooks, including equal-time hooks.
        script.ScriptData=script.ScriptData.OrderBy(d=>d.StartTime).ToList();
    }
    internal static void ValidateProject(AssetProject project,IReadOnlyDictionary<uint,DBObj> objects)
    {
        foreach(var scriptRecord in project.Records.Where(r=>r.GuidedParticleScript?.Attachments.Count>0))
        {
            var owner=project.Records.SingleOrDefault(r=>JsonFiles.Id(r.Id)==scriptRecord.GuidedParticleScript!.OwnerSetupId);
            if(owner?.SetupParticles?.ScriptId!=scriptRecord.Id)throw new InvalidDataException("A managed particle script has active attachments without its matching setup binding.");
        }
        foreach(var setupRecord in project.Records.Where(r=>r.SetupParticles!=null))
        {
            var binding=setupRecord.SetupParticles!;uint setupId=JsonFiles.Id(setupRecord.Id),scriptId=JsonFiles.Id(binding.ScriptId);
            if(!objects.TryGetValue(setupId,out var obj)||obj is not Setup setup||setup.DefaultScript.DataId!=scriptId)throw new InvalidDataException("A guided particle setup's default-script link changed. Restore its saved link before building.");
            var scriptRecord=project.Records.SingleOrDefault(r=>JsonFiles.Id(r.Id)==scriptId);
            var edit=scriptRecord?.GuidedParticleScript;
            if(edit==null||edit.OwnerSetupId!=setupId||objects.GetValueOrDefault(scriptId) is not PhysicsScript)throw new InvalidDataException("A guided particle script is missing or belongs to a different setup.");
            foreach(var attachment in edit.Attachments)
            {
                if(attachment.SetupId!=setupId)throw new InvalidDataException("A guided effect belongs to a different setup.");
                ValidateOptions(new() {PartIndex=attachment.PartIndex,EmitterId=attachment.EmitterRecordId,Delay=attachment.Delay,Position=attachment.Position,RotationDegrees=attachment.RotationDegrees},setup.Parts.Count);
                if(objects.GetValueOrDefault(attachment.EmitterRecordId) is not ParticleEmitter)throw new InvalidDataException("A guided effect's private emitter is missing from the project.");
            }
        }
    }
}

public static partial class GuidedAssets
{
    private static AssetRecord ParticleSetup(Context context,uint id)
    {
        var record=context.Require(id,nameof(Setup));
        if(record.Setup==null||record.Rig==null)throw new InvalidDataException("Export this setup and its related assets as a project first.");
        return record;
    }
    private static AssetRecord? BoundParticleScript(Context context,AssetRecord setup)
    {
        if(setup.SetupParticles is not { } binding)return null;
        if(setup.Rig!.DefaultScript!=binding.ScriptId)throw new InvalidDataException("This setup's default-script link changed outside the guide. Restore the saved link before editing its managed effects.");
        var script=context.Require(JsonFiles.Id(binding.ScriptId),nameof(PhysicsScript));
        if(script.GuidedParticleScript?.OwnerSetupId!=JsonFiles.Id(setup.Id))throw new InvalidDataException("The managed script belongs to a different setup.");
        return script;
    }
    internal static IReadOnlyList<GuidedParticleAttachment> GetParticlesCore(string source,string folder,uint setupId)
    {
        using var context=new Context(source,folder);var setup=ParticleSetup(context,setupId);
        return BoundParticleScript(context,setup)?.GuidedParticleScript!.Attachments.ToArray()??[];
    }
    private static readonly List<string> ParticleAttachmentWarnings=[
        "This runs through the setup's default physics script when that script is activated. It does not add attack, hit, equip, or animation-frame triggers.",
        "For server-spawned objects, ACE must send the appropriate HasDefaultScript physics state. A DAT change alone may not activate the effect; verify the spawn path in your client/server.",
        "Existing base script hooks and script-table routing are retained. Delay starts from script activation; effect duration and parent-local motion come from the chosen emitter.",
        "The anchor marker is schematic. Combined preview plays approximate particles on stored setup animation; exact client effects still need an original-client test."
    ];
    internal static ParticleAttachmentPreview PreviewParticleCore(string source,string folder,uint setupId,ParticleAttachmentOptions options)
    {
        using var context=new Context(source,folder);var setup=ParticleSetup(context,setupId);
        ParticleAttachments.ValidateOptions(options,setup.Setup!.Parts.Count);
        var bound=BoundParticleScript(context,setup);
        if(options.AttachmentId!=null&&bound?.GuidedParticleScript!.Attachments.All(a=>a.Id!=options.AttachmentId)!=false)throw new InvalidDataException("Choose one of this guide's existing attachments to update.");
        var emitter=context.Ensure(options.EmitterId);if(context.Read(emitter) is not ParticleEmitter)throw new InvalidDataException("The selected record is not a particle emitter.");
        if(setup.Rig!.DefaultScript!="0x00000000")
        {
            var script=context.Ensure(JsonFiles.Id(setup.Rig.DefaultScript));context.Read(script);
        }
        return new ParticleAttachmentPreview {Summary=$"{(options.AttachmentId==null?"Add":"Update")} emitter {options.EmitterId:X8} on setup {setupId:X8}, {(options.PartIndex<0?"whole-object origin":$"part {options.PartIndex}")}, after {options.Delay:0.###} seconds. Position XYZ: {string.Join(", ",options.Position)}. The emitter is private to this attachment.",Warnings=ParticleAttachmentWarnings.ToList()};
    }
    private static void EnsureParticleGraph(Context context,uint root)
    {
        var visited=new HashSet<uint>();var pending=new Queue<uint>();pending.Enqueue(root);
        while(pending.TryDequeue(out var id))
        {
            if(id==0||!visited.Add(id))continue;
            var record=context.Ensure(id);var obj=context.Read(record);
            if(obj is ParticleEmitter&&record.Particle==null)ParticleEditing.Export(obj,record);
            if(obj is RenderSurface image&&record.Texture==null)
            {
                try{record.Texture=context.RelativeFile($"{id:X8}-fx-source.png");Textures.Export(image,context.Reader.Dats,Engine.SafePath(context.Folder,record.Texture));record.TextureHash=Engine.Hash(Engine.SafePath(context.Folder,record.Texture));}
                catch{record.Texture=null;record.TextureHash=null;}
            }
            foreach(var dependency in Engine.OwnedDependencies(obj))pending.Enqueue(dependency);
        }
    }
    private static uint NextParticleHandle(Context context)
    {
        var used=new HashSet<uint>();var called=new Queue<uint>();var visited=new HashSet<uint>();
        void Hooks(IEnumerable<AnimationHook> hooks)
        {
            foreach(var hook in hooks)
            {
                if(hook.GetType().GetField("EmitterId")?.GetValue(hook) is uint id)used.Add(id);
                if(hook is CallPESHook call&&call.PES>>24==0x33)called.Enqueue(call.PES);
            }
        }
        foreach(var record in context.Project.Records.Where(r=>r.Kind is nameof(PhysicsScript) or nameof(Animation)).ToArray())
        {
            var obj=context.Read(record);
            IEnumerable<AnimationHook> hooks=obj is PhysicsScript s?s.ScriptData.Select(d=>d.Hook):obj is Animation a?a.PartFrames.SelectMany(f=>f.Hooks):[];
            Hooks(hooks);
        }
        // Called original scripts retain their IDs/loop behavior, but their runtime handles also matter.
        while(called.TryDequeue(out var scriptId))
        {
            if(!visited.Add(scriptId))continue;
            var record=context.Project.Records.SingleOrDefault(r=>JsonFiles.Id(r.Id)==scriptId);
            var script=(record!=null?context.Read(record):context.Reader.Read(scriptId)) as PhysicsScript??throw new InvalidDataException($"Called physics script {scriptId:X8} could not be inspected for emitter-handle conflicts.");
            Hooks(script.ScriptData.Select(d=>d.Hook));
        }
        // Zero-ID retail hooks allocate upwards from zero. Keep guided handles far from that counter,
        // within positive signed-32-bit values, and still reserve every known explicit handle.
        uint value=0x70000000;while(used.Contains(value)&&value<0x7FFFFFFF)value++;
        if(value==0x7FFFFFFF)throw new InvalidDataException("No free guided runtime emitter handle is available.");return value;
    }
    internal static GuidedChangeResult AttachParticleCore(string source,string folder,uint setupId,ParticleAttachmentOptions options)
    {
        PreviewParticleCore(source,folder,setupId,options);
        using var context=new Context(source,folder);var setup=ParticleSetup(context,setupId);
        ParticleAttachments.ValidateOptions(options,setup.Setup!.Parts.Count);
        var script=BoundParticleScript(context,setup);
        if(script==null)
        {
            uint old=JsonFiles.Id(setup.Rig!.DefaultScript);bool empty=old==0;
            uint templateId=empty?context.Reader.Dats.Portal.GetAllIdsOfType<PhysicsScript>().First():old;
            var template=context.Ensure(templateId);
            if(template.GuidedParticleScript!=null)throw new InvalidDataException("The setup links another guide's managed script. Use its original base script before creating a separate attachment list.");
            script=context.Duplicate(template);script.GuidedParticleScript=new() {OwnerSetupId=setupId,ClearTemplate=empty};
            if(empty)script.ParticleScript=null;
            setup.SetupParticles=new() {ScriptId=script.Id,OriginalScriptId=JsonFiles.Hex(old)};setup.Rig.DefaultScript=script.Id;
        }
        var attachments=script.GuidedParticleScript!.Attachments;
        var existing=options.AttachmentId==null?null:attachments.SingleOrDefault(a=>a.Id==options.AttachmentId)??throw new InvalidDataException("The attachment to update no longer exists.");
        EnsureParticleGraph(context,options.EmitterId);
        uint emitter=existing?.EmitterRecordId??0;
        bool sameEmitter=emitter==options.EmitterId;
        if(existing!=null&&!sameEmitter)
        {
            var privateRecord=context.Require(emitter,nameof(ParticleEmitter));
            sameEmitter=JsonFiles.Id(privateRecord.SourceId??privateRecord.Id)==options.EmitterId;
        }
        if(!sameEmitter)
        {
            context.BeginIsolationScope();var isolated=context.Duplicate(context.Require(options.EmitterId,nameof(ParticleEmitter)));emitter=JsonFiles.Id(isolated.Id);
        }
        var attachment=new GuidedParticleAttachment {Id=existing?.Id??Guid.NewGuid().ToString("N"),SetupId=setupId,PartIndex=options.PartIndex,EmitterId=existing?.EmitterId??NextParticleHandle(context),EmitterRecordId=emitter,Delay=options.Delay,Position=(float[])options.Position.Clone(),RotationDegrees=(float[])options.RotationDegrees.Clone()};
        if(existing!=null)attachments[attachments.IndexOf(existing)]=attachment;else attachments.Add(attachment);
        context.Read(script); // Validate reconstructed events before committing any project changes.
        context.Commit($"Attached emitter {emitter:X8} to setup {setupId:X8}, part {options.PartIndex}, through private default script {script.Id}.");
        return new GuidedChangeResult {Message=$"Particle attachment {(existing==null?"added":"updated")}. Setup {setupId:X8} now links its private default physics script {script.Id}; existing hooks and script-table routing are retained.",ChangedRecords=context.AddedIds,Warnings=ParticleAttachmentWarnings.ToList(),ReplacedUses=1};
    }
    internal static GuidedChangeResult RemoveParticleCore(string source,string folder,uint setupId,string attachmentId)
    {
        using var context=new Context(source,folder);var setup=ParticleSetup(context,setupId);
        var script=BoundParticleScript(context,setup)??throw new InvalidDataException("This setup has no attachments owned by this guide.");
        var list=script.GuidedParticleScript!.Attachments;var attachment=list.SingleOrDefault(a=>a.Id==attachmentId)??throw new InvalidDataException("Choose an attachment created by this guide.");
        list.Remove(attachment);
        if(list.Count==0){setup.Rig!.DefaultScript=setup.SetupParticles!.OriginalScriptId;setup.SetupParticles=null;}
        context.Commit($"Removed guided particle attachment {attachmentId} from setup {setupId:X8}.");
        return new GuidedChangeResult {Message=list.Count==0?"Attachment removed; the setup's original default-script link was restored.":"Attachment removed; the setup's other managed effects remain attached.",ReplacedUses=1};
    }
}
