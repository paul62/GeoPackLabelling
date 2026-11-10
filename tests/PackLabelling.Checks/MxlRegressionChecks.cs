using System.Text;
using PackLabelling.Labels;

internal static class MxlRegressionChecks {
    private static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    public static Task OriginalNarrowOrInstallationMessage() {
        foreach(bool bold in new[]{false,true}) {
            try {
                using var face=MxlFontResolver.Resolve(new("Arial Narrow",8,bold,false));
                Check(face.FamilyName.Equals("Arial Narrow",StringComparison.OrdinalIgnoreCase)&&face.IsBold==bold,"A different family or weight was silently used for Arial Narrow.");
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
}
