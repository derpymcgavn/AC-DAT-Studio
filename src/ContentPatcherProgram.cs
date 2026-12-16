namespace ACAssetTool;

/// <summary>Portable patcher entry point; the Studio entry point remains available.</summary>
public static class ContentPatcherProgram
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "studio") return Program.Main(args[1..]);
        // Explicit subcommands share the Studio CLI; a normal double-click opens the gallery.
        if (args.Length > 0 && args[0] is "content-plan" or "content-build" or "content-test" or "content-ui-test" or "content-support-test" or "content-package" or "render-content-patcher" or "help" or "--help")
            return Program.Main(args);
        return Program.Main(["content-patcher", .. args]);
    }
}
