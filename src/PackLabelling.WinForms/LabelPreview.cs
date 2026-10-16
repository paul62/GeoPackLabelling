using System.ComponentModel;
using System.Drawing.Drawing2D;
using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

// Only displays the exact PNG sent by the equipment service; no barcode generation here.
internal sealed class LabelPreview : Control {
    private Bitmap? _image;
    private string _message="Нет данных изделия";
    private string _details="";
    public LabelPreview(UnitKind kind) {DoubleBuffered=true;BackColor=Color.White;}
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public LabelPreviewData? Preview {get;private set;}
    public void Clear(string message) {
        Preview=null;_details="";_message=message;
        var old=_image;_image=null;old?.Dispose();Invalidate();
    }
    public void ShowPreview(LabelPreviewData data) {
        if(data.Png.Length==0 || data.Png.Length>2*1024*1024 || data.Width<=0 || data.Height<=0 ||
           (long)data.Width*data.Height>8_000_000)throw new InvalidDataException("Некорректный размер PNG.");
        using var stream=new MemoryStream(data.Png,false);
        using var loaded=Image.FromStream(stream,true,true);
        if(loaded.Width!=data.Width || loaded.Height!=data.Height)throw new InvalidDataException("Размер PNG не соответствует растру.");
        var next=new Bitmap(loaded); // Own a detached image, not the pipe buffer or input stream.
        var previous=_image;_image=next;previous?.Dispose();
        Preview=data;
        _message="";
        _details=$"{data.Width} × {data.Height} px · {data.Dpi} dpi · поворот {data.Rotation}°"+
            (data.Warnings.Length>0?" · "+string.Join("; ",data.Warnings):"");
        Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e);
        var g=e.Graphics;
        if(_image is null) {
            using var brush=new SolidBrush(Theme.Muted);
            using var messageFont=Theme.Font(16);
            var rect=ClientRectangle;rect.Inflate(-12,-12);
            g.DrawString(_message,messageFont,brush,rect);return;
        }
        const int footer=44;
        var area=new Rectangle(8,8,Math.Max(1,Width-16),Math.Max(1,Height-footer-16));
        double scale=Math.Min((double)area.Width/_image.Width,(double)area.Height/_image.Height);
        int w=Math.Max(1,(int)Math.Round(_image.Width*scale)),h=Math.Max(1,(int)Math.Round(_image.Height*scale));
        var box=new Rectangle(area.X+(area.Width-w)/2,area.Y+(area.Height-h)/2,w,h);
        g.InterpolationMode=InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode=PixelOffsetMode.Half;
        g.DrawImage(_image,box);
        using var pen=new Pen(Theme.Edge);g.DrawRectangle(pen,box);
        using var text=new SolidBrush(Theme.Muted);
        using var font=Theme.Font(13);
        g.DrawString(_details,font,text,new RectangleF(8,Height-footer,Math.Max(1,Width-16),footer));
    }
    protected override void Dispose(bool disposing) {if(disposing)_image?.Dispose();base.Dispose(disposing);}
}
