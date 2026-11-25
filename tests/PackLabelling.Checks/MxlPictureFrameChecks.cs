using System.Text;
using System.Text.RegularExpressions;
using PackLabelling.Labels;

internal static class MxlPictureFrameChecks {
    private static void Check(bool value,string text){if(!value)throw new Exception(text);}
    public static Task DefaultAndExplicitFrames() {
        var bytes=SyntheticMxl.Create();
        string plain=Regex.Replace(Encoding.UTF8.GetString(bytes,16,bytes.Length-16),"\\{1,1,\\{\"#\",\"(?:[^\"]|\"\")*\"\\}\\}","{1,0}");
        MxlDocument Document(string text)=>MxlDocument.Load(bytes[..16].Concat(Encoding.UTF8.GetBytes(text)).ToArray());
        var none=Document(plain);
        var defaults=Document(plain.Replace("{0,6},5,","{0,0},5,",StringComparison.Ordinal));
        var explicitSolid=Document(plain.Replace("{2,0}","{2,1}",StringComparison.Ordinal));
        foreach(int dpi in new[]{203,300,406}) {
            var profile=new LabelProfile{Dpi=dpi,WidthMm=100,HeightMm=75,MarginMm=1,Language="WindowsDriver"};
            var converter=new MxlConverter();var values=new Dictionary<string,string>();
            var a=converter.Convert(none,profile,values,previewOnly:true).Raster;
            var b=converter.Convert(defaults,profile,values,previewOnly:true).Raster;
            var c=converter.Convert(explicitSolid,profile,values,previewOnly:true).Raster;
            Check(!a.Data.SequenceEqual(b.Data),"Default picture frame was discarded at "+dpi+" dpi.");
            Check(b.Data.SequenceEqual(c.Data),"Default picture frame differs from explicit solid 1 pt frame at "+dpi+" dpi.");
            var d=defaults.Drawings[0];double margin=profile.MarginMm*dpi/25.4;
            double scale=Math.Min((b.Width-2*margin)/defaults.WidthQuarterPoints,(b.Height-2*margin)/defaults.HeightQuarterPoints);
            double ox=(b.Width-defaults.WidthQuarterPoints*scale)/2,oy=(b.Height-defaults.HeightQuarterPoints*scale)/2;
            double left=ox+(defaults.ColumnPositions[d.BeginColumn]+d.BeginColumnOffset)*scale;
            double right=ox+(defaults.ColumnPositions[d.EndColumn]+d.EndColumnOffset)*scale;
            int x=(int)Math.Round((left+right)/2),y=(int)Math.Round(oy+(defaults.RowPositions[d.BeginRow]+d.BeginRowOffset)*scale);
            Check(b.Black(x,y)&&!a.Black(x,y),"Picture frame is not centered on its original boundary at "+dpi+" dpi.");
            int thickness=Enumerable.Range(y-12,25).Count(py=>b.Black(x,py));
            Check(Math.Abs(thickness-4*scale)<=1.1,"Default picture frame has incorrect physical thickness at "+dpi+" dpi.");
        }
        foreach(int bad in new[]{-1,2,int.MaxValue}) {
            bool rejected=false;
            try{Document(plain.Replace("{2,0}","{2,"+bad+"}",StringComparison.Ordinal));}catch(InvalidDataException e){rejected=e.Message.Contains("рамка рисунка",StringComparison.Ordinal);}
            Check(rejected,"Invalid picture frame palette index was ignored.");
        }
        return Task.CompletedTask;
    }
}
