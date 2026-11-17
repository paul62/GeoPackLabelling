using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace PackLabelling.Infrastructure;

public sealed class S7NativeCodec {
    public sealed record Field(string Name,string SclType,int Offset,int Bit,int Size);
    public sealed record Structure(string Name,int Offset,int Size,Field[] Fields);
    private sealed record Layout(uint Version,uint Magic,uint LayoutCrc,int HeaderBytes,int TotalBytes,Structure[] Structures);
    private static readonly Layout Map=Load();
    private static readonly UnicodeEncoding Utf16=new(true,false,true);
    public static IReadOnlyList<Structure> Structures=>Map.Structures;
    public static Structure Shape(string name)=>Map.Structures.Single(s=>s.Name==name);
    private static Layout Load() {
        using var stream=typeof(S7NativeCodec).Assembly.GetManifestResourceStream("PackLabelling.S7Contract.json")??throw new InvalidDataException("Missing native S7 contract.");
        return JsonSerializer.Deserialize<Layout>(stream)??throw new InvalidDataException("Invalid native S7 contract.");
    }
    public static byte[] ExpectedHeader() {
        var bytes=new byte[28];uint[] fields=[Map.Magic,Map.Version,Map.LayoutCrc,..Map.Structures.Select(s=>(uint)s.Size)];
        for(int i=0;i<fields.Length;i++)BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(i*4),fields[i]);return bytes;
    }
    public static void ValidateHeader(byte[] bytes) {
        if(!bytes.AsSpan().SequenceEqual(ExpectedHeader()))throw new InvalidDataException("Неверный номер DB или карта S7. Загрузите интерфейсный DB из этого комплекта, сверьте номер DB и смещения TIA с s7-offsets.tsv.");
    }
    public static LabellerUdtValue Decode(string name,byte[] bytes) {
        var shape=Shape(name);if(bytes.Length!=shape.Size)throw new InvalidDataException("S7 UDT byte count mismatch.");
        var fields=new Dictionary<string,object>(StringComparer.Ordinal);
        foreach(var f in shape.Fields) {
            var data=bytes.AsSpan(f.Offset,f.Size);
            object value=f.SclType switch {
                "Bool"=>(data[0]&(1<<f.Bit))!=0,"USInt"=>data[0],"UInt"=>BinaryPrimitives.ReadUInt16BigEndian(data),
                "DInt"=>BinaryPrimitives.ReadInt32BigEndian(data),"UDInt"=>BinaryPrimitives.ReadUInt32BigEndian(data),
                "WString[64]"=>ReadString(data),_=>throw new InvalidDataException("Unsupported S7 type.")
            };
            fields.Add(f.Name,value);
        }
        return new(name,fields);
    }
    private static string ReadString(ReadOnlySpan<byte> data) {
        int capacity=BinaryPrimitives.ReadUInt16BigEndian(data),count=BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
        if(capacity!=64||count>capacity)throw new InvalidDataException("S7 WSTRING header does not match WSTRING[64].");
        try{return Utf16.GetString(data.Slice(4,2*count));}catch(DecoderFallbackException ex){throw new InvalidDataException("Invalid S7 WSTRING.",ex);}
    }
    public static byte[] Encode(LabellerUdtValue value) {
        var shape=Shape(value.Name);if(value.Fields.Count!=shape.Fields.Length)throw new InvalidDataException("S7 UDT schema mismatch.");
        var bytes=new byte[shape.Size];
        foreach(var f in shape.Fields) {
            var data=bytes.AsSpan(f.Offset,f.Size);object v=value.Fields[f.Name];
            switch(f.SclType,v) {
                case("Bool",bool b):if(b)data[0]|=(byte)(1<<f.Bit);break;
                case("USInt",byte n):data[0]=n;break;
                case("UInt",ushort n):BinaryPrimitives.WriteUInt16BigEndian(data,n);break;
                case("DInt",int n):BinaryPrimitives.WriteInt32BigEndian(data,n);break;
                case("UDInt",uint n):BinaryPrimitives.WriteUInt32BigEndian(data,n);break;
                case("WString[64]",string s) when s.Length<=64:
                    BinaryPrimitives.WriteUInt16BigEndian(data,64);BinaryPrimitives.WriteUInt16BigEndian(data[2..],(ushort)s.Length);
                    Utf16.GetBytes(s.AsSpan(),data[4..]);break;
                default:throw new InvalidDataException("S7 field has an incompatible type: "+value.Name+"."+f.Name);
            }
        }
        return bytes;
    }
    public static (int Byte,int Bit) Address(string root,string member) {
        var shape=Shape(root);var f=shape.Fields.Single(x=>x.Name==member);return(shape.Offset+f.Offset,f.Bit);
    }
}
