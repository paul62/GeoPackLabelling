using System.Text;
using System.Text.RegularExpressions;
using PackLabelling.Labels;

internal static class MxlNativePictureChecks {
    private static void Check(bool value,string text){if(!value)throw new Exception(text);}
    public static Task PhysicalSizeAndProduction() {
        var bytes=SyntheticMxl.Create();
        string body=Regex.Replace(Encoding.UTF8.GetString(bytes,16,bytes.Length-16),"\\{1,1,\\{\"#\",\"(?:[^\"]|\"\")*\"\\}\\}","{1,0}");
        body=body.Replace(",3,3,2,0}",",3,3,0,0}",StringComparison.Ordinal);
        var doc=MxlDocument.Load(bytes[..16].Concat(Encoding.UTF8.GetBytes(body)).ToArray());
        Check(doc.Drawings.Single(d=>d.Id==3).SizeMode==0,"Synthetic real-size picture was not selected.");
        foreach(int dpi in new[]{203,300,406})foreach(int sourceDpi in new[]{96,120,300}) {
            var profile=new LabelProfile{Dpi=dpi,PictureDpi=sourceDpi,WidthMm=100,HeightMm=75,MarginMm=1,Language="WindowsDriver"};
            var result=new MxlConverter().Convert(doc,profile,new Dictionary<string,string>(),previewOnly:true);
            Check(!result.Warnings.Any(w=>w.Contains("пропорционально",StringComparison.Ordinal)),"Real-size picture still uses proportional preview fallback.");
            var raster=result.Raster;var d=doc.Drawings.Single(x=>x.Id==3);
            double scale=result.Scale*dpi/288,ox=(raster.Width-doc.WidthQuarterPoints*scale)/2,oy=(raster.Height-doc.HeightQuarterPoints*scale)/2;
            int left=(int)Math.Ceiling(ox+(doc.ColumnPositions[d.BeginColumn]+d.BeginColumnOffset)*scale);
            int right=(int)Math.Floor(ox+(doc.ColumnPositions[d.EndColumn]+d.EndColumnOffset)*scale);
            int top=(int)Math.Ceiling(oy+(doc.RowPositions[d.BeginRow]+d.BeginRowOffset)*scale);
            int bottom=(int)Math.Floor(oy+(doc.RowPositions[d.EndRow]+d.EndRowOffset)*scale);
            var ink=new List<(int X,int Y)>();
            for(int y=top;y<bottom;y++)for(int x=left;x<right;x++)if(raster.Black(x,y))ink.Add((x,y));
            Check(ink.Count>0,"Real-size picture disappeared.");
            // The neutral 32px picture has a 28px ink box (including its 2px pen).
            double expected=28d*dpi/sourceDpi*result.Scale;
            Check(Math.Abs(ink.Max(p=>p.X)-ink.Min(p=>p.X)+1-expected)<=2,"Source density changed the printer resolution or stretched the native picture at "+dpi+" / "+sourceDpi+" DPI.");
            Check(Math.Abs((ink.Min(p=>p.X)+ink.Max(p=>p.X))/2d-(left+right)/2d)<=2,"Real-size picture lost centered placement.");
            profile.Barcodes=new(){["QRкод1"]=new(){Symbology="Qr",Field="Qr"},["EAN13_Доп_0_ОБР_У0"]=new(){Symbology="Ean13",Field="Ean"}};
            var print=new MxlConverter().Convert(doc,profile,new Dictionary<string,string>{{"Qr",new string('A',27)},{"Ean","4601234567893"}});
            Check(print.Raster.Data.SequenceEqual(result.Raster.Data)==false&&print.Png.Length>0,"Production still rejects a static real-size picture.");
        }
        foreach(int bad in new[]{0,71,1201}) {
            bool rejected=false;try{new LabelProfile{Dpi=203,Language="WindowsDriver",PictureDpi=bad}.Validate();}catch(InvalidDataException){rejected=true;}
            Check(rejected,"Invalid source-pixel density was accepted.");
        }
        return Task.CompletedTask;
    }
}
