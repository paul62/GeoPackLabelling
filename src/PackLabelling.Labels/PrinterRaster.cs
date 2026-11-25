using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace PackLabelling.Labels;

// Packed rows: top to bottom, MSB first, 1 = black; trailing bits must be white.
public sealed record MonochromeRaster(int Width,int Height,byte[] Data) {
    public int Stride=>(Width+7)/8;
    public bool Black(int x,int y)=>(Data[y*Stride+x/8]&(0x80>>(x%8)))!=0;
    public void Validate() {
        if(Width is < 1 or > 8192 || Height is < 1 or > 16384 || (long)Width*Height>8000000 || Data.Length!=(long)Stride*Height)
            throw new InvalidDataException("Неверный монохромный растр.");
        if(Width%8!=0)for(int y=0;y<Height;y++)
            if((Data[(y+1)*Stride-1]&((1<<(8-Width%8))-1))!=0)throw new InvalidDataException("За границей растра есть чёрные точки.");
    }
}

public static class PrinterRaster {
    public static byte[] Encode(MonochromeRaster raster,string language) {
        raster.Validate();
        return language switch {
            "Fingerprint"=>Fingerprint(raster),
            "ZSim"=>ZSim(raster),
            _=>throw new InvalidDataException("Неизвестный язык принтера.")
        };
    }
    private static byte[] ZSim(MonochromeRaster r) {
        string n=r.Data.Length.ToString(CultureInfo.InvariantCulture);
        return Encoding.ASCII.GetBytes(FormattableString.Invariant($"^XA^PW{r.Width}^LL{r.Height}^LH0,0^FO0,0^GFA,{n},{n},{r.Stride},{Convert.ToHexString(r.Data)}^FS^PQ1^XZ\r\n"));
    }
    private static byte[] Fingerprint(MonochromeRaster r) {
        using var payload=new MemoryStream();payload.WriteByte(0x40);payload.WriteByte(2);
        Span<byte> size=stackalloc byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(size,(ushort)r.Width);BinaryPrimitives.WriteUInt16BigEndian(size[2..],(ushort)r.Height);payload.Write(size);
        for(int y=0;y<r.Height;) {
            int repeats=1;
            while(repeats<128 && y+repeats<r.Height && r.Data.AsSpan(y*r.Stride,r.Stride).SequenceEqual(r.Data.AsSpan((y+repeats)*r.Stride,r.Stride)))repeats++;
            // Explicit repetition delimiters make long leading white runs unambiguous.
            byte delimiter=unchecked((byte)-repeats);payload.WriteByte(delimiter);
            bool black=false;int run=0;
            for(int x=0;x<r.Width;x++) {
                bool next=r.Black(x,y);
                if(next!=black){Run(payload,run);run=0;black=next;}
                run++;
            }
            Run(payload,run);
            if(black)payload.WriteByte(0); // Every RLL line ends with a white run.
            payload.WriteByte(delimiter);y+=repeats;
        }
        using var result=new MemoryStream();
        result.Write(Encoding.ASCII.GetBytes(FormattableString.Invariant($"CLL\r\nPRPOS 0,0\r\nPRBUF {payload.Length}\r\n")));
        payload.Position=0;payload.CopyTo(result);
        // PRBUF prints one image itself. Appending PRINTFEED would print an extra label.
        return result.ToArray();
    }
    private static void Run(Stream output,int count) {
        while(count>255){output.WriteByte(255);output.WriteByte(0);count-=255;}
        output.WriteByte((byte)count);
    }
}
