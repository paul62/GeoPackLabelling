using System.Text.Json;
using PackLabelling.Contracts;
using PackLabelling.Labels;
using ZXing;
using ZXing.Common;
using ZXing.QrCode.Internal;

internal static class QrCorrectionChecks {
    private static void Check(bool ok,string text){if(!ok)throw new Exception(text);}
    public static Task FinalRasterLevels() {
        var document=MxlDocument.Load(LabelChecks.Source());var values=LabelChecks.Values();
        foreach(int dpi in new[]{203,300,406}) {
            var hashes=new HashSet<string>(StringComparer.Ordinal);
            foreach(string level in new[]{"L","M","Q","H"}) {
                var profile=LabelChecks.Profile(dpi,"WindowsDriver");profile.QrErrorCorrection=level;
                var rendered=new MxlConverter().Convert(document,profile,values);var r=rendered.Raster;
                byte[] rgb=new byte[r.Width*r.Height*3];
                for(int y=0;y<r.Height;y++)for(int x=0;x<r.Width;x++) {
                    byte color=r.Black(x,y)?(byte)0:(byte)255;int i=(y*r.Width+x)*3;rgb[i]=rgb[i+1]=rgb[i+2]=color;
                }
                var decoded=new BarcodeReaderGeneric{AutoRotate=true,Options=new DecodingOptions{TryHarder=true,PossibleFormats=[BarcodeFormat.QR_CODE]}}
                    .Decode(rgb,r.Width,r.Height,RGBLuminanceSource.BitmapFormat.RGB24);
                Check(decoded?.Text==values["УникКод"],"QR payload changed or became unreadable at "+dpi+" DPI / "+level+".");
                var metadata=decoded!.ResultMetadata;
                Check(metadata is not null&&metadata.TryGetValue(ResultMetadataType.ERROR_CORRECTION_LEVEL,out var actual)&&actual?.ToString()==level,
                    "Selected QR protection was not encoded into the final print raster: "+dpi+" / "+level+".");
                CheckOccupiedArea(document,profile,r,values["УникКод"],level);
                hashes.Add(LabelIdentity.Hash(rendered.Png));
            }
            Check(hashes.Count==4,"All QR protection levels produced the same raster.");
        }
        return Task.CompletedTask;
    }
    private static void CheckOccupiedArea(MxlDocument doc,LabelProfile profile,MonochromeRaster raster,string payload,string level) {
        var drawing=doc.Drawings.Single(d=>d.Id==doc.NamedItems.Single(n=>n.Name=="QRкод1").DrawingId);
        float margin=(float)(profile.MarginMm*profile.Dpi/25.4);
        float scale=(float)Math.Min((raster.Width-2*margin)/doc.WidthQuarterPoints,(raster.Height-2*margin)/doc.HeightQuarterPoints);
        float ox=(float)((raster.Width-doc.WidthQuarterPoints*scale)/2),oy=(float)((raster.Height-doc.HeightQuarterPoints*scale)/2);
        float left=ox+(float)(doc.ColumnPositions[drawing.BeginColumn]+drawing.BeginColumnOffset)*scale;
        float right=ox+(float)(doc.ColumnPositions[drawing.EndColumn]+drawing.EndColumnOffset)*scale;
        float top=oy+(float)(doc.RowPositions[drawing.BeginRow]+drawing.BeginRowOffset)*scale;
        float bottom=oy+(float)(doc.RowPositions[drawing.EndRow]+drawing.EndRowOffset)*scale;
        int minX=int.MaxValue,minY=int.MaxValue,maxX=-1,maxY=-1;
        for(int y=(int)Math.Ceiling(top);y<(int)Math.Floor(bottom);y++)for(int x=(int)Math.Ceiling(left);x<(int)Math.Floor(right);x++)if(raster.Black(x,y)) {
            minX=Math.Min(minX,x);maxX=Math.Max(maxX,x);minY=Math.Min(minY,y);maxY=Math.Max(maxY,y);
        }
        var hints=new Dictionary<EncodeHintType,object>{{EncodeHintType.MARGIN,4},{EncodeHintType.CHARACTER_SET,"UTF-8"},
            {EncodeHintType.ERROR_CORRECTION,level switch{"L"=>ErrorCorrectionLevel.L,"M"=>ErrorCorrectionLevel.M,"Q"=>ErrorCorrectionLevel.Q,_=>ErrorCorrectionLevel.H}}};
        int modules=new MultiFormatWriter().encode(payload,BarcodeFormat.QR_CODE,0,0,hints).Width;
        double side=Math.Min(right-left,bottom-top),ink=side*(modules-8)/modules;
        Check(maxX>=minX&&Math.Abs((maxX-minX+1)-ink)<=2&&Math.Abs((maxY-minY+1)-ink)<=2,
            "QR retained extra blank space beyond its four-module quiet zone at "+profile.Dpi+" DPI / "+level+".");
        Check(Math.Abs((minX+maxX+1)/2d-(left+right)/2)<=1&&Math.Abs((minY+maxY+1)/2d-(top+bottom)/2)<=1,
            "QR moved away from the center of its original MXL area.");
    }
    public static Task LegacyAndInvalidValues() {
        var old=JsonSerializer.Deserialize<LabelProfile>("{\"Dpi\":203,\"Language\":\"WindowsDriver\"}")!;
        Check(old.QrErrorCorrection=="M","Old profiles lost their previously fixed M protection.");old.Validate();
        foreach(string? invalid in new string?[]{null,"","m","High","X"}) {
            old.QrErrorCorrection=invalid!;bool rejected=false;
            try{old.Validate();}catch(InvalidDataException ex){rejected=ex.Message.Contains("QR",StringComparison.Ordinal);}
            Check(rejected,"Invalid QR protection was silently replaced with a different level.");
        }
        return Task.CompletedTask;
    }
}
