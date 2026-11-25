using System.Text;
using PackLabelling.Labels;

internal static class MxlRegressionChecks {
    private static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    public static Task OriginalNarrowOrInstallationMessage() {
        foreach(bool bold in new[]{false,true}) {
            try {
                using var face=MxlFontResolver.Resolve(new("Arial Narrow",8,bold,false));
                Check(MxlFontResolver.IsOriginal(new("Arial Narrow",8,bold,false),face),"A different family or weight was silently used for Arial Narrow.");
            } catch(InvalidDataException ex) {
                Check(ex.Message.Contains("Install-Arial-Narrow.cmd",StringComparison.Ordinal),"Missing original font has no actionable installation message.");
            }
        }
        return Task.CompletedTask;
    }
    public static Task EmptyLocalizedCell() {
        var bytes=SyntheticMxl.Create();string text=Encoding.UTF8.GetString(bytes,16,bytes.Length-16);
        const string populated="{1,1,{\"#\",\"[Номенклатура]\"}}";
        Check(text.Contains(populated,StringComparison.Ordinal),"Missing synthetic localized cell.");
        byte[] Change(string record)=>bytes[..16].Concat(Encoding.UTF8.GetBytes(text.Replace(populated,record,StringComparison.Ordinal))).ToArray();
        var changed=Change("{1,0}");var doc=MxlDocument.Load(changed);
        Check(doc.Rows[0].Cells[0].Text==""&&MxlFilePreview.Render(changed).Png.Length>100,"A valid zero-entry localized string rejected the entire MXL.");
        bool rejected=false;try{MxlDocument.Load(Change("{1,0,{\"#\",\"hidden\"}}"));}catch(InvalidDataException){rejected=true;}
        Check(rejected,"An inconsistent localized record silently lost content.");return Task.CompletedTask;
    }
    public static Task SharedBordersSurviveFills() {
        // Empty synthetic cells isolate rasterized borders from text and embedded pictures.
        var bytes=SyntheticMxl.Create(borderRegression:true);string s=Encoding.UTF8.GetString(bytes,16,bytes.Length-16);
        s=System.Text.RegularExpressions.Regex.Replace(s,"\\{1,1,\\{\"#\",\"(?:[^\"]|\"\")*\"\\}\\}","{1,0}");
        var doc=MxlDocument.Load(bytes[..16].Concat(Encoding.UTF8.GetBytes(s)).ToArray());
        // Use the synthetic static-text format as a 1-pixel rectangular grid.
        // Real files have these attributes on individual cells; changing their source
        // formats through the brace serialization keeps this a parser-to-raster check.
        s=s.Replace("{17153,0,6,24,3}","{17183,0,1,1,1,1,6,24,3}",StringComparison.Ordinal);
        doc=MxlDocument.Load(bytes[..16].Concat(Encoding.UTF8.GetBytes(s)).ToArray());
        foreach(int dpi in new[]{203,300,406}) {
            var profile=new LabelProfile{Dpi=dpi,Language="WindowsDriver",WidthMm=100,HeightMm=75,MarginMm=1};
            var result=new MxlConverter().Convert(doc,profile,new Dictionary<string,string>(),previewOnly:true);
            var r=result.Raster;float margin=(float)(profile.MarginMm*dpi/25.4);
            double scale=Math.Min((r.Width-2*margin)/doc.WidthQuarterPoints,(r.Height-2*margin)/doc.HeightQuarterPoints);
            double ox=(r.Width-doc.WidthQuarterPoints*scale)/2,oy=(r.Height-doc.HeightQuarterPoints*scale)/2;
            // The white cell in row 9 has no border of its own; its fill must preserve
            // the bottom edge of the merged cell immediately above it.
            int y=(int)Math.Round(oy+doc.RowPositions[9]*scale);int start=(int)Math.Ceiling(ox+doc.ColumnPositions[4]*scale+3),end=(int)Math.Floor(ox+doc.ColumnPositions[5]*scale-3);
            for(int x=start;x<end;x++)Check(Enumerable.Range(Math.Max(0,y-1),3).Any(py=>r.Black(x,py)),"Shared thin border erased at "+dpi+" dpi, x="+x);
        }
        return Task.CompletedTask;
    }
    public static Task DottedBordersPreserveGaps() {
        var bytes=SyntheticMxl.Create(borderRegression:true);string source=Encoding.UTF8.GetString(bytes,16,bytes.Length-16);
        source=System.Text.RegularExpressions.Regex.Replace(source,"\\{1,1,\\{\"#\",\"(?:[^\"]|\"\")*\"\\}\\}","{1,0}");
        source=source.Replace("{17153,0,6,24,3}","{17183,0,1,1,1,1,6,24,3}",StringComparison.Ordinal);
        source=source.Replace("{3,\"QRкод1\",{2,1,0},\"EAN13_Доп_0_ОБР_У0\",{2,2,0},","{1,",StringComparison.Ordinal);
        MxlDocument Document(int style)=>MxlDocument.Load(bytes[..16].Concat(Encoding.UTF8.GetBytes(source.Replace("{4,0,{0},1,1,0,","{4,0,{0},"+style+",1,0,",StringComparison.Ordinal))).ToArray());
        var doc=Document(2);
        foreach(int dpi in new[]{203,300,406})foreach(bool preview in new[]{false,true}) {
            var profile=new LabelProfile{Dpi=dpi,Language="WindowsDriver",WidthMm=100,HeightMm=75,MarginMm=1};
            var result=new MxlConverter().Convert(doc,profile,new Dictionary<string,string>(),previewOnly:preview);
            var raster=result.Raster;double margin=profile.MarginMm*dpi/25.4;
            double scale=Math.Min((raster.Width-2*margin)/doc.WidthQuarterPoints,(raster.Height-2*margin)/doc.HeightQuarterPoints);
            double ox=(raster.Width-doc.WidthQuarterPoints*scale)/2,oy=(raster.Height-doc.HeightQuarterPoints*scale)/2;
            int y=(int)Math.Round(oy+doc.RowPositions[8]*scale);
            int left=(int)Math.Ceiling(ox+doc.ColumnPositions[4]*scale+4),right=(int)Math.Floor(ox+doc.ColumnPositions[9]*scale-4);
            int black=Enumerable.Range(left,right-left).Count(x=>Enumerable.Range(y-1,3).Any(py=>raster.Black(x,py)));
            Check(black>0&&(double)black/(right-left)<0.75,"A dotted MXL border vanished or became solid at "+dpi+" dpi, preview="+preview);
        }
        bool rejected=false;
        try{new MxlConverter().Convert(Document(99),new LabelProfile{Dpi=203,Language="WindowsDriver"},new Dictionary<string,string>(),previewOnly:true);}
        catch(InvalidDataException ex){rejected=ex.Message.Contains("99",StringComparison.Ordinal)&&ex.Message.Contains("строка",StringComparison.Ordinal);}
        Check(rejected,"An unknown line kind lost its numeric/position diagnostic or was silently approximated.");
        return Task.CompletedTask;
    }
}
