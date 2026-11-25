using PackLabelling.Labels;

namespace PackLabelling.WinForms;

internal sealed class MxlBindingCanvas:Control {
    private Bitmap? _image,_original;
    private float _zoom=1;
    private PointF _offset;
    private Point? _drag;
    private int _rotation,_manualRotation;
    internal bool HasImage=>_image is not null;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal IReadOnlyList<MxlBindingTarget> Targets {get;set;}=[];
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal MxlBindingTarget? Selected {get;set;}
    internal event Action<MxlBindingTarget>? TargetSelected;
    internal MxlBindingCanvas() {
        DoubleBuffered=true;BackColor=Theme.PreviewCanvas;TabStop=true;
        SetStyle(ControlStyles.ResizeRedraw,true);
    }
    internal void ShowImage(byte[] png) {
        using var stream=new MemoryStream(png);using var source=Image.FromStream(stream);
        _original?.Dispose();_original=new Bitmap(source);RefreshOrientation(force:true);
    }
    internal void Rotate(){_manualRotation=(_manualRotation+90)%360;_zoom=1;_offset=PointF.Empty;RefreshOrientation();}
    internal void ClearImage(){_image?.Dispose();_original?.Dispose();_image=_original=null;Invalidate();}
    protected override void OnResize(EventArgs e){base.OnResize(e);RefreshOrientation();}
    private void RefreshOrientation(bool force=false) {
        if(_original is not {} source)return;
        int width=Math.Max(1,Width-24),height=Math.Max(1,Height-24);
        float straight=Math.Min(width/(float)source.Width,height/(float)source.Height);
        float turned=Math.Min(width/(float)source.Height,height/(float)source.Width);
        int rotation=(_manualRotation+(turned>straight?90:0))%360;
        if(!force&&rotation==_rotation)return;
        _rotation=rotation;
        var next=new Bitmap(source);
        if(rotation!=0)next.RotateFlip(rotation switch{90=>RotateFlipType.Rotate90FlipNone,180=>RotateFlipType.Rotate180FlipNone,_=>RotateFlipType.Rotate270FlipNone});
        _image?.Dispose();_image=next;Invalidate();
    }
    private RectangleF ImageBounds {
        get {
            if(_image is null)return RectangleF.Empty;
            float scale=Math.Min(Math.Max(1,Width-24)/(float)_image.Width,Math.Max(1,Height-24)/(float)_image.Height)*_zoom;
            float w=_image.Width*scale,h=_image.Height*scale;
            return new((Width-w)/2+_offset.X,(Height-h)/2+_offset.Y,w,h);
        }
    }
    private RectangleF BoundsFor(MxlBindingTarget target) {
        var page=ImageBounds;
        var (left,top,right,bottom)=_rotation switch{90=>(1-target.Bottom,target.Left,1-target.Top,target.Right),180=>(1-target.Right,1-target.Bottom,1-target.Left,1-target.Top),270=>(target.Top,1-target.Right,target.Bottom,1-target.Left),_=>(target.Left,target.Top,target.Right,target.Bottom)};
        return RectangleF.FromLTRB(page.Left+(float)left*page.Width,page.Top+(float)top*page.Height,page.Left+(float)right*page.Width,page.Top+(float)bottom*page.Height);
    }
    protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e);if(_image is null)return;
        e.Graphics.DrawImage(_image,ImageBounds);
        using var outline=new Pen(Theme.Green,1);
        foreach(var target in Targets) {var r=BoundsFor(target);e.Graphics.DrawRectangle(outline,r.X,r.Y,r.Width,r.Height);}
        if(Selected is {} selected) {
            using var fill=new SolidBrush(Color.FromArgb(45,Theme.Blue));using var pen=new Pen(Theme.Blue,3);
            foreach(var target in Targets.Where(t=>t==selected||selected.Kind==MxlBindingKind.Parameter&&t.Kind==selected.Kind&&t.Name==selected.Name)) {
                var r=BoundsFor(target);e.Graphics.FillRectangle(fill,r);e.Graphics.DrawRectangle(pen,r.X,r.Y,r.Width,r.Height);
            }
        }
    }
    protected override void OnMouseDown(MouseEventArgs e) {
        base.OnMouseDown(e);Focus();
        if(e.Button is MouseButtons.Right or MouseButtons.Middle){_drag=e.Location;Capture=true;return;}
        if(e.Button!=MouseButtons.Left)return;
        var hits=Targets.Where(t=>BoundsFor(t).Contains(e.Location)).OrderBy(t=>(t.Right-t.Left)*(t.Bottom-t.Top)).ToArray();
        if(hits.Length==0)return;
        // Repeated clicks cycle through overlapping named areas and parameters.
        int current=Array.IndexOf(hits,Selected);Selected=hits[(current+1)%hits.Length];
        TargetSelected?.Invoke(Selected);Invalidate();
    }
    protected override void OnMouseMove(MouseEventArgs e) {
        base.OnMouseMove(e);if(_drag is not {} previous)return;
        _offset=new(_offset.X+e.X-previous.X,_offset.Y+e.Y-previous.Y);_drag=e.Location;Invalidate();
    }
    protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);_drag=null;Capture=false;}
    protected override void OnMouseWheel(MouseEventArgs e) {
        base.OnMouseWheel(e);if(_image is null)return;
        var before=ImageBounds;float x=(e.X-before.X)/before.Width,y=(e.Y-before.Y)/before.Height;
        _zoom=Math.Clamp(_zoom*(e.Delta>0?1.25f:0.8f),1,8);
        if(_zoom==1)_offset=PointF.Empty;
        else {var after=ImageBounds;_offset=new(_offset.X+e.X-after.X-x*after.Width,_offset.Y+e.Y-after.Y-y*after.Height);}
        Invalidate();
    }
    protected override void OnMouseDoubleClick(MouseEventArgs e){base.OnMouseDoubleClick(e);_zoom=1;_offset=PointF.Empty;Invalidate();}
    internal void CheckTargetSelection() {
        foreach(var target in Targets) {
            var area=BoundsFor(target);var point=new Point((int)(area.Left+area.Width/2),(int)(area.Top+area.Height/2));
            for(int i=0;i<=Targets.Count;i++) {
                OnMouseDown(new(MouseButtons.Left,1,point.X,point.Y,0));
                if(Selected==target)break;
            }
            if(Selected!=target)throw new InvalidOperationException("Visual MXL target cannot be selected: "+target.Name);
        }
    }
    protected override void Dispose(bool disposing){if(disposing){_image?.Dispose();_original?.Dispose();}base.Dispose(disposing);}
}
