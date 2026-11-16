using System.Drawing.Drawing2D;
using System.Drawing.Printing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using PackLabelling.Contracts;
using PackLabelling.Labels;
namespace PackLabelling.WinForms;

internal sealed class PreviewPrinting : IDisposable {
    private readonly Bitmap _image;
    private readonly RectangleF _inkInches;
    public float WidthInches {get;}
    public float HeightInches {get;}
    public PreviewPrinting(LabelPreviewImage preview,int dpi) {
        if(dpi is not (203 or 300 or 406))throw new InvalidDataException("Укажите разрешение растра: 203, 300 или 406 dpi.");
        byte[] png=preview.Png??throw new InvalidDataException("Нет изображения для печати.");
        if(png.Length>LabelIdentity.MaximumPngBytes||LabelIdentity.Hash(png)!=preview.Info.PngSha256)throw new InvalidDataException("Изображение для печати повреждено.");
        using var stream=new MemoryStream(png,false);using var source=Image.FromStream(stream,true,true);
        if(source.Width!=preview.Info.Width||source.Height!=preview.Info.Height||(long)source.Width*source.Height>8000000)throw new InvalidDataException("Размер изображения для печати не совпадает.");
        _image=new Bitmap(source);WidthInches=(float)source.Width/dpi;HeightInches=(float)source.Height/dpi;
        _inkInches=InkBounds(_image,dpi);
    }
    public PrintDocument CreateDocument(string caption) {
        var document=new PrintDocument{DocumentName="PackLabelling — "+caption,OriginAtMargins=false,PrintController=new StandardPrintController()};
        document.DefaultPageSettings.Margins=new Margins(0,0,0,0);
        // Preserve the selected driver's media and orientation. A synthetic custom
        // PaperSize can be rejected by label drivers before a spool job is created.
        document.PrintPage+=(_,e)=> {
            ValidatePage(e.PageSettings);
            Draw(e.Graphics??throw new InvalidOperationException("Windows не предоставила поверхность печати."),e.PageSettings.PrintableArea.X,e.PageSettings.PrintableArea.Y);e.HasMorePages=false;
        };
        return document;
    }
    internal void ValidatePage(PageSettings page)=>PreviewPrintGeometry.Validate(new(WidthInches,HeightInches),_inkInches,page.Bounds,page.PrintableArea);
    internal void Draw(Graphics graphics,float hardMarginX=0,float hardMarginY=0) {
        var saved=graphics.Save();
        try {
            graphics.PageUnit=GraphicsUnit.Inch;graphics.PageScale=1;
            graphics.TranslateTransform(-hardMarginX/100,-hardMarginY/100);
            graphics.InterpolationMode=InterpolationMode.NearestNeighbor;graphics.PixelOffsetMode=PixelOffsetMode.Half;
            graphics.DrawImage(_image,new RectangleF(0,0,WidthInches,HeightInches),new RectangleF(0,0,_image.Width,_image.Height),GraphicsUnit.Pixel);
        } finally{graphics.Restore(saved);}
    }
    private static RectangleF InkBounds(Bitmap image,int dpi) {
        int left=image.Width,top=image.Height,right=-1,bottom=-1;
        var data=image.LockBits(new(0,0,image.Width,image.Height),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
        try {
            var row=new int[image.Width];
            for(int y=0;y<image.Height;y++) {
                Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),row,0,row.Length);
                for(int x=0;x<row.Length;x++)if((row[x]&0x00ffffff)!=0x00ffffff&&(row[x]&unchecked((int)0xff000000))!=0) {
                    left=Math.Min(left,x);right=Math.Max(right,x);top=Math.Min(top,y);bottom=y;
                }
            }
        } finally{image.UnlockBits(data);}
        return right<0?RectangleF.Empty:new(left/(float)dpi,top/(float)dpi,(right-left+1)/(float)dpi,(bottom-top+1)/(float)dpi);
    }
    public void Dispose()=>_image.Dispose();
}
