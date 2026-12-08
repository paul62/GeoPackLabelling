using System.Buffers.Binary;
using System.Text.Json;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;
using PackLabelling.Labels;
using SkiaSharp;

namespace PackLabelling.Service;

internal sealed class PreviewPrintService(EquipmentOptions options,RuntimeState state) {
    internal PreviewPrinterChoice[] Choices()=>options.Markers.Where(IsConfigured).Select(marker=>new PreviewPrinterChoice(
        marker.Id,$"{Caption(marker.Id)} · {(marker.Transport=="WindowsDriver"?marker.WindowsPrinterName:marker.Host)}")).ToArray();

    internal async Task PrintAsync(MarkerId id,LabelPreviewImage image,CancellationToken ct) {
        if(options.Simulation)throw new InvalidOperationException("Печать в режиме имитации отключена.");
        var marker=options.Markers.SingleOrDefault(m=>m.Id==id&&IsConfigured(m))
            ??throw new InvalidOperationException("Принтер не настроен.");
        int sourceDpi=image.Info.Dpi;
        var png=image.Png;
        if(sourceDpi is not (203 or 300 or 406)||png is not {Length:>=24 and <=LabelIdentity.MaximumPngBytes}||
            !png.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10})||LabelIdentity.Hash(png)!=image.Info.PngSha256)
            throw new InvalidDataException("Изображение этикетки повреждено.");
        int sourceWidth=BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16,4));
        int sourceHeight=BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20,4));
        if(sourceWidth!=image.Info.Width||sourceHeight!=image.Info.Height||sourceWidth<1||sourceHeight<1||(long)sourceWidth*sourceHeight>8_000_000)
            throw new InvalidDataException("Неверный размер этикетки.");

        bool windows=marker.Transport=="WindowsDriver";
        var profile=windows?null:await ReadRawProfileAsync(marker,ct);
        int targetDpi=windows?marker.WindowsDpi:profile!.Dpi;
        var bytes=windows&&sourceDpi==targetDpi?png:await Task.Run(
            ()=>Encode(png,sourceWidth,sourceHeight,sourceDpi,targetDpi,profile?.Language,ct),ct);
        using var idle=state.BeginPreviewPrint();
        IPrinterTransport transport=marker.Transport switch {
            "WindowsDriver"=>new WindowsGdiPrinterTransport(marker),
            "Tcp"=>new TcpPrinterTransport(marker),
            "Ftp"=>new FtpPrinterTransport(marker),
            _=>throw new InvalidDataException("Неизвестный тип принтера.")
        };
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(marker.SendTimeoutMs);
        await transport.SendAsync(bytes,Guid.NewGuid(),windows?image.Info.WindowsMedia:null,timeout.Token);
    }

    private async Task<LabelProfile> ReadRawProfileAsync(MarkerOptions marker,CancellationToken ct) {
        async Task<LabelProfile?> ReadAsync(string name) {
            string? json=options.MxlProfiles.GetValueOrDefault(name);
            string root=TemplateStorage.Resolve(options,AppContext.BaseDirectory);
            string file=Path.GetFullPath(Path.Combine(root,name));
            if(json is null&&file.StartsWith(Path.TrimEndingDirectorySeparator(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&
                File.Exists(file)&&new FileInfo(file).Length<=65536)json=await File.ReadAllTextAsync(file,ct);
            return json is null?null:JsonSerializer.Deserialize<LabelProfile>(json,WireJson.Options);
        }
        static bool usable(LabelProfile? profile)=>profile?.Language is ("Fingerprint" or "ZSim")&&profile.Dpi is (203 or 300 or 406);
        if(marker.MxlProfileFile.Length>0&&await ReadAsync(marker.MxlProfileFile) is {} configured&&usable(configured))return configured;
        var candidates=new Dictionary<(string Language,int Dpi),LabelProfile>();
        var names=options.ErpArticles.Templates.Values.Select(t=>marker.Id==MarkerId.Roll?t.RollProfile:t.PalletProfile)
            .Where(name=>!string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach(string name in names)
            if(await ReadAsync(name) is {} profile&&usable(profile))candidates.TryAdd((profile.Language,profile.Dpi),profile);
        if(candidates.Count==1)return candidates.Values.Single();
        throw new InvalidOperationException("Укажите язык и DPI этого принтера в профиле печати.");
    }

    private static byte[] Encode(byte[] png,int sourceWidth,int sourceHeight,int sourceDpi,int targetDpi,string? language,CancellationToken ct) {
        using var source=SKBitmap.Decode(png)??throw new InvalidDataException("Изображение этикетки повреждено.");
        if(source.Width!=sourceWidth||source.Height!=sourceHeight)throw new InvalidDataException("Неверный размер изображения.");
        int width=(int)Math.Round((double)sourceWidth*targetDpi/sourceDpi);
        int height=(int)Math.Round((double)sourceHeight*targetDpi/sourceDpi);
        if(width is <1 or >8192||height is <1 or >16384||(long)width*height>8_000_000)
            throw new InvalidDataException("Изображение слишком большое для выбранного принтера.");
        if(language is null) {
            using var resized=new SKBitmap(width,height);
            using var canvas=new SKCanvas(resized);
            canvas.Clear(SKColors.White);
            canvas.DrawBitmap(source,new SKRect(0,0,width,height));
            using var output=resized.Encode(SKEncodedImageFormat.Png,100);
            return output.ToArray();
        }
        int stride=(width+7)/8;
        var bits=new byte[stride*height];
        for(int y=0;y<height;y++) {
            ct.ThrowIfCancellationRequested();
            for(int x=0;x<width;x++) {
                var pixel=source.GetPixel(x*sourceWidth/width,y*sourceHeight/height);
                if(pixel.Alpha>=128&&pixel.Red+pixel.Green+pixel.Blue<384)
                    bits[y*stride+x/8]|=(byte)(0x80>>(x%8));
            }
        }
        return PrinterRaster.Encode(new(width,height,bits),language);
    }

    private static bool IsConfigured(MarkerOptions marker)=>!string.IsNullOrWhiteSpace(
        marker.Transport=="WindowsDriver"?marker.WindowsPrinterName:marker.Host);
    private static string Caption(MarkerId id)=>id switch {
        MarkerId.Roll=>"Рулон",MarkerId.PalletSide1=>"Поддон 1",_=>"Поддон 2"
    };
}
