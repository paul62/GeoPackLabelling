using PackLabelling.Labels;
namespace PackLabelling.WinForms;

internal sealed class PreviewCodeEditor : Form {
    private readonly Panel _rows=new(){AutoScroll=true};
    private readonly Label _intro=Theme.Label("Введите значения или создайте образцы. Пустое поле использует данные артикула / исходный рисунок. QR: 27 символов. Образцы не являются производственными кодами.",17),_status=Theme.Label("",17);
    private readonly Button _apply=Theme.Button("ПРИМЕНИТЬ"),_cancel=Theme.Button("ЗАКРЫТЬ"),_clear=Theme.Button("ОЧИСТИТЬ");
    private readonly List<(Label Name,ComboBox Type,TextBox Value,Button Generate)> _entries=[];
    private PreviewCode[] _result=[];
    internal PreviewCode[] Result=>_result;
    public PreviewCodeEditor(PreviewCode[] codes) {
        Text="Штрихкоды и QR для просмотра";AutoScaleMode=AutoScaleMode.None;BackColor=Theme.Canvas;StartPosition=FormStartPosition.CenterParent;
        ClientSize=new(900,650);MinimumSize=new(760,520);MinimizeBox=false;
        foreach(var code in codes) {
            var name=Theme.Label(code.Name,18);var type=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Font=Theme.Font(18)};
            type.Items.AddRange(["Выберите тип","QR · 27 символов","EAN-13","Code 128 / логистический"]);
            type.SelectedIndex=code.Symbology switch{"Qr"=>1,"Ean13"=>2,"Code128"=>3,_=>0};
            var value=new TextBox{Font=Theme.Font(18),Multiline=true,ScrollBars=ScrollBars.Vertical,MaxLength=4096,Text=code.Value,WordWrap=true};
            var generate=Theme.Button("СГЕНЕРИРОВАТЬ ОБРАЗЕЦ");generate.Font=Theme.Font(17);
            generate.Click+=(_,_)=>{try{value.Text=MxlCodePreview.Generate(Symbology(type));_status.Text="Создан образец для проверки; рабочие коды не изменены.";}catch(Exception ex){_status.Text=ex.Message;}};
            _entries.Add((name,type,value,generate));_rows.Controls.AddRange([name,type,value,generate]);
        }
        _apply.Click+=(_,_)=>Apply();_cancel.Click+=(_,_)=>{DialogResult=DialogResult.Cancel;Close();};CancelButton=_cancel;
        _clear.Click+=(_,_)=>{foreach(var row in _entries)row.Value.Clear();_status.Text="После применения восстановятся данные артикула / исходные рисунки.";};
        Controls.AddRange([_intro,_rows,_status,_clear,_apply,_cancel]);
        if(codes.Length==0){_status.Text="В макете нет именованных рисунков для кодов. Укажите имена областей в MXL и привязки в профиле печати.";_apply.Enabled=false;}
        _rows.ClientSizeChanged+=(_,_)=>PerformLayout();
    }
    private static string Symbology(ComboBox type)=>type.SelectedIndex switch{1=>"Qr",2=>"Ean13",3=>"Code128",_=>""};
    private void Apply() {
        try {
            var result=_entries.Where(r=>r.Value.Text.Length>0).Select(r=>new PreviewCode(r.Name.Text,Symbology(r.Type),r.Value.Text)).ToArray();
            foreach(var code in result)MxlCodePreview.Validate(code);
            _result=result;DialogResult=DialogResult.OK;Close();
        } catch(Exception ex){_status.Text=ex.Message;}
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);if(_rows is null)return;int w=ClientSize.Width,h=ClientSize.Height;
        _intro.SetBounds(12,8,w-24,76);_rows.SetBounds(12,92,w-24,Math.Max(1,h-252));
        _status.SetBounds(12,h-152,w-24,64);int button=(w-40)/3;
        _clear.SetBounds(12,h-76,button,56);_apply.SetBounds(20+button,h-76,button,56);_cancel.SetBounds(28+2*button,h-76,button,56);
        int y=8,width=Math.Max(1,_rows.ClientSize.Width-24);var scroll=_rows.AutoScrollPosition;
        foreach(var row in _entries) {
            row.Name.SetBounds(8+scroll.X,y+scroll.Y,width,32);y+=40;
            row.Type.SetBounds(8+scroll.X,y+scroll.Y,width,36);y+=44;
            row.Value.SetBounds(8+scroll.X,y+scroll.Y,width,60);y+=68;
            row.Generate.SetBounds(8+scroll.X,y+scroll.Y,width,48);y+=64;
        }
        _rows.AutoScrollMinSize=new(0,y);
    }
    internal void CheckLayout() {
        PerformLayout();var controls=Controls.Cast<Control>().ToArray();
        for(int i=0;i<controls.Length;i++) {
            if(!ClientRectangle.Contains(controls[i].Bounds))throw new InvalidOperationException("Code editor control clipped.");
            for(int j=i+1;j<controls.Length;j++)if(controls[i].Bounds.IntersectsWith(controls[j].Bounds))throw new InvalidOperationException("Code editor controls overlap.");
        }
        var rows=_rows.Controls.Cast<Control>().ToArray();
        for(int i=0;i<rows.Length;i++) {
            var rect=rows[i].Bounds;rect.Offset(-_rows.AutoScrollPosition.X,-_rows.AutoScrollPosition.Y);
            if(rect.Left<0||rect.Right>_rows.ClientSize.Width||rect.Top<0||rect.Bottom>_rows.AutoScrollMinSize.Height)throw new InvalidOperationException("Code editor row clipped.");
            for(int j=i+1;j<rows.Length;j++)if(rows[i].Bounds.IntersectsWith(rows[j].Bounds))throw new InvalidOperationException("Code editor rows overlap.");
        }
    }
}
