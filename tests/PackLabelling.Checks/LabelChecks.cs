using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;
using PackLabelling.Labels;
using ZXing;
using ZXing.Common;

internal static class LabelChecks {
    public static string Sample(string file)=>Path.Combine(AppContext.BaseDirectory,"Samples",file);
    public static byte[] Source() {
        // Interoperability tests use the anonymous sample with a neutral font available on CI.
        var source=File.ReadAllBytes(Sample("roll-qr.mxl"));
        return source[..16].Concat(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(source,16,source.Length-16).Replace("Arial Narrow","Arial",StringComparison.Ordinal))).ToArray();
    }
    public static LabelProfile Profile(int dpi=300,string language="Fingerprint") {
        var p=JsonSerializer.Deserialize<LabelProfile>(File.ReadAllText(Sample("roll-qr.profile.json")),new JsonSerializerOptions{PropertyNameCaseInsensitive=true})!;
        p.Dpi=dpi;p.Language=language;p.AllowFontSubstitution=true;return p;
    }
    public static Dictionary<string,string> Values()=>JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(Sample("roll-qr.demo-data.json")))!;
    private static void Check(bool value,string message){if(!value)throw new Exception(message);}
    private static void Fails(Action a,string? part=null) {
        try {a();}catch(Exception e)when(e is InvalidDataException or JsonException) {
            if(part is not null)Check(e.Message.Contains(part,StringComparison.Ordinal),"Missing diagnostic: "+e.Message);return;
        }
        throw new Exception("Expected converter rejection.");
    }
    public static Task SourceLayout() {
        var d=MxlDocument.Load(Source());Check(d.RowCount==14 && d.ColumnCount==9 && d.Pictures.Count==5 && d.Drawings.Count==5,"Layout elements lost.");
        Check(d.Merges.Count==11 && d.Rows.SelectMany(r=>r.Cells).Any(c=>c.Text=="Предприятие-изготовитель"),"Merges or manufacturer placeholder lost.");
        Check(d.Merges.Contains(new(8,11,8,13)),"Row-wide merge at the lower-right outer frame was lost.");
        Check(d.Pictures.All(p=>p.Length<100),"Original enterprise artwork was retained.");
        var synthetic=MxlDocument.Load(SyntheticMxl.Create());
        Check(synthetic.Merges.Count==17 && synthetic.Rows.SelectMany(r=>r.Cells).Any(c=>c.Text.Contains("\"TEST\"")),"Synthetic doubled quotes were not preserved.");
        Check(Profile().RequiredFields(d).Count==10,"Required field list incomplete.");
        Check(Math.Abs(d.WidthQuarterPoints-1118.25)<0.01 && d.HeightQuarterPoints>=d.RowPositions[^1],"Native layout geometry changed.");
        return Task.CompletedTask;
    }
    public static Task InvalidInput() {
        var b=Source();Fails(()=>MxlDocument.Load(b[..100]));Fails(()=>MxlDocument.Load(new byte[5*1024*1024+1]));
        var bad=(byte[])b.Clone();bad[11]=10;Fails(()=>MxlDocument.Load(bad));
        Fails(()=>MxlDocument.Load(b.Concat("trailing"u8.ToArray()).ToArray()));
        var deep=Encoding.UTF8.GetBytes(new string('{',70)+"0"+new string('}',70));
        Fails(()=>MxlDocument.Load(b[..16].Concat(deep).ToArray()));return Task.CompletedTask;
    }
    public static Task RequiredData() {
        var p=Profile();var d=MxlDocument.Load(Source());p.Dpi=0;Fails(p.Validate,"dpi");p.Dpi=300;p.Language="";Fails(p.Validate,"язык");
        p.Language="Fingerprint";Fails(()=>new MxlConverter().Convert(d,p,new Dictionary<string,string>()),"Не заполнены");
        p.Barcodes.Remove("QRкод1");Fails(()=>p.ValidateNames(d),"QRкод1");return Task.CompletedTask;
    }
    public static Task WindowsDriverPng() {
        var profile=Profile();profile.Language="WindowsDriver";
        var result=new MxlConverter().Convert(MxlDocument.Load(Source()),profile,Values());
        Check(result.Prn.Length>24 && result.Prn.AsSpan().SequenceEqual(result.Png),"WindowsDriver sent printer-language PRN instead of archived PNG.");
        Check(result.Prn.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}),"WindowsDriver did not produce PNG.");
        Check(Decode(result.Raster,BarcodeFormat.QR_CODE)==Values()["УникКод"],"QR lost readability in Windows driver raster.");
        Check(Decode(result.Raster,BarcodeFormat.EAN_13)==Values()["EAN13"],"EAN-13 lost readability in Windows driver raster.");
        var job=new PrintJob(Guid.NewGuid(),"driver-test",MarkerId.Roll,
            new(UnitKind.Roll,"000001",new("100241","Test","Batch",new(2026,10,20)),5,0),1,JobStage.Queued,DateTimeOffset.UtcNow);
        var frozen=PrintArtifact.Create(job,new(result.Prn,result.Png,result.Raster.Width,result.Raster.Height,
            profile.Dpi,profile.Rotation,profile.Language,result.Warnings.ToArray()));
        frozen.Validate(job);
        var tampered=frozen with{Prn=(byte[])frozen.Prn.Clone()};
        tampered.Prn[30]^=1;
        bool rejected=false;try{tampered.Validate(job);}catch(InvalidDataException){rejected=true;}
        Check(rejected,"WindowsDriver archive accepted a changed spool PNG.");
        var noPreview=new MxlConverter().Convert(MxlDocument.Load(Source()),profile,Values(),includePreview:false);
        Check(noPreview.Png.Length==0&&noPreview.Prn.Length>24,"WindowsDriver without preview did not retain printable PNG.");
        return Task.CompletedTask;
    }
    public static Task BarcodeRoundTrip() {
        foreach(int dpi in new[]{203,300,406}) {
            LabelConversion r;
            try {r=new MxlConverter().Convert(MxlDocument.Load(Source()),Profile(dpi),Values());}
            catch(Exception ex){throw new Exception($"Conversion at {dpi} dpi: {ex.Message}",ex);}
            Check(Decode(r.Raster,BarcodeFormat.QR_CODE)==Values()["УникКод"],"QR raster did not decode at "+dpi+" dpi.");
            Check(Decode(r.Raster,BarcodeFormat.EAN_13)==Values()["EAN13"],"EAN raster did not decode at "+dpi+" dpi.");
            string? output=Environment.GetEnvironmentVariable("PACKLABELLING_PREVIEW_DIRECTORY");
            if(output is not null) {
                Directory.CreateDirectory(output);File.WriteAllBytes(Path.Combine(output,$"roll-qr-demo-{dpi}.png"),r.Png);
                File.WriteAllBytes(Path.Combine(output,"roll-qr.mxl"),Source());
                File.WriteAllBytes(Path.Combine(output,"synthetic-roll.mxl"),SyntheticMxl.Create());
                File.WriteAllBytes(Path.Combine(output,$"roll-qr-demo-{dpi}.prn"),r.Prn);
                File.WriteAllText(Path.Combine(output,$"roll-qr-demo-{dpi}.json"),JsonSerializer.Serialize(new{dpi,r.Warnings,r.Scale,r.Raster.Width,r.Raster.Height}));
            }
        }
        return Task.CompletedTask;
    }
    internal static string? Decode(MonochromeRaster r,BarcodeFormat format) {
        byte[] rgb=new byte[r.Width*r.Height*3];
        for(int y=0;y<r.Height;y++)for(int x=0;x<r.Width;x++) {
            byte value=r.Black(x,y)?(byte)0:(byte)255;int offset=(y*r.Width+x)*3;
            rgb[offset]=rgb[offset+1]=rgb[offset+2]=value;
        }
        return new BarcodeReaderGeneric{AutoRotate=true,Options=new DecodingOptions{TryHarder=true,PossibleFormats=[format]}}
            .Decode(rgb,r.Width,r.Height,RGBLuminanceSource.BitmapFormat.RGB24)?.Text;
    }
    public static Task PrinterRoundTrip() {
        // Asymmetric fixture exercises long black/white runs, padding, 128-row repeats and orientation.
        int w=800,h=131,stride=(w+7)/8;var bits=new byte[stride*h];
        for(int y=0;y<h;y++)for(int x=0;x<w;x++)if(y<129?x>=399:x%11==0)bits[y*stride+x/8]|=(byte)(0x80>>(x%8));
        var r=new MonochromeRaster(w,h,bits);var fp=PrinterRaster.Encode(r,"Fingerprint");
        int start=Encoding.ASCII.GetString(fp).IndexOf("PRBUF ",StringComparison.Ordinal);int nl=Array.IndexOf(fp,(byte)10,start);
        int length=int.Parse(Encoding.ASCII.GetString(fp,start+6,nl-start-7),System.Globalization.CultureInfo.InvariantCulture);
        Check(fp.Length-nl-1==length,"PRBUF byte count differs.");
        var decoded=DecodeRll(fp.AsSpan(nl+1).ToArray());Check(decoded.Data.SequenceEqual(bits),"Fingerprint raster differs or is inverted.");
        var z=Encoding.ASCII.GetString(PrinterRaster.Encode(r,"ZSim"));int begin=z.IndexOf("^GFA,",StringComparison.Ordinal)+5;
        int p=begin;for(int i=0;i<3;i++)p=z.IndexOf(',',p)+1;
        Check(Convert.FromHexString(z[p..z.IndexOf("^FS",p,StringComparison.Ordinal)]).SequenceEqual(bits),"ZSim raster differs.");
        Check(!Encoding.ASCII.GetString(fp).Contains("PRINTFEED",StringComparison.Ordinal),"Duplicate print instruction.");
        return Task.CompletedTask;
    }
    // Independent expansion by RLL line width; does not call the production run writer.
    private static MonochromeRaster DecodeRll(byte[] payload) {
        Check(payload[0]==0x40 && payload[1]==2,"Wrong RLL header.");
        int width=BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(2)),height=BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(4));
        int stride=(width+7)/8,p=6,row=0;byte[] bits=new byte[stride*height];
        while(row<height) {
            byte marker=payload[p++];int repeats=256-marker;Check(repeats is >=1 and <=128,"Bad line repetition.");
            int x=0;bool black=false;
            while(x<width) {
                int count=payload[p++];Check(x+count<=width,"RLL row overflow.");
                if(black)for(int i=0;i<count;i++)bits[row*stride+(x+i)/8]|=(byte)(0x80>>((x+i)%8));
                x+=count;black=!black;
            }
            // black means the last run consumed was white; otherwise a terminal white zero follows.
            if(!black)Check(payload[p++]==0,"Missing terminal white run.");
            Check(payload[p++]==marker,"Repetition delimiter mismatch.");
            for(int k=1;k<repeats;k++)Buffer.BlockCopy(bits,row*stride,bits,(row+k)*stride,stride);row+=repeats;
        }
        Check(p==payload.Length,"Trailing RLL bytes.");return new(width,height,bits);
    }
    public static Task Rotation() {
        var p=Profile();p.WidthMm=150;p.HeightMm=100;Fails(p.Validate,"104");p.Rotation=90;
        var r=new MxlConverter().Convert(MxlDocument.Load(Source()),p,Values());
        Check(r.Raster.Width==1181 && r.Raster.Height==1772,"Rotated page dimensions differ.");
        Check(Decode(r.Raster,BarcodeFormat.QR_CODE)==Values()["УникКод"],"Rotated QR cannot decode.");return Task.CompletedTask;
    }
    public static Task InvalidFields() {
        var d=MxlDocument.Load(Source());var values=Values();values.Remove("УникКод");
        Fails(()=>new MxlConverter().Convert(d,Profile(),values),"УникКод");values=Values();values["EAN13"]="1478523697895";
        Fails(()=>new MxlConverter().Convert(d,Profile(),values),"контрольной");
        values=Values();values["НормативныйДокумент"]=new string('Ж',1000);Fails(()=>new MxlConverter().Convert(d,Profile(),values),"не помещается");
        Check(MxlConverter.ValidEan13("4601234567893") && !MxlConverter.ValidEan13("4601234567894"),"EAN checksum is incorrect.");
        Check(MxlConverter.TryCompleteEan13("012345678901")=="0123456789012"&&
            MxlConverter.TryCompleteEan13("4601234567893") is null&&MxlConverter.TryCompleteEan13("01234567890A") is null,
            "EAN completion must preserve leading zeroes and accept only twelve ASCII digits.");
        return Task.CompletedTask;
    }
    public static Task FieldSerialization() {
        var unit=new UnitData(UnitKind.Roll,"1",new("p","n","b",new(2026,1,1)),10,0);
        string legacy=JsonSerializer.Serialize(unit,WireJson.Options);Check(!legacy.Contains("labelFields",StringComparison.Ordinal),"Legacy job JSON changed.");
        unit=unit with{LabelFields=LabelFieldsConverter.Parse("{\"z\":\"2\",\"a\":\"1\"}")};
        string original=JsonSerializer.Serialize(unit,WireJson.Options);var clone=JsonSerializer.Deserialize<UnitData>(original,WireJson.Options)!;
        Check(original==JsonSerializer.Serialize(clone,WireJson.Options) && clone.LabelFields!["a"]=="1","Frozen label data changed in round trip.");
        Fails(()=>LabelFieldsConverter.Parse("{\"a\":\"1\",\"a\":\"2\"}"));Fails(()=>LabelFieldsConverter.Parse("{\"a\":3}"));return Task.CompletedTask;
    }
    public static async Task ServiceRenderer() {
        string root=Path.Combine(Path.GetTempPath(),"PackLabelling-Labels-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Path.Combine(root,"Templates"));
        try {
            File.WriteAllBytes(Path.Combine(root,"Templates","roll.mxl"),Source());File.WriteAllText(Path.Combine(root,"Templates","roll.json"),JsonSerializer.Serialize(Profile()));
            var values=Values();var unit=new UnitData(UnitKind.Roll,"000001",new("test",values["Номенклатура"],values["НомерПартии"],new(2026,10,16)),10,0)
                {LabelFields=LabelFieldsConverter.Parse(JsonSerializer.Serialize(values))};
            var marker=new MarkerOptions{Id=MarkerId.Roll,Transport="Tcp",TemplateFile="roll.mxl",MxlProfileFile="roll.json"};
            var renderer=new MxlPrintRenderer(new(){Markers=[marker]},root);var job=new PrintJob(Guid.NewGuid(),"test",MarkerId.Roll,unit,1,JobStage.Queued);
            var prepared=await renderer.PrepareAsync(job,default);var bytes=prepared.Prn;Check(bytes.Length>1000 && Encoding.ASCII.GetString(bytes).StartsWith("CLL",StringComparison.Ordinal),"Service did not produce PRN.");
            Check(prepared.Png is not null,"Service omitted its exact preview.");
            int header=Encoding.ASCII.GetString(bytes).IndexOf("PRBUF ",StringComparison.Ordinal);
            int begin=Array.IndexOf(bytes,(byte)10,header)+1;
            var raster=DecodeRll(bytes.AsSpan(begin).ToArray());
            using(var image=SkiaSharp.SKBitmap.Decode(prepared.Png!)) {
                Check(image.Width==raster.Width&&image.Height==raster.Height,"PNG and PRN sizes differ.");
                for(int y=0;y<image.Height;y++)for(int x=0;x<image.Width;x++) {
                    bool bit=(raster.Data[y*((raster.Width+7)/8)+x/8]&(0x80>>(x%8)))!=0;
                    Check((image.GetPixel(x,y).Red==0)==bit,"PNG differs from outgoing PRN dots.");
                }
            }
            marker.MxlProfileFile="../../outside.json";bool rejected=false;
            try{await renderer.RenderAsync(job,default);}catch(InvalidDataException){rejected=true;}Check(rejected,"Profile escaped its directory.");
        } finally {Directory.Delete(root,true);}
    }
}
