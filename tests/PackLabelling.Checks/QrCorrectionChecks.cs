using System.Text.Json;
using PackLabelling.Contracts;
using PackLabelling.Labels;
using ZXing;
using ZXing.Common;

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
                hashes.Add(LabelIdentity.Hash(rendered.Png));
            }
            Check(hashes.Count==4,"All QR protection levels produced the same raster.");
        }
        return Task.CompletedTask;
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
