using PackLabelling.Contracts;
using PackLabelling.Labels;
namespace PackLabelling.WinForms;

internal sealed class ComputedFieldsPanel:UserControl {
    private readonly DataGridView _list=new(){Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,RowHeadersVisible=false,MultiSelect=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,Font=Theme.Font(15),RowTemplate={Height=36}};
    private readonly TextBox _name=new(){Dock=DockStyle.Fill,Font=Theme.Font(16),MaxLength=128},_expression=new(){Dock=DockStyle.Fill,Font=Theme.Font(16),Multiline=true,MaxLength=2048};
    private readonly ComboBox _fields=new(){Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,Font=Theme.Font(16)};
    private readonly Label _result=Theme.Label("",15),_error=Theme.Label("",14);
    private Dictionary<string,string> _definitions=[];
    private IReadOnlyDictionary<string,string> _data=new Dictionary<string,string>();
    private string? _selected;private bool _loading;
    internal event Action? Changed;
    internal Dictionary<string,string> Definitions=>new(_definitions,StringComparer.Ordinal);
    internal ComputedFieldsPanel() {
        Dock=DockStyle.Fill;BackColor=Theme.Canvas;
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=9,Padding=new(8)};
        foreach(var height in new[]{-1,42,24,36,24,78,42,38,36})layout.RowStyles.Add(new(height<0?SizeType.Percent:SizeType.Absolute,height<0?100:height));
        _list.Columns.Add("name","Название");_list.Columns.Add("expression","Выражение");_list.Columns.Add("value","Значение");layout.Controls.Add(_list,0,0);
        var actions=new FlowLayoutPanel{Dock=DockStyle.Fill};Button add=Small("Добавить"),remove=Small("Удалить");actions.Controls.AddRange([add,remove]);layout.Controls.Add(actions,0,1);
        layout.Controls.Add(Title("Название параметра"),0,2);layout.Controls.Add(_name,0,3);layout.Controls.Add(Title("Выражение"),0,4);layout.Controls.Add(_expression,0,5);
        var insert=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2};insert.ColumnStyles.Add(new(SizeType.Percent,100));insert.ColumnStyles.Add(new(SizeType.Absolute,144));
        var button=Small("Вставить {поле}");button.Dock=DockStyle.Fill;insert.Controls.Add(_fields,0,0);insert.Controls.Add(button,1,0);layout.Controls.Add(insert,0,6);
        _result.Dock=_error.Dock=DockStyle.Fill;_error.ForeColor=Theme.Red;layout.Controls.Add(_result,0,7);layout.Controls.Add(_error,0,8);Controls.Add(layout);
        _list.CurrentCellChanged+=(_,_)=>{if(!_loading&&_list.CurrentRow?.Tag is string name)SelectDefinition(name);};
        _name.TextChanged+=(_,_)=>Commit();_expression.TextChanged+=(_,_)=>Commit();
        button.Click+=(_,_)=>{if(_fields.SelectedItem is not string field||_selected is null)return;_expression.SelectedText="{"+field+"}";_expression.Focus();};
        add.Click+=(_,_)=>{string name="Поле";for(int n=1;_definitions.ContainsKey(name);n++)name="Поле"+n;_definitions.Add(name,"");RefreshRows(name);Changed?.Invoke();};
        remove.Click+=(_,_)=>{if(_selected is null)return;var copy=Definitions;copy.Remove(_selected);try{SubstitutionFields.Validate(copy);_definitions=copy;RefreshRows(null);Changed?.Invoke();}catch(Exception ex){_error.Text=ex.Message;}};
    }
    private static Label Title(string text){var label=Theme.Label(text,15);label.Dock=DockStyle.Fill;return label;}
    private static Button Small(string text){var button=Theme.Button(text);button.Font=Theme.Font(15);button.Size=new(112,34);return button;}
    internal void LoadDefinitions(IReadOnlyDictionary<string,string> definitions,IReadOnlyDictionary<string,string>? data=null){_definitions=new(definitions,StringComparer.Ordinal);_data=data??new Dictionary<string,string>();RefreshRows(_selected);}
    internal void SetData(IReadOnlyDictionary<string,string>? data){_data=data??new Dictionary<string,string>();RefreshRows(_selected);}
    private void RefreshRows(string? selected) {
        _loading=true;try {
            var values=SubstitutionFields.Evaluate(_definitions,_data,preview:true).Fields;
            _list.Rows.Clear();foreach(var pair in _definitions){int i=_list.Rows.Add(pair.Key,pair.Value,values.GetValueOrDefault(pair.Key,"—"));_list.Rows[i].Tag=pair.Key;if(pair.Key==selected)_list.CurrentCell=_list.Rows[i].Cells[0];}
            _fields.Items.Clear();_fields.Items.AddRange(ArticleFields.All.Select(f=>f.Name).Concat(["BatchNumber","BatchDate","BATCH","BATCH_DATE","BATCH_DATE_SHORT"]).Concat(_data.Keys).Concat(_definitions.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Cast<object>().ToArray());if(_fields.Items.Count>0)_fields.SelectedIndex=0;
        }finally{_loading=false;}
        SelectDefinition(selected is not null&&_definitions.ContainsKey(selected)?selected:_definitions.Keys.FirstOrDefault());
    }
    private void SelectDefinition(string? name){_loading=true;try{_selected=name;_name.Text=name??"";_expression.Text=name is null?"":_definitions[name];_name.Enabled=_expression.Enabled=name is not null;ShowResult();}finally{_loading=false;}}
    private void Commit() {
        if(_loading||_selected is null)return;
        try {
            string name=_name.Text.Trim();var copy=Definitions;copy.Remove(_selected);if(!copy.TryAdd(name,_expression.Text))throw new InvalidDataException("Имя поля повторяется: "+name);
            SubstitutionFields.Validate(copy);_definitions=copy;_selected=name;_error.Text="";
            _loading=true;try{var row=_list.CurrentRow;if(row is not null){row.Tag=name;row.Cells[0].Value=name;row.Cells[1].Value=_expression.Text;}}finally{_loading=false;}
            ShowResult();Changed?.Invoke();
        }catch(Exception ex){_error.Text=ex.Message;}
    }
    private void ShowResult(){var values=SubstitutionFields.Evaluate(_definitions,_data,preview:true).Fields;_result.Text=_selected is null?"":values.GetValueOrDefault(_selected,"—");foreach(DataGridViewRow row in _list.Rows)row.Cells[2].Value=values.GetValueOrDefault((string)row.Tag!,"—");}
    internal void ValidateDefinitions(){if(!string.IsNullOrEmpty(_error.Text))throw new InvalidDataException(_error.Text);SubstitutionFields.Validate(_definitions);}
    internal void CheckEditing(){LoadDefinitions(new Dictionary<string,string>{{"Описание","{ProductCategory} / линия 12"}},new Dictionary<string,string>{{"ProductCategory","Плёнка"}});if(_result.Text!="Плёнка / линия 12")throw new InvalidOperationException("Computed result lost article values.");_expression.Text="{ProductCategory} / 42";if(Definitions["Описание"]!="{ProductCategory} / 42"||_result.Text!="Плёнка / 42")throw new InvalidOperationException("Computed expression did not refresh.");}
}
