using System.Text;
using PackLabelling.Labels;
internal static class FilePreviewChecks {
    private static void Check(bool value,string message){if(!value)throw new Exception(message);}
    private static void Reject(byte[] bytes){try{PrnPreview.Decode(bytes);}catch(InvalidDataException){return;}throw new Exception("Unsupported PRN was presented as a complete preview.");}
    public static Task PrnRoundTrip() {
        foreach(var size in new[]{(1,1),(9,3),(800,259),(203,101)}) {
            int stride=(size.Item1+7)/8;var data=new byte[stride*size.Item2];
            for(int y=0;y<size.Item2;y++)for(int x=0;x<size.Item1;x++)if(y<129?x>size.Item1/2:(x+3*y)%11<3)data[y*stride+x/8]|=(byte)(0x80>>(x%8));
            var raster=new MonochromeRaster(size.Item1,size.Item2,data);
            foreach(string language in new[]{"Fingerprint","ZSim"}) {
                byte[] bytes=PrinterRaster.Encode(raster,language);var result=PrnPreview.Decode(bytes);
                Check(result.Language==language&&result.Raster.Width==raster.Width&&result.Raster.Height==raster.Height&&result.Raster.Data.SequenceEqual(data),"PRN preview changed pixels or orientation.");
                Check(result.Png().AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}),"PRN preview is not PNG.");
                Reject(bytes.Concat("PRINTFEED\r\n"u8.ToArray()).ToArray());
                Reject(bytes[..^1]);
            }
        }
        // Independent, literal 8 by 2 ZSim fixture: 10000001 / 01000010.
        var literal=PrnPreview.Decode("^XA^PW8^LL2^LH0,0^FO0,0^GFA,2,2,1,8142^FS^PQ1^XZ\r\n"u8.ToArray());
        Check(literal.Raster.Data.SequenceEqual(new byte[]{0x81,0x42}),"Fixed ZSim vector changed.");
        foreach(string text in new[]{"^XA^FO0,0^A0N,40,40^FDHELLO^FS^XZ","^XA^PW9999999999^LL2^LH0,0^FO0,0^GFA,2,2,1,8142^FS^PQ1^XZ","CLL\r\nPRPOS 0,0\r\nPRBUF 999\r\n","unknown"})Reject(Encoding.ASCII.GetBytes(text));
        Reject(new byte[PrnPreview.MaximumBytes+1]);return Task.CompletedTask;
    }
    public static Task MxlReadOnly() {
        byte[] bytes=LabelChecks.Source();byte[] copy=bytes.ToArray();
        var image=MxlFilePreview.Render(bytes);
        Check(image.Png.Length>100&&image.Raster.Width>0&&image.Raster.Height>0&&bytes.SequenceEqual(copy),"MXL file preview changed source bytes or produced no image.");
        using var stop=new CancellationTokenSource();stop.Cancel();bool cancelled=false;
        try{MxlFilePreview.Render(bytes,stop.Token);}catch(OperationCanceledException){cancelled=true;}
        Check(cancelled,"MXL preview ignored cancellation.");return Task.CompletedTask;
    }
}
