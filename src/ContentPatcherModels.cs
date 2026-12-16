namespace ACAssetTool;

public sealed class ContentCatalog
{
    public int SchemaVersion { get; set; } = 2;
    public string Title { get; set; } = "Dereth Content Library";
    public List<ContentCatalogItem> Items { get; set; } = [];
}
public sealed class ContentCatalogItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public string Description { get; set; } = "";
    public string PreviewImage { get; set; } = "";
    public string Package { get; set; } = "";
    public List<string> Tags { get; set; } = [];
    public List<string> RuntimeRequirements { get; set; } = [];
}
public sealed class ContentPackage
{
    public int SchemaVersion { get; set; } = 2;
    public string Id { get; set; } = "";
    public List<string> Roots { get; set; } = [];
    public List<ContentPackageRecord> Records { get; set; } = [];
    public List<ContentExternalReference> ExternalReferences { get; set; } = [];
    public string? ServerTemplate { get; set; }
    public string? ServerTemplateSha256 { get; set; }
    public string ServerTemplateMode { get; set; } = "insert";
    public string? ExpectedServerTemplate { get; set; }
    public string? ExpectedServerTemplateSha256 { get; set; }
    public string Notes { get; set; } = "";
    public List<string> RuntimeRequirements { get; set; } = [];
    public List<ContentCompanionFile> CompanionFiles { get; set; } = [];
}
public sealed class ContentPackageRecord
{
    public string Id { get; set; } = "";
    public string Database { get; set; } = "client_portal.dat";
    public string File { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string Mode { get; set; } = "add";
    public string? ExpectedOriginalSha256 { get; set; }
    public List<uint> MergeKeys { get; set; } = [];
}
public sealed class ContentCompanionFile
{
    public string File { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string OutputPath { get; set; } = "";
    public string Format { get; set; } = "text";
    public List<string> RemapPaths { get; set; } = [];
}
public sealed class ContentExternalReference
{
    public string Id { get; set; } = "";
    public string Database { get; set; } = "client_portal.dat";
    public string Sha256 { get; set; } = "";
}
public sealed class ContentPatchEntry
{
    public string PackageId { get; set; } = "";
    public string Database { get; set; } = "";
    public string SourceId { get; set; } = "";
    public string TargetId { get; set; } = "";
    public string Action { get; set; } = "";
    public int Bytes { get; set; }
}
public sealed class ContentPatchPlan
{
    public string SourceFolder { get; set; } = "";
    public string CatalogPath { get; set; } = "";
    public List<string> SelectedItems { get; set; } = [];
    public Dictionary<string, string> SourceHashes { get; set; } = [];
    public Dictionary<string, string> PackageFingerprints { get; set; } = [];
    public List<ContentPatchEntry> Entries { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
    public string Summary { get; set; } = "";
}
public sealed class ContentPatchResult
{
    public string OutputFolder { get; set; } = "";
    public int AddedRecords { get; set; }
    public int ReplacedRecords { get; set; }
    public string ReportPath { get; set; } = "";
    public bool Passed { get; set; }
}
