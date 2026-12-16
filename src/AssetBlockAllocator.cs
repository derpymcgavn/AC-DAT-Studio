using System.Buffers.Binary;
using DatReaderWriter.Lib.IO.BlockAllocators;

namespace ACAssetTool;

/// <summary>
/// Append-only allocation avoids depending on the layout of retail free lists.
/// Existing record blocks and free-list metadata are preserved. Expansion occurs
/// in 256-block chunks; unused trailing blocks are harmless reserved padding.
/// </summary>
public sealed class AssetBlockAllocator : MemoryMappedBlockAllocator
{
    private int nextAppend;
    public AssetBlockAllocator(DatDatabaseOptions options):base(options)
    {
        var size=new FileInfo(options.FilePath).Length;
        if(size!=Header.FileSize||size%Header.BlockSize!=0)throw new InvalidDataException("DAT header size does not match its aligned file size.");
        nextAppend=Header.FileSize;
    }
    public override int ReserveBlock()
    {
        if((long)nextAppend+Header.BlockSize>Header.FileSize)
        {
            Expand(checked(Header.FileSize+Header.BlockSize*256));WriteHeader();
        }
        int offset=nextAppend;nextAppend=checked(nextAppend+Header.BlockSize);
        WriteBytes(new byte[4],offset,4);return offset;
    }
    public override int WriteBlock(byte[] buffer,int numBytes,int startingBlock=0)
    {
        if(numBytes<0||numBytes>buffer.Length)throw new ArgumentOutOfRangeException(nameof(numBytes));
        int first=startingBlock>0?startingBlock:ReserveBlock();int current=first;int consumed=0;
        var block=new byte[Header.BlockSize];
        while(consumed<numBytes)
        {
            int count=Math.Min(Header.BlockSize-4,numBytes-consumed);
            int next=0;
            if(consumed+count<numBytes)
            {
                var pointer=new byte[4];ReadBytes(pointer,0,current,4);next=BinaryPrimitives.ReadInt32LittleEndian(pointer);
                if(next<=0)next=ReserveBlock();
            }
            Array.Clear(block);BinaryPrimitives.WriteInt32LittleEndian(block,next);
            Array.Copy(buffer,consumed,block,4,count);WriteBytes(block,current,count+4);
            consumed+=count;current=next;
        }
        return first;
    }
    public override ValueTask<int> WriteBlockAsync(byte[] buffer,int numBytes,int startingBlock=0,CancellationToken ct=default)
    {ct.ThrowIfCancellationRequested();return ValueTask.FromResult(WriteBlock(buffer,numBytes,startingBlock));}
}
