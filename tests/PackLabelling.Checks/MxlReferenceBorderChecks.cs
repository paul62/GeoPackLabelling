using System.Text;
using System.Text.RegularExpressions;
using PackLabelling.Labels;

internal static class MxlReferenceBorderChecks {
    private static void Check(bool value,string text){if(!value)throw new Exception(text);}
    private static string Empty(byte[] bytes)=>Regex.Replace(Encoding.UTF8.GetString(bytes,16,bytes.Length-16),"\\{1,1,\\{\"#\",\"(?:[^\"]|\"\")*\"\\}\\}","{1,0}");
    private static MxlDocument Document(byte[] bytes,string text)=>MxlDocument.Load(bytes[..16].Concat(Encoding.UTF8.GetBytes(text)).ToArray());
    private static LabelProfile Profile(int dpi)=>new(){Dpi=dpi,WidthMm=100,HeightMm=75,Language="WindowsDriver",MarginMm=1};
    public static Task AbsentBordersAreNotPaletteZero() {
        // Use the default picture frame so changing an explicitly referenced
        // palette entry cannot legitimately change a picture in this cell test.
        var bytes=SyntheticMxl.Create();string text=Empty(bytes).Replace("{0,6},5,","{0,0},5,",StringComparison.Ordinal);
        var before=Document(bytes,text);
        string solid=text.Replace("{4,0,{0},0,1,0,","{4,0,{0},1,1,0,",StringComparison.Ordinal);
        Check(solid!=text,"Synthetic palette did not change.");
        var after=Document(bytes,solid);
        foreach(int dpi in new[]{203,300,406}) {
            var converter=new MxlConverter();var a=converter.Convert(before,Profile(dpi),new Dictionary<string,string>(),previewOnly:true);
            var b=converter.Convert(after,Profile(dpi),new Dictionary<string,string>(),previewOnly:true);
            Check(a.Raster.Data.SequenceEqual(b.Raster.Data),"An unspecified border turned into palette slot zero at "+dpi+" dpi.");
        }
        string Explicit(int index)=>solid.Replace("{17153,0,6,24,3}","{17183,0,"+string.Join(',',Enumerable.Repeat(index,4))+",6,24,3}",StringComparison.Ordinal);
        var explicitZero=Document(bytes,Explicit(0));var result=new MxlConverter().Convert(explicitZero,Profile(203),new Dictionary<string,string>(),previewOnly:true);
        var plain=new MxlConverter().Convert(after,Profile(203),new Dictionary<string,string>(),previewOnly:true);
        Check(!result.Raster.Data.SequenceEqual(plain.Raster.Data),"An explicit reference to solid palette slot zero disappeared.");
        foreach(int invalid in new[]{-1,int.MinValue}) {
            bool rejected=false;try{Document(bytes,Explicit(invalid));}catch(InvalidDataException){rejected=true;}
            Check(rejected,"An explicit invalid border index was confused with an absent attribute.");
        }
        return Task.CompletedTask;
    }
    public static Task ThicknessUsesPoints() {
        var bytes=SyntheticMxl.Create();string text=Empty(bytes).Replace("{17153,0,6,24,3}","{17183,0,1,1,1,1,6,24,3}",StringComparison.Ordinal);
        foreach(int points in new[]{1,2})foreach(int dpi in new[]{203,300,406}) {
            var doc=Document(bytes,text.Replace("{4,0,{0},1,1,0,","{4,0,{0},1,"+points+",0,",StringComparison.Ordinal));
            var profile=Profile(dpi);var raster=new MxlConverter().Convert(doc,profile,new Dictionary<string,string>(),previewOnly:true).Raster;
            double margin=profile.MarginMm*dpi/25.4,scale=Math.Min((raster.Width-2*margin)/doc.WidthQuarterPoints,(raster.Height-2*margin)/doc.HeightQuarterPoints);
            double ox=(raster.Width-doc.WidthQuarterPoints*scale)/2,oy=(raster.Height-doc.HeightQuarterPoints*scale)/2;
            int x=(int)Math.Round(ox+(doc.ColumnPositions[0]+doc.ColumnPositions[2])/2*scale),y=(int)Math.Round(oy+doc.RowPositions[6]*scale);
            int pixels=Enumerable.Range(y-12,25).Count(py=>raster.Black(x,py));
            Check(Math.Abs(pixels-points*4*scale)<=1.1,"MXL "+points+" pt border has "+pixels+" px at "+dpi+" dpi; expected "+points*4*scale+".");
            int first=Enumerable.Range(y-12,25).First(py=>raster.Black(x,py));
            double edge=oy+doc.RowPositions[6]*scale;
            Check(Math.Abs(first-edge)<=0.75,"Cell border shifted from its grid coordinate at "+dpi+" dpi: first ink "+first+", edge "+edge+".");
        }
        return Task.CompletedTask;
    }
}
