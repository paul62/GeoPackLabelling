using System.Text;
using System.Text.RegularExpressions;
using PackLabelling.Labels;
using SkiaSharp;

internal static class MxlTextLayoutChecks {
    public static Task SharedBaseline() {
        string fonts=Path.Combine(AppContext.BaseDirectory,"Fonts");Directory.CreateDirectory(fonts);
        string path=Path.Combine(fonts,"baseline-"+Guid.NewGuid().ToString("N")+".ttf");File.WriteAllBytes(path,SyntheticFonts.Baseline());
        try {
        var bytes=SyntheticMxl.Create();
        string body=Regex.Replace(Encoding.UTF8.GetString(bytes,16,bytes.Length-16),"\\{1,1,\\{\"#\",\"(?:[^\"]|\"\")*\"\\}\\}","{1,0}");
        const string empty="6,1,5,0,{16,4,{1,0},0},2,{16,4,{1,0},0}";
        string filled="6,1,5,0,{16,4,{1,1,{\"#\",\"A\"}},0},2,{16,4,{1,1,{\"#\",\"g\"}},0}";
        if(!body.Contains(empty,StringComparison.Ordinal))throw new Exception("Synthetic header cells changed.");
        body=body.Replace(empty,filled,StringComparison.Ordinal).Replace("\"Arial\"","\"PackLabelling Baseline\"",StringComparison.Ordinal);
        var doc=MxlDocument.Load(bytes[..16].Concat(Encoding.UTF8.GetBytes(body)).ToArray());
        using var resolver=new MxlFontResolver();var face=resolver.Get(doc.Fonts[0]);
        foreach(int dpi in new[]{203,300,406}) {
            var profile=new LabelProfile{Dpi=dpi,WidthMm=doc.WidthQuarterPoints*25.4/288+2,HeightMm=doc.HeightQuarterPoints*25.4/288+2,MarginMm=1,Language="WindowsDriver"};
            var result=new MxlConverter().Convert(doc,profile,new Dictionary<string,string>(),previewOnly:true);
            double scale=result.Scale*dpi/288,ox=(result.Raster.Width-doc.WidthQuarterPoints*scale)/2,oy=(result.Raster.Height-doc.HeightQuarterPoints*scale)/2;
            using var font=new SKFont(face,(float)(doc.Fonts[0].Points*4*scale)){Edging=SKFontEdging.Alias,Subpixel=false};
            double Baseline(int col,string text) {
                var cell=doc.Rows.Single(r=>r.Index==6).Cells.Single(c=>c.Column==col);var range=doc.CellRange(cell);
                int left=(int)Math.Ceiling(ox+doc.ColumnPositions[range.Left]*scale),right=(int)Math.Floor(ox+doc.ColumnPositions[range.Right+1]*scale);
                int top=(int)Math.Ceiling(oy+doc.RowPositions[range.Top]*scale),bottom=(int)Math.Floor(oy+doc.RowPositions[range.Bottom+1]*scale);
                int first=-1,last=-1;
                for(int y=top;y<bottom;y++)for(int x=left;x<right;x++)if(result.Raster.Black(x,y)){if(first<0)first=y;last=y;break;}
                if(first<0)throw new Exception("Header glyph disappeared.");
                font.MeasureText(text,out var bounds);return (first+last+1)/2d-(bounds.Top+bounds.Bottom)/2d;
            }
            // Flat glyph tops make the ink-box estimate independent of whether
            // a triangle's narrow apex falls between two device-pixel centers.
            double first=Baseline(0,"A"),second=Baseline(2,"g");
            if(Math.Abs(first-second)>1.25)throw new Exception("Letters with descenders move the header baseline at "+dpi+" DPI: "+first+" / "+second+".");
        }
        return Task.CompletedTask;
        } finally{try{File.Delete(path);}catch(IOException){}}
    }
}
