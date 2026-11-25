using System.Text;
using System.Text.RegularExpressions;
using PackLabelling.Labels;

internal static class MxlWideMergeChecks {
    private static void Check(bool value,string text){if(!value)throw new Exception(text);}
    public static Task RowsColumnsAndExceptions() {
        var bytes=SyntheticMxl.Create(wideMergeRegression:true);var doc=MxlDocument.Load(bytes);
        var anchor=doc.Rows.Single(r=>r.Index==9).Cells.Single(c=>c.Column==4);
        Check(doc.CellRange(anchor)==new MxlRange(4,9,5,10),"Row/column-wide merge intersection was discarded.");
        var horizontal=doc.Rows.Single(r=>r.Index==7).Cells.Single(c=>c.Column==2);
        Check(doc.CellRange(horizontal)==new MxlRange(2,7,4,7),"Column unmerge did not preserve a local horizontal range.");
        Check(doc.Merges.Contains(new(9,9,9,10)),"An otherwise empty last column lost its row-wide merge.");
        Check(!doc.Merges.Contains(new(0,9,0,10)),"A row-wide merge ignored its per-column exception.");
        // Compare the final raster to an equivalent file containing explicit
        // rectangles only. This exercises frame endpoints, not just parsed flags.
        var explicitRanges=doc.Merges.Select(m=>$"{{{m.Left},{m.Top},{m.Right},{m.Bottom},0}}");
        string text=Encoding.UTF8.GetString(bytes,16,bytes.Length-16);
        string blocks=Regex.Escape("{19,")+@"(?:\{[^{}]*\},?)+\},\{1,\{-1,9,-1,10,0\}\},\{1,\{4,-1,5,-1,0,00000000-0000-0000-0000-000000000000\}\}";
        string normalized=Regex.Replace(text,blocks,"{"+doc.Merges.Count+","+string.Join(',',explicitRanges)+"},{0},{0}");
        Check(normalized!=text,"Synthetic wide-merge blocks were not replaced.");
        normalized=normalized.Replace("{17153,0,6,24,3}","{17183,0,1,1,1,1,6,24,3}",StringComparison.Ordinal);
        text=text.Replace("{17153,0,6,24,3}","{17183,0,1,1,1,1,6,24,3}",StringComparison.Ordinal);
        byte[] With(string body)=>bytes[..16].Concat(Encoding.UTF8.GetBytes(body)).ToArray();
        foreach(int dpi in new[]{203,300,406}) {
            var profile=new LabelProfile{Dpi=dpi,WidthMm=100,HeightMm=75,MarginMm=1,Language="WindowsDriver",AllowFontSubstitution=true};
            var values=new Dictionary<string,string>{{"Номенклатура","TEST"},{"НормативныйДокумент","STANDARD"},{"УникКод","TEST"},
                {"ДатаВыпускаБезВека","01.01.26"},{"НомерПартии","1"},{"Масса1квм","1"},{"РазмерРулона","1"},{"ПлощадьРулона","1"},{"Бригада","1"}};
            var converter=new MxlConverter();
            var actual=converter.Convert(MxlDocument.Load(With(text)),profile,values,previewOnly:true);
            var expected=converter.Convert(MxlDocument.Load(With(normalized)),profile,values,previewOnly:true);
            Check(actual.Raster.Data.SequenceEqual(expected.Raster.Data),"Wide merge differs from explicit reference rectangles at "+dpi+" dpi.");
        }
        return Task.CompletedTask;
    }
    public static Task InvalidRanges() {
        var bytes=SyntheticMxl.Create(wideMergeRegression:true);string text=Encoding.UTF8.GetString(bytes,16,bytes.Length-16);
        foreach(string body in new[]{text.Replace("{-1,9,-1,10,0}","{-1,9,-1,12,0}"),
            text.Replace("{4,-1,5,-1,0,","{4,0,5,-1,0,"),text.Replace("{0,9,3,10,1}","{0,9,3,10,7}")}) {
            Check(body!=text,"Invalid fixture did not change.");bool rejected=false;
            try{MxlDocument.Load(bytes[..16].Concat(Encoding.UTF8.GetBytes(body)).ToArray());}catch(InvalidDataException){rejected=true;}
            Check(rejected,"Invalid wide-merge metadata was silently ignored.");
        }
        return Task.CompletedTask;
    }
    public static Task SourcePreviewUsesPhysicalDimensions() {
        var bytes=SyntheticMxl.Create();var doc=MxlDocument.Load(bytes);var preview=MxlFilePreview.Render(bytes);
        const int dpi=203;const double margin=1;
        int expectedWidth=(int)Math.Round((doc.WidthQuarterPoints*25.4/288+2*margin)*dpi/25.4);
        int expectedHeight=(int)Math.Round((doc.HeightQuarterPoints*25.4/288+2*margin)*dpi/25.4);
        Check(preview.Raster.Width==expectedWidth&&preview.Raster.Height==expectedHeight,"Source preview silently rescaled the physical MXL page.");
        Check(Math.Abs(preview.Scale-1)<0.005,"Source preview enlarged the original cells, fonts and lines before printing.");
        return Task.CompletedTask;
    }
}
