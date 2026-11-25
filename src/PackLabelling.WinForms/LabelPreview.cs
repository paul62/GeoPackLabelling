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
    public bool AutoRotateToFit {get;set;}
    private int _viewTurns;
    internal int ViewRotation=>_viewTurns*90;
    internal void RotateView(){_viewTurns=(_viewTurns+1)%4;Invalidate();}
    internal void ResetView(){_viewTurns=0;Invalidate();}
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
        if(_image is null){string message=Compact&&FileCaption is null?(_kind==UnitKind.Roll?"100 × 75 мм":"150 × 100 мм")+"\n"+_message:_message;
            TextRenderer.DrawText(g,message,font,area,Theme.Muted,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.WordBreak);return;}
        double normal=Math.Min((double)area.Width/_image.Width,(double)area.Height/_image.Height);
        double turned=Math.Min((double)area.Width/_image.Height,(double)area.Height/_image.Width);
        int turns=(_viewTurns+(AutoRotateToFit&&turned>normal+0.000001?1:0))%4;
        bool swap=turns%2!=0;
        double scale=swap?turned:normal;
        int w=Math.Max(1,(int)((swap?_image.Height:_image.Width)*scale)),h=Math.Max(1,(int)((swap?_image.Width:_image.Height)*scale));
        var paper=new Rectangle(area.X+(area.Width-w)/2,area.Y+(area.Height-h)/2,w,h);
        // Nearest-neighbour reduction skips source rows/columns completely: a
        // one-pixel cell border can vanish at a particular window size.
        g.InterpolationMode=scale<1?InterpolationMode.HighQualityBicubic:InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode=PixelOffsetMode.Half;
        using var attributes=new System.Drawing.Imaging.ImageAttributes();
        attributes.SetWrapMode(WrapMode.TileFlipXY);
        var saved=g.Save();
        try {
            if(turns!=0) {
                // Rotate the screen drawing only. The frozen PNG and print
                // dimensions retain the orientation configured in the profile.
                g.TranslateTransform(turns is 1 or 2?paper.Right:paper.Left,turns is 2 or 3?paper.Bottom:paper.Top);g.RotateTransform(turns*90);
                g.DrawImage(_image,new Rectangle(0,0,swap?paper.Height:paper.Width,swap?paper.Width:paper.Height),0,0,_image.Width,_image.Height,GraphicsUnit.Pixel,attributes);
            } else g.DrawImage(_image,paper,0,0,_image.Width,_image.Height,GraphicsUnit.Pixel,attributes);
        } finally{g.Restore(saved);}
        using var pen=new Pen(Theme.Edge);g.DrawRectangle(pen,paper);
    }
    internal static void CheckReducedBorders(string screenshot) {
        CheckAutomaticOrientation();
        CheckManualOrientation();
        // Exercise this control's actual OnPaint path, rather than just checking
        // its interpolation setting. Odd source coordinates reveal skipped pixels.
        foreach(var size in new[]{new Size(180,140),new Size(310,220),new Size(420,300),new Size(860,610)}) {
            using var view=new LabelPreview(UnitKind.Roll){Compact=true,Size=size};
            view._image=new Bitmap(1000,700);
            using(var graphics=Graphics.FromImage(view._image)) {
                graphics.Clear(Color.White);
                using var line=new Pen(Color.Black,1);
                foreach(int x in new[]{101,203,397,601,803,899})graphics.DrawLine(line,x,0,x,699);
                foreach(int y in new[]{97,199,303,499,603})graphics.DrawLine(line,0,y,999,y);
            }
            using var result=new Bitmap(size.Width,size.Height);
            view.DrawToBitmap(result,new Rectangle(Point.Empty,size));
            double scale=Math.Min((size.Width-2)/1000d,(size.Height-2)/700d);
            int w=Math.Max(1,(int)(1000*scale)),h=Math.Max(1,(int)(700*scale));
            int ox=1+(size.Width-2-w)/2,oy=1+(size.Height-2-h)/2;
            bool Ink(int x,int y)=>result.GetPixel(x,y).R<245;
            foreach(int sourceX in new[]{101,203,397,601,803,899}) {
                int x=ox+(int)Math.Round((sourceX+0.5)*w/1000d),y=oy+(int)(h*0.61);
                if(!Enumerable.Range(x-2,5).Any(px=>Ink(px,y)))throw new InvalidOperationException("A thin vertical preview border disappeared at "+size+", x="+sourceX);
            }
            foreach(int sourceY in new[]{97,199,303,499,603}) {
                int y=oy+(int)Math.Round((sourceY+0.5)*h/700d),x=ox+(int)(w*0.53);
                if(!Enumerable.Range(y-2,5).Any(py=>Ink(x,py)))throw new InvalidOperationException("A thin horizontal preview border disappeared at "+size+", y="+sourceY);
            }
            result.Save(screenshot+"."+size.Width+"x"+size.Height+".png",System.Drawing.Imaging.ImageFormat.Png);
        }
    }
    private static void CheckAutomaticOrientation() {
        foreach(var size in new[]{new Size(640,360),new Size(360,640)}) {
            using var view=new LabelPreview(UnitKind.Pallet){Compact=true,AutoRotateToFit=true,Size=size};
            view._image=new Bitmap(80,160);
            using(var graphics=Graphics.FromImage(view._image)){graphics.Clear(Color.White);graphics.FillRectangle(Brushes.Black,0,0,20,40);}
            using var output=new Bitmap(size.Width,size.Height);view.DrawToBitmap(output,new Rectangle(Point.Empty,size));
            bool rotate=size.Width>size.Height;
            double scale=Math.Min((size.Width-2)/(rotate?160d:80d),(size.Height-2)/(rotate?80d:160d));
            int w=(int)((rotate?160:80)*scale),h=(int)((rotate?80:160)*scale),ox=1+(size.Width-2-w)/2,oy=1+(size.Height-2-h)/2;
            int blackX=ox+(int)(w*(rotate?0.9:0.1)),blackY=oy+(int)(h*0.1);
            int whiteX=ox+(int)(w*(rotate?0.1:0.9));
            if(output.GetPixel(blackX,blackY).R>50||output.GetPixel(whiteX,blackY).R<240)
                throw new InvalidOperationException("Automatic preview orientation did not maximize the paper or rotated it incorrectly.");
            if(view._image.Width!=80||view._image.Height!=160||view._image.GetPixel(5,5).R!=0)
                throw new InvalidOperationException("Screen rotation mutated the source image used for printing.");
        }
    }
    private static void CheckManualOrientation() {
        using var view=new LabelPreview(UnitKind.Roll){Compact=true,Size=new(360,640)};
        view._image=new Bitmap(160,80);
        using(var graphics=Graphics.FromImage(view._image)){graphics.Clear(Color.White);graphics.FillRectangle(Brushes.Black,0,0,40,20);}
        for(int turns=0;turns<4;turns++) {
            using var output=new Bitmap(view.Width,view.Height);view.DrawToBitmap(output,view.ClientRectangle);
            bool swap=turns%2!=0;
            double scale=Math.Min((view.Width-2)/(swap?80d:160d),(view.Height-2)/(swap?160d:80d));
            int w=(int)((swap?80:160)*scale),h=(int)((swap?160:80)*scale);
            int x=1+(view.Width-2-w)/2+(int)(w*(turns is 1 or 2?0.9:0.1));
            int y=1+(view.Height-2-h)/2+(int)(h*(turns is 2 or 3?0.9:0.1));
            if(output.GetPixel(x,y).R>50||view.ViewRotation!=turns*90)
                throw new InvalidOperationException("Manual preview rotation lost the label orientation.");
            view.RotateView();
        }
        if(view.ViewRotation!=0||view._image.Width!=160||view._image.Height!=80||view._image.GetPixel(5,5).R!=0)
            throw new InvalidOperationException("Manual rotation changed the source label used for printing.");
    }
    protected override void Dispose(bool disposing){if(disposing){_generation++;_image?.Dispose();_image=null;}base.Dispose(disposing);}
}

