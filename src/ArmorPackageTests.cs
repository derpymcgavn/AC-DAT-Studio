using System.IO.Compression;
using System.Text;

namespace ACAssetTool;

public static class ArmorPackageTests
{
    public static IReadOnlyList<string> Run(string folder)
    {
        folder=Path.GetFullPath(folder);
        if(Directory.Exists(folder))throw new IOException("Choose a fresh armor-package test folder.");Directory.CreateDirectory(folder);
        var checks=new List<string>();
        void Need(bool ok,string name){if(!ok)throw new InvalidDataException(name);checks.Add(name);}
        string Zip(string name,params (string Name,string Text,int Attr)[] entries)
        {
            string path=Path.Combine(folder,name+".zip");
            using(var zip=ZipFile.Open(path,ZipArchiveMode.Create))foreach(var entry in entries){var e=zip.CreateEntry(entry.Name);if(entry.Attr!=0)e.ExternalAttributes=entry.Attr;using var writer=new StreamWriter(e.Open(),new UTF8Encoding(false));writer.Write(entry.Text);}
            return path;
        }
        void Reject(string name,params (string Name,string Text,int Attr)[] entries)
        {
            string path=Zip(name,entries),scratch=Path.Combine(folder,name+"-scratch");bool refused=false;
            try{ArmorImportPackage.Open(path,scratch);}catch(InvalidDataException){refused=true;}
            Need(refused,name+" rejected");Need(!Directory.Exists(scratch),name+" rejected before extraction");
        }
        const string model="v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n";
        string direct=Path.Combine(folder,"original.obj");File.WriteAllText(direct,model);string originalHash=Engine.Hash(direct);
        var obj=ArmorImportPackage.Open(direct,Path.Combine(folder,"unused"));Need(obj.ObjFile==direct&&obj.ExtractedFolder==null&&!Directory.Exists(Path.Combine(folder,"unused")),"Direct OBJ remains in place");
        string valid=Zip("valid",("nested/armor.obj",model,0),("nested/material.mtl","newmtl metal\n",0),("notes.ps1","throw 'never extract me'",0));string validHash=Engine.Hash(valid);
        var unpacked=ArmorImportPackage.Open(valid,Path.Combine(folder,"imports"));
        Need(File.ReadAllText(unpacked.ObjFile)==model,"Nested OBJ bytes retained");
        Need(unpacked.ExtractedFolder!=null&&File.Exists(Path.Combine(unpacked.ExtractedFolder,"nested/material.mtl")),"Related material path retained");
        Need(!File.Exists(Path.Combine(unpacked.ExtractedFolder!,"notes.ps1")),"Executable content excluded");
        Need(File.Exists(Path.Combine(unpacked.ExtractedFolder!,"import-receipt.json")),"Extraction records provenance");
        Need(Engine.Hash(valid)==validHash&&Engine.Hash(direct)==originalHash,"Original model and ZIP unchanged");
        var again=ArmorImportPackage.Open(valid,Path.Combine(folder,"imports"));Need(again.ExtractedFolder!=unpacked.ExtractedFolder,"Repeated imports use fresh folders");
        Reject("parent-traversal",("armor.obj",model,0),("../escape.png","bad",0));
        Reject("windows-traversal",("armor.obj",model,0),("..\\escape.png","bad",0));
        Reject("absolute-path",("armor.obj",model,0),("C:/escape.png","bad",0));
        Reject("unix-root",("armor.obj",model,0),("/escape.png","bad",0));
        Reject("alternate-stream",("armor.obj",model,0),("image.png:payload","bad",0));
        Reject("trailing-dot",("armor.obj",model,0),("nested./image.png","bad",0));
        Reject("case-collision",("armor.obj",model,0),("ARMOR.OBJ",model,0));
        Reject("multiple-objects",("one.obj",model,0),("two.obj",model,0));
        Reject("no-object",("readme.txt","No model",0));
        Reject("unix-link",("armor.obj",model,0),("image.png","elsewhere",unchecked((int)0xA1FF0000)));
        Reject("reparse-link",("armor.obj",model,0),("image.png","elsewhere",0x400));
        JsonFiles.Write(Path.Combine(folder,"package-tests.json"),new{Passed=true,Count=checks.Count,Checks=checks,ToolAssemblySHA256=Engine.Hash(typeof(ArmorImportPackage).Assembly.Location)});return checks;
    }
}
