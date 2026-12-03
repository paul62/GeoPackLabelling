using PackLabelling.Contracts;
using PackLabelling.Labels;
namespace PackLabelling.WinForms;

internal sealed partial class ComputedFieldsPanel:UserControl {
    private Dictionary<string,string> _definitions=[];
    private IReadOnlyDictionary<string,string> _data=new Dictionary<string,string>();
    private string? _selected;private bool _loading;
    internal event Action? Changed;
    internal Dictionary<string,string> Definitions=>new(_definitions,StringComparer.Ordinal);
    public ComputedFieldsPanel() {
        InitializeComponent();
        _list.CurrentCellChanged+=(_,_)=>{if(!_loading&&_list.CurrentRow?.Tag is string name)SelectDefinition(name);};
        _name.TextChanged+=(_,_)=>Commit();_expression.TextChanged+=(_,_)=>Commit();
        _insertField.Click+=(_,_)=>{if(_fields.SelectedItem is not string field||_selected is null)return;_expression.SelectedText="{"+field+"}";_expression.Focus();};
        _add.Click+=(_,_)=>{string name="Поле";for(int n=1;_definitions.ContainsKey(name);n++)name="Поле"+n;_definitions.Add(name,"");RefreshRows(name);Changed?.Invoke();};
        _remove.Click+=(_,_)=>{if(_selected is null)return;var copy=Definitions;copy.Remove(_selected);try{SubstitutionFields.Validate(copy);_definitions=copy;RefreshRows(null);Changed?.Invoke();}catch(Exception ex){_error.Text=ex.Message;}};
    }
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
