using DatReaderWriter;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Lib.IO;

namespace ACAssetTool;

public static class PaletteTests
{
    /// <summary>Tests palette editing against actual DAT records without writing source DATs.</summary>
    public static IReadOnlyList<string> Run(DatCollection dats, string folder)
    {
        Directory.CreateDirectory(folder);
        var results = new List<string>();
        var source = dats.Portal.GetAllIdsOfType<Palette>().Select(id => dats.Get<Palette>(id)).First(p => p is { Colors.Count: > 0 })!;
        var original = Engine.Pack(source);
        var palette = new Palette(); palette.Unpack(new DatBinReader(original));
        var record = new AssetRecord(); PaletteEditing.Export(palette, record, folder);
        Assert(record.Palette!.Colors.Count == palette.Colors.Count, "Palette export preserves color count");
        Assert(record.Palette.Colors[0] == PaletteEditing.FormatColor(palette.Colors[0]), "Palette export uses explicit ARGB color order");
        Assert(File.Exists(Path.Combine(folder, record.Palette.PreviewFile!)), "Palette swatch PNG exported");
        record.Palette.Colors[0] = "#7F12A3E5";
        PaletteEditing.Apply(palette, record);
        var readback = new Palette(); readback.Unpack(new DatBinReader(Engine.Pack(palette)));
        Assert(readback.Colors.Count == source.Colors.Count && PaletteEditing.FormatColor(readback.Colors[0]) == "#7F12A3E5", "Edited palette alpha and RGB survive binary serialization");
        Assert(readback.Colors.Skip(1).Select(PaletteEditing.FormatColor).SequenceEqual(source.Colors.Skip(1).Select(PaletteEditing.FormatColor)), "Unedited palette indices stay unchanged");
        var editedBytes = Engine.Pack(palette);
        record.Palette.Colors[0] = "#ZZ123456";
        ExpectInvalid(() => PaletteEditing.Apply(palette, record), "Malformed palette color rejected");
        Assert(editedBytes.SequenceEqual(Engine.Pack(palette)), "Invalid palette edit does not partially mutate record");
        record.Palette.Colors.RemoveAt(0);
        ExpectInvalid(() => PaletteEditing.Apply(palette, record), "Palette resizing rejected to preserve texture indices");

        var sourceSet = dats.Portal.GetAllIdsOfType<PalSet>().Select(id => dats.Get<PalSet>(id)).First(set => set is { Palettes.Count: > 0 })!;
        var set = new PalSet(); set.Unpack(new DatBinReader(Engine.Pack(sourceSet)));
        var setRecord = new AssetRecord(); PaletteEditing.Export(set, setRecord, folder);
        setRecord.PaletteSet!.Palettes[0] = JsonFiles.Hex(source.Id);
        PaletteEditing.Apply(set, setRecord);
        var setReadback = new PalSet(); setReadback.Unpack(new DatBinReader(Engine.Pack(set)));
        Assert(setReadback.Palettes[0].DataId == source.Id && setReadback.Palettes.Count == sourceSet.Palettes.Count, "Palette-set reference edits survive binary serialization");
        setRecord.PaletteSet.Palettes[0] = "0x01000001";
        ExpectInvalid(() => PaletteEditing.Apply(set, setRecord), "Wrong-type palette-set reference rejected");
        Assert(original.SequenceEqual(Engine.Pack(source)), "Read-only source palette remains unchanged");
        return results;

        void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidDataException("Palette test failed: " + message);
            results.Add(message);
        }
        void ExpectInvalid(Action action, string message)
        {
            bool rejected = false;
            try { action(); } catch (InvalidDataException) { rejected = true; }
            Assert(rejected, message);
        }
    }
}
