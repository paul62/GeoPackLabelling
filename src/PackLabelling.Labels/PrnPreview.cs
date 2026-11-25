using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using SkiaSharp;

namespace PackLabelling.Labels;

public sealed record PrnImage(MonochromeRaster Raster,string Language) {
    public byte[] Png()=>PrnPreview.ToPng(Raster);
}

// Accept only a complete, single raster label. Never ignore unknown commands or execute PRN.
public static partial class PrnPreview {
    public const int MaximumBytes=20*1024*1024;
    private static InvalidDataException Unsupported()=>new("Этот PRN не поддерживается. Предпросмотр доступен для растровых Fingerprint PRBUF и ZSim GFA, созданных PackLabelling.");
    [GeneratedRegex(@"\A\^XA\^PW(\d+)\^LL(\d+)\^LH0,0\^FO0,0\^GFA,(\d+),(\d+),(\d+),([0-9A-Fa-f]+)\^FS\^PQ1\^XZ(?:\r\n|\n)?\z",RegexOptions.CultureInvariant,1000)]
    private static partial Regex ZSim();
    public static PrnImage Decode(byte[] bytes) {
        if(bytes.Length is <1 or >MaximumBytes)throw new InvalidDataException("PRN должен иметь размер от 1 байта до 20 МБ.");
        if(bytes.AsSpan().StartsWith("^XA"u8))return DecodeZSim(bytes);
        if(bytes.AsSpan().StartsWith("CLL\r\nPRPOS 0,0\r\nPRBUF "u8))return DecodeFingerprint(bytes);
        throw Unsupported();
    }
    private static int Number(string value)=>int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int n)?n:throw Unsupported();
    private static int Stride(int width,int height) {
        if(width is <1 or >8192||height is <1 or >16384||(long)width*height>8000000)throw new InvalidDataException("Размер растра PRN превышает допустимый.");
        return (width+7)/8;
    }
    private static PrnImage DecodeZSim(byte[] bytes) {
        if(bytes.Any(b=>b>127))throw Unsupported();
        var match=ZSim().Match(Encoding.ASCII.GetString(bytes));if(!match.Success)throw Unsupported();
        int w=Number(match.Groups[1].Value),h=Number(match.Groups[2].Value),stride=Stride(w,h),length=checked(stride*h);
        if(Number(match.Groups[3].Value)!=length||Number(match.Groups[4].Value)!=length||Number(match.Groups[5].Value)!=stride||match.Groups[6].Value.Length!=(long)length*2)throw Unsupported();
        var raster=new MonochromeRaster(w,h,Convert.FromHexString(match.Groups[6].Value));raster.Validate();return new(raster,"ZSim");
    }
    private static PrnImage DecodeFingerprint(byte[] bytes) {
        int newline=Array.IndexOf(bytes,(byte)10,24);if(newline<0||newline>64)throw Unsupported();
        const string prefix="CLL\r\nPRPOS 0,0\r\nPRBUF ";
        int length=Number(Encoding.ASCII.GetString(bytes,prefix.Length,newline-prefix.Length-1));
        if(bytes[newline-1]!=13||length!=bytes.Length-newline-1||length<6)throw Unsupported();
        var payload=bytes.AsSpan(newline+1);
        if(payload[0]!=0x40||payload[1]!=2)throw Unsupported();
        int width=BinaryPrimitives.ReadUInt16BigEndian(payload[2..]),height=BinaryPrimitives.ReadUInt16BigEndian(payload[4..]),stride=Stride(width,height);
        byte[] data=new byte[stride*height];int position=6,row=0;
        while(row<height) {
            if(position>=payload.Length)throw Unsupported();
            byte delimiter=payload[position++];int repeats=256-delimiter;
            if(repeats is <1 or >128||row+repeats>height)throw Unsupported();
            int x=0;bool black=false;
            while(x<width) {
                if(position>=payload.Length)throw Unsupported();
                int count=payload[position++];if(x+count>width)throw Unsupported();
                if(black)for(int i=0;i<count;i++)data[row*stride+(x+i)/8]|=(byte)(0x80>>((x+i)%8));
                x+=count;black=!black;
            }
            if(!black&&(position>=payload.Length||payload[position++]!=0))throw Unsupported();
            if(position>=payload.Length||payload[position++]!=delimiter)throw Unsupported();
            for(int i=1;i<repeats;i++)Buffer.BlockCopy(data,row*stride,data,(row+i)*stride,stride);
            row+=repeats;
        }
        if(position!=payload.Length)throw Unsupported();
        var raster=new MonochromeRaster(width,height,data);raster.Validate();return new(raster,"Fingerprint");
    }
    public static byte[] ToPng(MonochromeRaster raster) {
        raster.Validate();using var bitmap=new SKBitmap(raster.Width,raster.Height,SKColorType.Bgra8888,SKAlphaType.Opaque);
        var pixels=new SKColor[raster.Width*raster.Height];
        for(int y=0;y<raster.Height;y++)for(int x=0;x<raster.Width;x++)pixels[y*raster.Width+x]=raster.Black(x,y)?SKColors.Black:SKColors.White;
        bitmap.Pixels=pixels;using var image=SKImage.FromBitmap(bitmap);using var data=image.Encode(SKEncodedImageFormat.Png,100);return data.ToArray();
    }
}
