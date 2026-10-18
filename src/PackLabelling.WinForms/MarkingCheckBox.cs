namespace PackLabelling.WinForms;

internal sealed class MarkingCheckBox : CheckBox {
    public MarkingCheckBox() {
        Text="Без\nмаркировки";AutoCheck=false;AutoSize=false;Font=Theme.Font(16);
        Cursor=Cursors.Hand;ForeColor=Theme.Ink;BackColor=Theme.Widget;
        AccessibleRole=AccessibleRole.CheckButton;
        SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint,true);
    }
    protected override void OnPaint(PaintEventArgs e) {
        e.Graphics.Clear(BackColor);
        var box=new Rectangle((Width-28)/2,4,28,28);
        var state=Checked?ButtonState.Checked:ButtonState.Normal;if(!Enabled)state|=ButtonState.Inactive;
        ControlPaint.DrawCheckBox(e.Graphics,box,state);
        TextRenderer.DrawText(e.Graphics,Text,Font,new Rectangle(0,36,Width,Height-36),Enabled?ForeColor:Theme.Muted,
            TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
        if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(e.Graphics,Rectangle.Inflate(ClientRectangle,-1,-1));
    }
}
