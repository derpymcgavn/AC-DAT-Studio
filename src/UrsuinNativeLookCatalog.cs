namespace ACAssetTool;

/// <summary>
/// Actual retail Ursuin color recipes from public world templates. Body scale and
/// geometry substitutions are deliberately not part of an appearance-only look.
/// Swatches sample four interior UV points of native torso polygon16, with the
/// actual palette-set/shade selection applied to image06004DFF.
/// </summary>
internal static class UrsuinNativeLookCatalog
{
    internal static NativeMountLookDocument Read()=>new()
    {
        Version=1,
        SourceHashes=new()
        {
            ["public-world/ACE-World-Database-v0.9.296.sql"]="7F58832A326526F72321D3CE0DDF463FE80CEF2B12A08090DBDD03964BA021B4",
            ["native-ursuin/10000248"]="D0722844C2D09F9FC0A4A26D677AC39AA6D5984213117F195DF9641F8954F0ED",
            ["native-ursuin/10000499"]="E85D74A14586B41200891F29A51D3F6C7C12665564C0ED6D3B145CC371F8EE5F",
            ["native-ursuin/04000FF0"]="061EB51FCEEEB17D5E6A212FADAA30CD15B4646A18970567607DA99D7C97CDFF",
            ["native-ursuin/050019CE"]="BF9607548D45C2620B616D03DF9504C2CD99A7C89945716270FF484F104AABC1"
        },
        Native=[Recipe("native","Field Ursuin","9c733a",0,0,7990,0)],
        Looks=
        [
            Recipe("polar","Polar","6e6276",0x10000248,51,29346),
            Recipe("raging","Raging","53351b",0x10000499,17,27716),
            Recipe("tiofor","Tiofor","502b28",0x10000248,4,7991),
            Recipe("esper","Esper","51516d",0x10000248,53,7992),
            Recipe("linvak","Linvak","6e6276",0x10000248,51,7993),
            Recipe("dire","Dire","b85728",0x10000248,62,7994),
            Recipe("dread","Dread","7d6441",0x10000248,46,12038),
            Recipe("dreadful","Dreadful","2a2b2d",0x10000499,4,23568),
            Recipe("ferocious","Ferocious","9c1515",0x10000499,14,27715),
            Recipe("slicer","Slicer","7e3934",0x10000499,39,27717),
            Recipe("woodland","Woodland","9e6e2a",0x10000499,8,27718)
        ]
    };
    private static NativeMountLook Recipe(string key,string name,string hex,uint clothing,uint template,int source,uint palette=0x04000FF0)
        =>new(){BaseProfileKey="ursuin",Key=key,Name=name,Hex=hex,ClothingId=clothing,PaletteTemplate=template,PaletteId=palette,Shade=.5f,SourceWcid=source,IsTint=false,RetainTextureMaps=false};
}
