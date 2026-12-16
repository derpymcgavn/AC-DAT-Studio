using DatReaderWriter.Lib.IO;
using DatReaderWriter.Lib.IO.DatBTree;

namespace ACAssetTool;

/// <summary>
/// Builds a complete retail degree-31 B-tree in fresh blocks. Existing data records
/// retain their offsets and metadata. Publishing the root is the final write.
/// This avoids the dependency's incremental tree/cache insertion path.
/// </summary>
public static class DatIndexWriter
{
    private sealed class Node
    {
        public List<DatBTreeFile> Files { get; }=[];
        public List<Node> Children { get; }=[];
        public int Offset;
    }
    public static void Write(AssetBlockAllocator allocator,IEnumerable<DatBTreeFile> entries)
    {
        var root=new Node();uint? last=null;
        foreach(var entry in entries.OrderBy(e=>e.Id))
        {
            if(last==entry.Id)throw new InvalidDataException($"Duplicate B-tree ID {entry.Id:X8}.");last=entry.Id;
            if(root.Files.Count==61)
            {
                var parent=new Node();parent.Children.Add(root);Split(parent,0);root=parent;
            }
            Insert(root,entry);
        }
        var nodes=new List<Node>();Collect(root,nodes);
        foreach(var node in nodes)node.Offset=allocator.ReserveBlock();
        foreach(var node in nodes)
        {
            if(node.Children.Count!=0&&node.Children.Count!=node.Files.Count+1)throw new InvalidDataException("Invalid B-tree branch count.");
            var buffer=new byte[62*4+4+61*24];var writer=new DatBinWriter(buffer);
            for(int i=0;i<62;i++)writer.WriteInt32(i<node.Children.Count?node.Children[i].Offset:0);
            writer.WriteInt32(node.Files.Count);foreach(var file in node.Files)file.Pack(writer);
            allocator.WriteBlock(buffer,buffer.Length,node.Offset);
        }
        allocator.SetRootBlock(root.Offset);
    }
    private static void Collect(Node n,List<Node> all){all.Add(n);foreach(var c in n.Children)Collect(c,all);}
    private static void Split(Node parent,int index)
    {
        var left=parent.Children[index];var right=new Node();var middle=left.Files[30];
        right.Files.AddRange(left.Files.Skip(31));left.Files.RemoveRange(30,31);
        if(left.Children.Count>0){right.Children.AddRange(left.Children.Skip(31));left.Children.RemoveRange(31,31);}
        parent.Files.Insert(index,middle);parent.Children.Insert(index+1,right);
    }
    private static void Insert(Node node,DatBTreeFile file)
    {
        int i=node.Files.Count;while(i>0&&file.Id<node.Files[i-1].Id)i--;
        if(node.Children.Count==0){node.Files.Insert(i,file);return;}
        if(node.Children[i].Files.Count==61){Split(node,i);if(file.Id>node.Files[i].Id)i++;}
        Insert(node.Children[i],file);
    }
}
