using PackLabelling.Contracts;
using PackLabelling.Labels;

namespace PackLabelling.WinForms;

internal sealed class CustomFieldsForm:Form {
    private readonly DataGridView _grid=new(){Dock=DockStyle.Fill,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,Font=Theme.Font(17),RowTemplate={Height=40},ColumnHeadersHeight=44,RowHeadersVisible=true};
    private readonly Label _status=Theme.Label("",16);
    private readonly IReadOnlyDictionary<string,string> _data;
    internal Dictionary<string,string> Result {get;private set;}=[];
    internal CustomFieldsForm(IReadOnlyDictionary<string,string> definitions,IReadOnlyDictionary<string,string>? data=null) {
        _data=data??new Dictionary<string,string>();Text="Пользовательские подстановки · ERP и константы";
        AutoScaleMode=AutoScaleMode.None;ClientSize=new(1100,680);MinimumSize=new(900,560);StartPosition=FormStartPosition.CenterParent;BackColor=Theme.Canvas;
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new(12)};
        layout.RowStyles.Add(new(SizeType.Absolute,76));layout.RowStyles.Add(new(SizeType.Percent,100));layout.RowStyles.Add(new(SizeType.Absolute,72));layout.RowStyles.Add(new(SizeType.Absolute,64));
        var help=Theme.Label("Имя: Описание. Шаблон: {ProductCategory} — {ProductMark}, линия 12. Поля — в фигурных скобках, остальное — постоянный текст. Можно ссылаться на другие пользовательские поля. {{ и }} — буквальные скобки.",17);help.Dock=DockStyle.Fill;layout.Controls.Add(help,0,0);
        _grid.Columns.Add("name","Имя пользовательского поля");_grid.Columns[0].FillWeight=60;
        _grid.Columns.Add("template","Шаблон из полей ERP и констант");_grid.Columns[1].FillWeight=140;
        _grid.Columns.Add(new DataGridViewTextBoxColumn{Name="value",HeaderText="Значение для выбранного артикула",ReadOnly=true});
        foreach(var pair in definitions)_grid.Rows.Add(pair.Key,pair.Value,"");
        layout.Controls.Add(_grid,0,1);_status.Dock=DockStyle.Fill;layout.Controls.Add(_status,0,2);
        var footer=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft};
        var cancel=Theme.Button("ОТМЕНА");var apply=Theme.Button("ПРИМЕНИТЬ");var preview=Theme.Button("ПРОВЕРИТЬ");
        foreach(var button in new[]{cancel,apply,preview}){button.Width=200;footer.Controls.Add(button);}
        cancel.Click+=(_,_)=>{DialogResult=DialogResult.Cancel;Close();};CancelButton=cancel;
        preview.Click+=(_,_)=>ValidateRows(false);apply.Click+=(_,_)=>ValidateRows(true);
        layout.Controls.Add(footer,0,3);Controls.Add(layout);ValidateRows(false);
    }
    private void ValidateRows(bool apply) {
        try {
            if(!_grid.EndEdit())throw new InvalidDataException("Завершите редактирование поля.");
            var fields=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(DataGridViewRow row in _grid.Rows) {
                if(row.IsNewRow)continue;
                string name=(Convert.ToString(row.Cells[0].Value)??"").Trim(),template=Convert.ToString(row.Cells[1].Value)??"";
                if(!fields.TryAdd(name,template))throw new InvalidDataException("Имя поля повторяется: "+name);
            }
            SubstitutionFields.Validate(fields);var result=SubstitutionFields.Evaluate(fields,_data,preview:true);
            foreach(DataGridViewRow row in _grid.Rows)if(!row.IsNewRow)row.Cells[2].Value=result.Fields.GetValueOrDefault((Convert.ToString(row.Cells[0].Value)??"").Trim());
            _status.Text=result.Missing.Length>0?"В выбранных данных нет полей: "+string.Join(", ",result.Missing)+". В предпросмотре показано [?]; для печати эти поля должны быть заполнены.":"Подстановки проверены. Новые коды не создаются, данные ERP не изменяются.";
            if(apply){Result=fields;DialogResult=DialogResult.OK;Close();}
        } catch(Exception ex){_status.Text=ex.Message;}
    }
    internal void CheckEditing() {
        _grid.Rows.Add("ОписаниеДляПроверки","{ProductCategory} / линия 12","");ValidateRows(false);
        if(!_status.Text.Contains("проверены",StringComparison.Ordinal)&&!_status.Text.Contains("нет полей",StringComparison.Ordinal))throw new InvalidOperationException("Custom fields editor failed validation.");
        foreach(var size in new[]{new Size(900,560),new Size(1100,680)}){ClientSize=size;PerformLayout();LayoutAudit.Check(Controls[0]);}
    }
}
