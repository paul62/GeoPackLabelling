namespace PackLabelling.WinForms;

internal sealed class MarkingCheckBox : CheckBox {
    private static readonly Font CaptionFont=Theme.Font(14);
    private bool? _requestedChecked;
    private bool _disablePending;
    internal bool Pending=>_requestedChecked.HasValue||_disablePending;
    internal bool RequestInFlight=>_requestedChecked.HasValue;
    internal void ObserveMode(bool markingEnabled,bool disablePending=false) {
        if(_disablePending!=disablePending) {
            _disablePending=disablePending;
            AccessibleDescription=disablePending?"Маркировка отключится после завершения текущего задания.":"Без маркировки";
            Invalidate();
        }
        Checked=_requestedChecked??(disablePending||!markingEnabled);
    }
    internal bool BeginChange() {
        if(RequestInFlight)throw new InvalidOperationException("Переключение уже ожидает подтверждения.");
        _requestedChecked=!Checked;Checked=_requestedChecked.Value;
        AccessibleDescription="Ожидание подтверждения переключения маркировки от службы.";Invalidate();
        return !Checked;
    }
    internal void EndChange(bool markingEnabled,bool disablePending=false) {
        _requestedChecked=null;
        ObserveMode(markingEnabled,disablePending);
        AccessibleDescription=disablePending?"Маркировка отключится после завершения текущего задания.":"Без маркировки";
        Invalidate();
    }
    public MarkingCheckBox() {
        Text="Без\nмаркировки";AutoCheck=false;AutoSize=false;Font=CaptionFont;
        Cursor=Cursors.Hand;ForeColor=Theme.Ink;BackColor=Theme.Widget;
        AccessibleRole=AccessibleRole.CheckButton;
        SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint,true);
    }
    protected override void OnPaint(PaintEventArgs e) {
        e.Graphics.Clear(BackColor);
        string caption=RequestInFlight?"Ждём\nответ":_disablePending?"После\nцикла":Text;
        const int inset=3,gap=3;
        int textHeight=Font.Height*(caption.Contains('\n')?2:1);
        int glyph=Math.Clamp(Height-2*inset-gap-textHeight,12,28);
        var box=new Rectangle((Width-glyph)/2,inset,glyph,glyph);
        var state=Checked?ButtonState.Checked:ButtonState.Normal;if(!Enabled||RequestInFlight)state|=ButtonState.Inactive;
        ControlPaint.DrawCheckBox(e.Graphics,box,state);
        int captionTop=box.Bottom+gap;
        TextRenderer.DrawText(e.Graphics,caption,Font,new Rectangle(0,captionTop,Width,Math.Max(1,Height-captionTop-inset)),Enabled?ForeColor:Theme.Muted,
            TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
        if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(e.Graphics,Rectangle.Inflate(ClientRectangle,-1,-1));
    }
    internal static void CheckPendingDisplay() {
        using var box=new MarkingCheckBox{Size=new(124,76)};
        box.ObserveMode(true);
        if(box.BeginChange()||!box.Checked||!box.Pending)throw new InvalidOperationException("Disable click did not show its requested state immediately.");
        box.ObserveMode(true);if(!box.Checked)throw new InvalidOperationException("An old polling snapshot cleared a pending disable click.");
        box.EndChange(false);
        if(!box.Checked||box.Pending||!box.BeginChange()||box.Checked)throw new InvalidOperationException("A confirmed disable cannot be switched back on.");
        box.ObserveMode(false);if(box.Checked)throw new InvalidOperationException("An old polling snapshot restored a pending enable click.");
        box.EndChange(true);box.BeginChange();box.EndChange(true);
        if(box.Checked||box.Pending)throw new InvalidOperationException("Rejected mode was displayed as confirmed.");
        box.BeginChange();box.EndChange(true,disablePending:true);
        if(!box.Checked||!box.Pending)throw new InvalidOperationException("A queued disable was lost after the first click.");
        box.ObserveMode(false);
        if(!box.Checked||box.Pending)throw new InvalidOperationException("A queued disable stayed pending after the cycle.");

    }
}
