using System.ComponentModel;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using PackLabelling.Contracts;
using ZXing;
using ZXing.Common;
namespace PackLabelling.WinForms;
internal sealed class LabelPreview : Control {
    private readonly UnitKind _kind;
    private UnitData? _unit;
    private Bitmap? _barcode;
    private int _barcodeWidth,_barcodeHeight;
    public LabelPreview(UnitKind kind){_kind=kind;DoubleBuffered=true;BackColor=Color.White;}
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public UnitData? Unit {
        get=>_unit;
        set{if(_unit==value)return;_unit=value;_barcode?.Dispose();_barcode=null;Invalidate();}
    }
    protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e);var g=e.Graphics;
        double ratio=_kind==UnitKind.Roll?100d/75:150d/100;
        int w=Math.Min(Width-2,(int)((Height-2)*ratio)),h=(int)(w/ratio);
        if(w<40||h<30)return;
        var paper=new Rectangle((Width-w)/2,(Height-h)/2,w,h);
        using var pen=new Pen(Theme.Edge);g.DrawRectangle(pen,paper);
        if(_unit is null)return;
        float zoom=w/(_kind==UnitKind.Roll?200f:300f),pad=12*zoom;
        using var ink=new SolidBrush(Theme.Ink);
        using var title=Theme.Font((int)((_kind==UnitKind.Roll?20:22)*zoom),true);
        using var body=Theme.Font((int)((_kind==UnitKind.Roll?18:20)*zoom));
        string detail=_kind==UnitKind.Roll?$"{_unit.Product.Code} · {_unit.LengthMetres:0.###} м":$"{_unit.Product.Code} · {_unit.RollCount} рулона";
        g.DrawString((_kind==UnitKind.Roll?"Рулон ":"Поддон ")+_unit.Number,title,ink,paper.X+pad,paper.Y+16*zoom);
        g.DrawString(detail,body,ink,paper.X+pad,paper.Y+50*zoom);
        int bw=Math.Max(1,(int)(w-2*pad)),bh=Math.Max(1,(int)(44*zoom));
        if(_barcode is null||bw!=_barcodeWidth||bh!=_barcodeHeight) {
            _barcode?.Dispose();
            var writer=new BarcodeWriterPixelData{Format=BarcodeFormat.CODE_128,Options=new EncodingOptions{Width=bw,Height=bh,Margin=0,PureBarcode=true}};
            var data=writer.Write(_unit.Number);
            _barcode=new Bitmap(data.Width,data.Height,PixelFormat.Format32bppRgb);
            var bits=_barcode.LockBits(new Rectangle(0,0,data.Width,data.Height),ImageLockMode.WriteOnly,PixelFormat.Format32bppRgb);
            try{Marshal.Copy(data.Pixels,0,bits.Scan0,data.Pixels.Length);}finally{_barcode.UnlockBits(bits);}
            _barcodeWidth=bw;_barcodeHeight=bh;
        }
        g.DrawImage(_barcode,new Rectangle(paper.X+(int)pad,paper.Y+h-(int)(60*zoom),bw,bh));
    }
    protected override void Dispose(bool disposing){if(disposing)_barcode?.Dispose();base.Dispose(disposing);}
}
