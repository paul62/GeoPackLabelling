using System.Drawing.Drawing2D;
using System.Drawing.Printing;
using PackLabelling.Contracts;
namespace PackLabelling.WinForms;

internal sealed class PreviewPrinting : IDisposable {
    private readonly Bitmap _image;
    public float WidthInches {get;}
    public float HeightInches {get;}
    public PreviewPrinting(LabelPreviewImage preview,int dpi) {
        if(dpi is not (203 or 300 or 406))throw new InvalidDataException("Укажите разрешение растра: 203, 300 или 406 dpi.");
        byte[] png=preview.Png??throw new InvalidDataException("Нет изображения для печати.");
        if(png.Length>LabelIdentity.MaximumPngBytes||LabelIdentity.Hash(png)!=preview.Info.PngSha256)throw new InvalidDataException("Изображение для печати повреждено.");
        using var stream=new MemoryStream(png,false);using var source=Image.FromStream(stream,true,true);
        if(source.Width!=preview.Info.Width||source.Height!=preview.Info.Height||(long)source.Width*source.Height>8000000)throw new InvalidDataException("Размер изображения для печати не совпадает.");
        _image=new Bitmap(source);WidthInches=(float)source.Width/dpi;HeightInches=(float)source.Height/dpi;
    }
    public PrintDocument CreateDocument(string caption) {
        var document=new PrintDocument{DocumentName="PackLabelling — "+caption,OriginAtMargins=false};
        document.DefaultPageSettings.Margins=new Margins(0,0,0,0);
        document.DefaultPageSettings.Landscape=false;
        document.DefaultPageSettings.PaperSize=new PaperSize("Этикетка",(int)Math.Ceiling(WidthInches*100),(int)Math.Ceiling(HeightInches*100));
        document.PrintPage+=(_,e)=> {
            var area=e.PageSettings.PrintableArea;
            if(area.Width+0.1f<WidthInches*100||area.Height+0.1f<HeightInches*100)
                throw new InvalidOperationException("Этикетка не помещается в печатную область выбранной бумаги. Выберите подходящий размер в свойствах принтера.");
            Draw(e.Graphics??throw new InvalidOperationException("Windows не предоставила поверхность печати."));e.HasMorePages=false;
        };
        return document;
    }
    internal void Draw(Graphics graphics) {
        var saved=graphics.Save();
        try {
            graphics.PageUnit=GraphicsUnit.Inch;graphics.PageScale=1;
            graphics.InterpolationMode=InterpolationMode.NearestNeighbor;graphics.PixelOffsetMode=PixelOffsetMode.Half;
            graphics.DrawImage(_image,new RectangleF(0,0,WidthInches,HeightInches),new RectangleF(0,0,_image.Width,_image.Height),GraphicsUnit.Pixel);
        } finally{graphics.Restore(saved);}
    }
    public void Dispose()=>_image.Dispose();
}
