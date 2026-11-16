using PackLabelling.Labels;
using PackLabelling.Contracts;
namespace PackLabelling.WinForms;

internal sealed class PreviewCodeEditor : Form {
    private readonly Panel _rows=new(){AutoScroll=true};
    private readonly Label _intro=Theme.Label("Отметьте тип кода для каждой области и создайте образцы одной кнопкой. Можно ввести значения вручную. Пустое значение использует данные артикула / исходный рисунок. QR: 27 символов; защита берётся из профиля / ERP.",17),_status=Theme.Label("",17);
    private readonly Button _apply=Theme.Button("ПРИМЕНИТЬ"),_cancel=Theme.Button("ЗАКРЫТЬ"),_clear=Theme.Button("ОЧИСТИТЬ"),_generate=Theme.Button("СГЕНЕРИРОВАТЬ ОТМЕЧЕННОЕ");
    private readonly List<(Label Name,CheckBox[] Types,TextBox Value)> _entries=[];
    private PreviewCode[] _result=[];
    private readonly string? _qrPrefix;
    internal PreviewCode[] Result=>_result;
    public PreviewCodeEditor(PreviewCode[] codes,ArticlePreviewData? data=null) {
        if(data?.Fields.GetValueOrDefault("QRSiteAddress") is {Length:>0} site&&data.Fields.GetValueOrDefault("QRManufacturer") is {Length:>0} manufacturer)_qrPrefix=site+manufacturer;
        Text="Штрихкоды и QR для просмотра";AutoScaleMode=AutoScaleMode.None;BackColor=Theme.Canvas;StartPosition=FormStartPosition.CenterParent;
        ClientSize=new(900,650);MinimumSize=new(760,520);MinimizeBox=false;
        foreach(var code in codes) {
            var name=Theme.Label(code.Name,18);
            var types=new[]{new CheckBox{Text="QR",Tag="Qr"},new CheckBox{Text="EAN-13",Tag="Ean13"},new CheckBox{Text="Code 128",Tag="Code128"}};
            foreach(var type in types) {
                type.Font=Theme.Font(18);type.Checked=Equals(type.Tag,code.Symbology);
                type.CheckedChanged+=(_,_)=>{if(type.Checked)foreach(var other in types.Where(t=>t!=type))other.Checked=false;};
            }
            var value=new TextBox{Font=Theme.Font(18),Multiline=true,ScrollBars=ScrollBars.Vertical,MaxLength=4096,Text=code.Value,WordWrap=true};
            _entries.Add((name,types,value));_rows.Controls.AddRange([name,..types,value]);
        }
        _apply.Click+=(_,_)=>Apply();_cancel.Click+=(_,_)=>{DialogResult=DialogResult.Cancel;Close();};CancelButton=_cancel;
        _clear.Click+=(_,_)=>{foreach(var row in _entries)row.Value.Clear();_status.Text="После применения восстановятся данные артикула / исходные рисунки.";};
        _generate.Font=Theme.Font(17);_generate.Click+=(_,_)=>Generate();
        Controls.AddRange([_intro,_rows,_status,_clear,_apply,_cancel,_generate]);
        if(codes.Length==0){_status.Text="В макете нет именованных рисунков для кодов. Укажите имена областей в MXL и привязки в профиле печати.";_apply.Enabled=false;}
        _rows.ClientSizeChanged+=(_,_)=>PerformLayout();
    }
    private static string Symbology(CheckBox[] types)=>types.FirstOrDefault(t=>t.Checked)?.Tag as string??"";
    private void Generate() {
        try {
            int count=0;
            foreach(var row in _entries) {
                string type=Symbology(row.Types);if(type.Length==0)continue;
                row.Value.Text=MxlCodePreview.Generate(type,_qrPrefix);count++;
            }
            _status.Text=count==0?"Отметьте, какие коды сгенерировать.":$"Создано образцов: {count}. Производственные коды не изменены.";
        } catch(Exception ex){_status.Text=ex.Message;}
    }
    private void Apply() {
        try {
            var result=_entries.Where(r=>r.Value.Text.Length>0&&Symbology(r.Types).Length>0).Select(r=>new PreviewCode(r.Name.Text,Symbology(r.Types),r.Value.Text)).ToArray();
            foreach(var code in result)MxlCodePreview.Validate(code);
            _result=result;DialogResult=DialogResult.OK;Close();
        } catch(Exception ex){_status.Text=ex.Message;}
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);if(_rows is null)return;int w=ClientSize.Width,h=ClientSize.Height;
        _intro.SetBounds(12,8,w-24,96);_generate.SetBounds(12,112,w-24,48);_rows.SetBounds(12,168,w-24,Math.Max(1,h-328));
        _status.SetBounds(12,h-152,w-24,64);int button=(w-40)/3;
        _clear.SetBounds(12,h-76,button,56);_apply.SetBounds(20+button,h-76,button,56);_cancel.SetBounds(28+2*button,h-76,button,56);
        int y=8,width=Math.Max(1,_rows.ClientSize.Width-24);var scroll=_rows.AutoScrollPosition;
        foreach(var row in _entries) {
            row.Name.SetBounds(8+scroll.X,y+scroll.Y,width,32);y+=40;
            int choiceWidth=width/3;
            for(int i=0;i<row.Types.Length;i++)row.Types[i].SetBounds(8+scroll.X+i*choiceWidth,y+scroll.Y,choiceWidth,36);
            y+=44;
            row.Value.SetBounds(8+scroll.X,y+scroll.Y,width,60);y+=68;
            y+=16;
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
    internal void CheckGeneration() {
        if(_entries.Count<2)return;
        foreach(var row in _entries){foreach(var type in row.Types)type.Checked=false;row.Value.Clear();}
        _entries[0].Types[0].Checked=true;Generate();
        if(_entries[0].Value.Text.Length!=QrRules.Length||_entries.Skip(1).Any(r=>r.Value.Text.Length!=0))
            throw new InvalidOperationException("Sample generator changed an unselected code.");
        _entries[0].Types[1].Checked=true;
        if(_entries[0].Types[0].Checked)throw new InvalidOperationException("One drawing selected two barcode types.");
        _entries[1].Types[2].Checked=true;Generate();
        MxlCodePreview.Validate(new("EAN","Ean13",_entries[0].Value.Text));
        MxlCodePreview.Validate(new("Code128","Code128",_entries[1].Value.Text));
        _entries[1].Types[2].Checked=false;Apply();
        if(Result.Length!=1||Result[0].Name!=_entries[0].Name.Text)throw new InvalidOperationException("An unchecked code did not return to article data.");
    }
}
