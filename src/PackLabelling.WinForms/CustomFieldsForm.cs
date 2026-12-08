namespace PackLabelling.WinForms;
internal sealed partial class CustomFieldsForm:Form {
    internal Dictionary<string,string>? Applied {get;private set;}
    public CustomFieldsForm() => InitializeComponent();

    internal CustomFieldsForm(IReadOnlyDictionary<string,string> definitions,IReadOnlyDictionary<string,string>? data=null) : this() {

        _editor.LoadDefinitions(definitions,data);
        _cancel.Click+=(_,_)=>Close();
        _apply.Click+=(_,_)=>{
            try {_editor.ValidateDefinitions();Applied=new(_editor.Definitions,StringComparer.Ordinal);}
            catch(Exception ex){DialogResult=DialogResult.None;Text=ex.Message;}
        };
    }
    internal void CheckEditing(){_editor.CheckEditing();foreach(var size in new[]{new Size(900,650),new Size(1100,760)}){ClientSize=size;PerformLayout();LayoutAudit.Check(Controls[0]);}}
}
