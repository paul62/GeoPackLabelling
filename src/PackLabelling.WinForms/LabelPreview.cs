using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Drawing.Drawing2D;
using PackLabelling.Contracts;
namespace PackLabelling.WinForms;
internal sealed class LabelPreview : Control {
    private LabelPreviewImage? _preview;
    private Bitmap? _image;
    private string _message="Нет изображения";
    private long _generation;
    private readonly UnitKind _kind;
    public LabelPreview(UnitKind kind){_kind=kind;DoubleBuffered=true;BackColor=Color.White;}
    [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Compact {get;set;}
    [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? FileCaption {get;set;}
    protected override void OnSizeChanged(EventArgs e){base.OnSizeChanged(e);Theme.Round(this);}
    [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public LabelPreviewImage? Preview=>_preview;
    public async void ShowPreview(LabelPreviewImage? preview,string? message=null) {
        message??="Нет изображения";
        if(_preview?.Info.JobId==preview?.Info.JobId && _preview?.Info.PngSha256==preview?.Info.PngSha256 && _message==message)return;
        long generation=++_generation;_preview=preview;_message=message;
        _image?.Dispose();_image=null;Invalidate();
        if(preview?.Png is null){if(preview is not null)_message="Для этого задания нет MXL-изображения";return;}
        try {
            Bitmap image=await Task.Run(()=> {
                byte[] bytes=preview.Png!;
                if(bytes.Length<24 || bytes.Length>LabelIdentity.MaximumPngBytes || preview.Info.Width<1 || preview.Info.Height<1 || (long)preview.Info.Width*preview.Info.Height>8000000 ||
                    System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16,4))!=preview.Info.Width ||
                    System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20,4))!=preview.Info.Height || LabelIdentity.Hash(bytes)!=preview.Info.PngSha256)throw new InvalidDataException("Контрольная сумма PNG не совпадает.");
                using var stream=new MemoryStream(bytes,false);
                using var source=Image.FromStream(stream,true,true);
                if(source.Width!=preview.Info.Width || source.Height!=preview.Info.Height || (long)source.Width*source.Height>8000000)
                    throw new InvalidDataException("Размер изображения не совпадает с заданием.");
                return new Bitmap(source);
            });
            if(IsDisposed || generation!=_generation){image.Dispose();return;}
            _image=image;Invalidate();
        } catch(Exception ex) when(ex is ArgumentException or IOException or ExternalException or OutOfMemoryException) {
            if(!IsDisposed && generation==_generation){_message="Изображение недоступно: "+ex.Message;Invalidate();}
        }
    }
    protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e);var g=e.Graphics;
        using var font=Theme.Font(16);using var ink=new SolidBrush(Theme.Muted);
        string caption=FileCaption??(_preview is null?"":$"{DisplayNames.Marker(_preview.Info.Marker)} · № {_preview.Info.UnitNumber}");
        if(_preview?.Info.Warnings.Length>0)caption+=" · есть замечания";
        if(!Compact)g.DrawString(caption,font,ink,new RectangleF(8,4,Math.Max(1,Width-16),42));
        AccessibleDescription=caption;
        using var outline=Theme.Outline(new(0,0,Width-1,Height-1));using var frame=new Pen(Theme.Edge);g.DrawPath(frame,outline);
        var area=Compact?new Rectangle(1,1,Math.Max(1,Width-2),Math.Max(1,Height-2)):new Rectangle(8,48,Math.Max(1,Width-16),Math.Max(1,Height-56));
        if(_image is null){string message=Compact?(_kind==UnitKind.Roll?"100 × 75 мм":"150 × 100 мм")+"\n"+_message:_message;
            TextRenderer.DrawText(g,message,font,area,Theme.Muted,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.WordBreak);return;}
        double scale=Math.Min((double)area.Width/_image.Width,(double)area.Height/_image.Height);
        int w=Math.Max(1,(int)(_image.Width*scale)),h=Math.Max(1,(int)(_image.Height*scale));
        var paper=new Rectangle(area.X+(area.Width-w)/2,area.Y+(area.Height-h)/2,w,h);
        g.InterpolationMode=InterpolationMode.NearestNeighbor;g.PixelOffsetMode=PixelOffsetMode.Half;
        g.DrawImage(_image,paper,0,0,_image.Width,_image.Height,GraphicsUnit.Pixel);
        using var pen=new Pen(Theme.Edge);g.DrawRectangle(pen,paper);
    }
    protected override void Dispose(bool disposing){if(disposing){_generation++;_image?.Dispose();_image=null;}base.Dispose(disposing);}
}

