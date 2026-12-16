using DatReaderWriter;
using DatReaderWriter.DBObjs;
using BCnEncoder.Decoder;
using BCnEncoder.Shared;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PF = DatReaderWriter.Enums.PixelFormat;

namespace ACAssetTool;

public sealed record PixelImage(int Width,int Height,byte[] Bgra)
{
    public static PixelImage LoadPng(string path)
    {
        using var stream=File.OpenRead(path);
        return FromBitmap(new PngBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0]);
    }
    public static PixelImage FromBitmap(BitmapSource bitmap)
    {
        if(bitmap.PixelWidth<1||bitmap.PixelHeight<1||bitmap.PixelWidth>4096||bitmap.PixelHeight>4096)throw new InvalidDataException("Image dimensions must be between 1 and 4096 pixels.");
        var converted=new FormatConvertedBitmap(bitmap,PixelFormats.Bgra32,null,0);
        var bytes=new byte[checked(bitmap.PixelWidth*bitmap.PixelHeight*4)];converted.CopyPixels(bytes,bitmap.PixelWidth*4,0);
        return new(bitmap.PixelWidth,bitmap.PixelHeight,bytes);
    }
    public void SavePng(string path)
    {
        var bitmap=BitmapSource.Create(Width,Height,96,96,PixelFormats.Bgra32,null,Bgra,Width*4);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream=File.Create(path);encoder.Save(stream);
    }
}

public static class Textures
{
    public static void Export(RenderSurface surface,DatCollection dats,string path,uint paletteOverride=0,Palette? resolvedPalette=null)
    {
        if(surface.Format==PF.PFID_CUSTOM_RAW_JPEG)
        {
            using var stream=new MemoryStream(surface.SourceData);
            var jpeg=new JpegBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
            PixelImage.FromBitmap(jpeg.Frames[0]).SavePng(path);return;
        }
        Decode(surface,dats,paletteOverride,resolvedPalette).SavePng(path);
    }
    private static PixelImage Decode(RenderSurface surface,DatCollection dats,uint paletteOverride,Palette? resolvedPalette)
    {
        if(surface.Width<1||surface.Height<1||surface.Width>4096||surface.Height>4096)throw new InvalidDataException("Texture dimensions exceed the preview limit.");
        var output=new byte[checked(surface.Width*surface.Height*4)];var data=surface.SourceData;
        if(surface.Format is PF.PFID_DXT1 or PF.PFID_DXT3 or PF.PFID_DXT5)
        {
            var format=surface.Format==PF.PFID_DXT1?CompressionFormat.Bc1:surface.Format==PF.PFID_DXT3?CompressionFormat.Bc2:CompressionFormat.Bc3;
            var decoded=new BcDecoder().DecodeRaw(data,surface.Width,surface.Height,format);
            for(int i=0;i<decoded.Length;i++) {output[i*4]=decoded[i].b;output[i*4+1]=decoded[i].g;output[i*4+2]=decoded[i].r;output[i*4+3]=decoded[i].a;}
            return new(surface.Width,surface.Height,output);
        }
        var paletteId=paletteOverride==0?surface.DefaultPaletteId:paletteOverride;
        var palette=surface.Format is PF.PFID_P8 or PF.PFID_INDEX16 ? resolvedPalette??dats.Get<Palette>(paletteId)??throw new InvalidDataException($"Missing palette {paletteId:X8}") : null;
        for(int i=0;i<surface.Width*surface.Height;i++)
        {
            byte r,g,b,a=255;
            switch(surface.Format)
            {
                case PF.PFID_P8:case PF.PFID_INDEX16:
                    var c=palette!.Colors[surface.Format==PF.PFID_P8?data[i]:BitConverter.ToUInt16(data,i*2)];r=c.Red;g=c.Green;b=c.Blue;a=c.Alpha;break;
                case PF.PFID_R8G8B8:case PF.PFID_CUSTOM_B8G8R8:r=data[i*3+2];g=data[i*3+1];b=data[i*3];break;
                case PF.PFID_CUSTOM_LSCAPE_R8G8B8:r=data[i*3];g=data[i*3+1];b=data[i*3+2];break;
                case PF.PFID_A8R8G8B8:case PF.PFID_X8R8G8B8:
                    r=data[i*4+2];g=data[i*4+1];b=data[i*4];if(surface.Format==PF.PFID_A8R8G8B8)a=data[i*4+3];break;
                case PF.PFID_A8:case PF.PFID_L8:case PF.PFID_CUSTOM_LSCAPE_ALPHA:r=g=b=data[i];break;
                case PF.PFID_R5G6B5:
                    var v=BitConverter.ToUInt16(data,i*2);r=(byte)(((v>>11)&31)*255/31);g=(byte)(((v>>5)&63)*255/63);b=(byte)((v&31)*255/31);break;
                case PF.PFID_A4R4G4B4:
                    var p=BitConverter.ToUInt16(data,i*2);r=(byte)(((p>>8)&15)*17);g=(byte)(((p>>4)&15)*17);b=(byte)((p&15)*17);a=(byte)(((p>>12)&15)*17);break;
                default:throw new NotSupportedException($"PNG export is not implemented for {surface.Format}; its binary record is still preserved.");
            }
            output[i*4]=b;output[i*4+1]=g;output[i*4+2]=r;output[i*4+3]=a;
        }
        return new(surface.Width,surface.Height,output);
    }
    public static void Import(RenderSurface surface,string path)
    {
        var image=PixelImage.LoadPng(path);
        if(image.Width>2048||image.Height>2048||(image.Width&(image.Width-1))!=0||(image.Height&(image.Height-1))!=0)
            throw new InvalidDataException("Use power-of-two texture dimensions up to 2048 pixels for the original client.");
        surface.Format=PF.PFID_A8R8G8B8;surface.Width=image.Width;surface.Height=image.Height;surface.SourceData=image.Bgra;
    }
    public static void ImportIndexed(RenderSurface surface,string path,Palette palette)
    {
        var image=PixelImage.LoadPng(path);
        if(image.Width!=surface.Width||image.Height!=surface.Height)throw new InvalidDataException("Indexed clothing textures must retain their original dimensions.");
        int stride=surface.Format==PF.PFID_P8?1:2;int max=Math.Min(palette.Colors.Count,stride==1?256:65536);
        if(max==0)throw new InvalidDataException("Texture palette is empty.");
        var bytes=new byte[image.Width*image.Height*stride];var cache=new Dictionary<uint,int>();
        for(int i=0;i<image.Width*image.Height;i++)
        {
            byte b=image.Bgra[i*4],g=image.Bgra[i*4+1],r=image.Bgra[i*4+2],a=image.Bgra[i*4+3];uint key=(uint)(b|(g<<8)|(r<<16)|(a<<24));
            if(!cache.TryGetValue(key,out int best))
            {
                long distance=long.MaxValue;
                for(int j=0;j<max;j++)
                {
                    var c=palette.Colors[j];long d=Sq(r-c.Red)+Sq(g-c.Green)+Sq(b-c.Blue)+Sq(a-c.Alpha);
                    if(d<distance){distance=d;best=j;if(d==0)break;}
                }
                cache[key]=best;
            }
            bytes[i*stride]=(byte)best;if(stride==2)bytes[i*stride+1]=(byte)(best>>8);
        }
        surface.SourceData=bytes;
    }
    private static long Sq(int n)=>(long)n*n;
}
