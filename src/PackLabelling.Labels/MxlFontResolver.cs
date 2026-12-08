using System.Buffers.Binary;
using System.Text;
using SkiaSharp;

namespace PackLabelling.Labels;

// One resolver per conversion: faces are shared by cells, failures are never cached
// across previews, so installing a font does not require restarting this process.
public sealed class MxlFontResolver : IDisposable {
    private readonly Func<MxlFont,SKTypeface?> _system;
    private readonly Func<IEnumerable<string>> _files;
    private readonly Dictionary<(string Family,bool Bold,bool Italic),SKTypeface> _faces=[];
    private readonly Dictionary<string,FontFace[]> _metadata=new(StringComparer.OrdinalIgnoreCase);
    private string[]? _paths;
    private sealed record FontFace(int Index,string Family,int Width,int Weight,bool Bold,bool Italic,(int Min,int Max)? VariableWeight);
    public MxlFontResolver(Func<IEnumerable<string>>? files=null,Func<MxlFont,SKTypeface?>? system=null) {
        _files=files??(()=>InstalledFontFiles.Read());_system=system??SystemFace;
    }
    public static MxlFont[] MissingForService(IEnumerable<MxlFont> fonts) {
        using var resolver=new MxlFontResolver(()=>InstalledFontFiles.Read(includeUser:false,includeBundled:false),_=>null);
        return resolver.Missing(fonts);
    }

    public MxlFont[] Missing(IEnumerable<MxlFont> fonts) {
        var required=fonts.DistinctBy(font=>(font.Family.Trim().ToUpperInvariant(),font.Bold,font.Italic)).ToArray();
        _paths??=_files().Where(p=>!string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).Take(4096).ToArray();
        return required.Where(font=>!_paths.Any(path=>ContainsFace(path,font))).ToArray();
    }

    public bool ContainsFace(string path,MxlFont font) {
        int weight=font.Bold?700:400;
        return Faces(path).Any(face=>FamilyMatches(font.Family,face.Family,face.Width,face.Weight)
            &&face.Italic==font.Italic&&(face.Bold==font.Bold||
                face.VariableWeight is {} variable&&weight>=variable.Min&&weight<=variable.Max));
    }

    public static string Describe(MxlFont font)=>font.Family+" — "+Style(font.Bold,font.Italic);
    private static SKTypeface? SystemFace(MxlFont spec)=>SKTypeface.FromFamilyName(spec.Family,
        spec.Bold?SKFontStyleWeight.Bold:SKFontStyleWeight.Normal,
        IsNarrow(spec.Family)?SKFontStyleWidth.Condensed:SKFontStyleWidth.Normal,
        spec.Italic?SKFontStyleSlant.Italic:SKFontStyleSlant.Upright);
    private static bool IsNarrow(string family)=>family.Trim().Equals("Arial Narrow",StringComparison.OrdinalIgnoreCase);
    public static bool FamilyMatches(string requested,string actual,int width,int weight=400)=>
        requested.Trim().Equals(actual.Trim(),StringComparison.OrdinalIgnoreCase)&&
            (!requested.Trim().Equals("Arial",StringComparison.OrdinalIgnoreCase)||(width==(int)SKFontStyleWidth.Normal&&weight<900))||
        IsNarrow(requested)&&actual.Equals("Arial",StringComparison.OrdinalIgnoreCase)&&width==(int)SKFontStyleWidth.Condensed||
        requested.Trim().Equals("Arial Black",StringComparison.OrdinalIgnoreCase)&&actual.Equals("Arial",StringComparison.OrdinalIgnoreCase)&&weight>=900;
    public static bool IsOriginal(MxlFont spec,SKTypeface face)=>FamilyMatches(spec.Family,face.FamilyName,face.FontWidth,face.FontWeight)&&
        (!IsNarrow(spec.Family)||(DeclaredBold(face)==spec.Bold&&face.IsItalic==spec.Italic));
    private static bool DeclaredBold(SKTypeface face) {
        // An intrinsically heavy family (for example Arial Black Regular)
        // reports a heavy numeric weight even though its declared face is regular.
        const uint nameTag=0x6e616d65;
        if(face.GetTableSize(nameTag)<6)return face.IsBold;
        byte[]? data=face.GetTableData(nameTag);
        if(data is null||data.Length<6)return face.IsBold;
        int count=BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(2)),strings=BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(4));
        foreach(int wanted in new[]{17,2})for(int i=0;i<count&&6+(i+1)*12<=data.Length;i++) {
            var record=data.AsSpan(6+i*12,12);
            int platform=BinaryPrimitives.ReadUInt16BigEndian(record),name=BinaryPrimitives.ReadUInt16BigEndian(record[6..]);
            int length=BinaryPrimitives.ReadUInt16BigEndian(record[8..]),offset=strings+BinaryPrimitives.ReadUInt16BigEndian(record[10..]);
            if(name!=wanted||platform is not (0 or 3)||offset<0||offset+length>data.Length||length%2!=0)continue;
            string style=Encoding.BigEndianUnicode.GetString(data,offset,length).Trim();
            if(style.Contains("Bold",StringComparison.OrdinalIgnoreCase))return true;
            if(style.Equals("Regular",StringComparison.OrdinalIgnoreCase)||style.Equals("Normal",StringComparison.OrdinalIgnoreCase)||
                style.Equals("Roman",StringComparison.OrdinalIgnoreCase)||style.Equals("Book",StringComparison.OrdinalIgnoreCase))return false;
        }
        return face.IsBold;
    }
    public static SKTypeface Resolve(MxlFont spec) {
        using var resolver=new MxlFontResolver();var face=resolver.Get(spec);
        resolver._faces.Clear();return face; // caller owns the detached face
    }
    public SKTypeface Get(MxlFont spec) {
        if(string.IsNullOrWhiteSpace(spec.Family)||spec.Family.Length>128)throw new InvalidDataException("Имя семейства шрифта MXL должно содержать 1..128 символов.");
        var key=(spec.Family.Trim().ToUpperInvariant(),spec.Bold,spec.Italic);
        if(_faces.TryGetValue(key,out var cached))return cached;
        var fallback=_system(spec);
        if(fallback is not null&&IsOriginal(spec,fallback)&&fallback.IsItalic==spec.Italic&&
            (DeclaredBold(fallback)==spec.Bold||VariableWeight(fallback) is not null&&fallback.IsBold==spec.Bold)) {
            _faces.Add(key,fallback);return fallback;
        }
        var styles=new HashSet<string>(StringComparer.Ordinal);
        if(fallback is not null&&FamilyMatches(spec.Family,fallback.FamilyName,fallback.FontWidth,fallback.FontWeight))styles.Add(Style(DeclaredBold(fallback),fallback.IsItalic));
        try {
            _paths??=_files().Where(p=>!string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).Take(4096).ToArray();
            foreach(string path in _paths.OrderBy(p=>Priority(p,spec.Family))) {
                foreach(var candidate in Faces(path)) {
                    if(!FamilyMatches(spec.Family,candidate.Family,candidate.Width,candidate.Weight))continue;
                    styles.Add(Style(candidate.Bold,candidate.Italic));
                    if(candidate.Bold!=spec.Bold||candidate.Italic!=spec.Italic)continue;
                    var face=SKTypeface.FromFile(path,candidate.Index);
                    if(face is not null&&FamilyMatches(spec.Family,face.FamilyName,face.FontWidth,face.FontWeight)&&DeclaredBold(face)==spec.Bold&&face.IsItalic==spec.Italic) {
                        fallback?.Dispose();_faces.Add(key,face);return face;
                    }
                    face?.Dispose();
                }
            }
            if(!IsNarrow(spec.Family)&&fallback is not null){_faces.Add(key,fallback);return fallback;}
            string known=styles.Count==0?"Семейство не найдено среди доступных файлов и регистраций Windows.":"Доступны начертания: "+string.Join(", ",styles)+".";
            string command=IsNarrow(spec.Family)?" Install-Arial-Narrow.cmd устанавливает четыре исходных начертания для всех пользователей.":"";
            throw new InvalidDataException("Не найдено начертание «"+spec.Family+" — "+Style(spec.Bold,spec.Italic)+"». "+known+
                " Установка только обычного начертания не добавляет жирное и курсивное."+command+" PT Sans Narrow и Roboto Condensed являются другими семействами. Подмена исходного Arial Narrow отключена.");
        } catch {fallback?.Dispose();throw;}
    }
    private static int Priority(string path,string family) {
        string name=Path.GetFileNameWithoutExtension(path).Replace(" ","").Replace("_","").Replace("-","");
        string desired=family.Replace(" ","").Replace("_","").Replace("-","");
        return name.Contains(desired,StringComparison.OrdinalIgnoreCase)||IsNarrow(family)&&name.StartsWith("arialn",StringComparison.OrdinalIgnoreCase)?0:1;
    }
    private FontFace[] Faces(string path) {
        if(_metadata.TryGetValue(path,out var known))return known;
        var faces=new List<FontFace>();
        try {
            int count=1;
            using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)) {
                if(stream.Length>64*1024*1024)return _metadata[path]=[];
                Span<byte> header=stackalloc byte[12];int read=stream.Read(header);
                if(read==12&&header[..4].SequenceEqual("ttcf"u8)) {
                    uint value=BinaryPrimitives.ReadUInt32BigEndian(header[8..]);if(value is <1 or >64)return _metadata[path]=[];count=(int)value;
                }
            }
            // Close the managed file before the Windows native font loader opens it.
            for(int index=0;index<count;index++) {
                using var face=SKTypeface.FromFile(path,index);
                if(face is not null)faces.Add(new(index,face.FamilyName,face.FontWidth,face.FontWeight,DeclaredBold(face),face.IsItalic,VariableWeight(face)));
            }
        } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException){}
        return _metadata[path]=faces.ToArray();
    }
    private static (int Min,int Max)? VariableWeight(SKTypeface face) {
        const uint variationTag=0x66766172;
        if(face.GetTableSize(variationTag)<16)return null;
        byte[]? data=face.GetTableData(variationTag);
        if(data is null||data.Length<16)return null;
        int offset=BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(4));
        int count=BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(8));
        int size=BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(10));
        if(offset<16||size<20)return null;
        for(int i=0;i<count&&offset<=data.Length-size;i++,offset+=size) {
            var axis=data.AsSpan(offset,size);
            if(axis[..4].SequenceEqual("wght"u8))
                return (BinaryPrimitives.ReadInt32BigEndian(axis[4..])>>16,BinaryPrimitives.ReadInt32BigEndian(axis[12..])>>16);
        }
        return null;
    }
    private static string Style(bool bold,bool italic)=>bold?(italic?"жирное курсивное":"жирное"):(italic?"курсивное":"обычное");
    public void Dispose(){foreach(var face in _faces.Values.Distinct())face.Dispose();_faces.Clear();}
}
