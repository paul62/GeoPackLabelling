namespace PackLabelling.WinForms;
internal sealed class CustomFieldsForm:Form {
    private readonly ComputedFieldsPanel _editor=new();
    internal Dictionary<string,string> Result {get;private set;}=[];
    internal CustomFieldsForm(IReadOnlyDictionary<string,string> definitions,IReadOnlyDictionary<string,string>? data=null) {
        Text="Пользовательские параметры";AutoScaleMode=AutoScaleMode.None;ClientSize=new(1000,720);MinimumSize=new(900,650);StartPosition=FormStartPosition.CenterParent;BackColor=Theme.Canvas;
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,RowCount=2};layout.RowStyles.Add(new(SizeType.Percent,100));layout.RowStyles.Add(new(SizeType.Absolute,64));
        _editor.LoadDefinitions(definitions,data);layout.Controls.Add(_editor,0,0);
        var footer=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft};Button cancel=Theme.Button("Отмена"),apply=Theme.Button("Применить");cancel.Width=apply.Width=180;footer.Controls.AddRange([cancel,apply]);layout.Controls.Add(footer,0,1);Controls.Add(layout);
        cancel.Click+=(_,_)=>{DialogResult=DialogResult.Cancel;Close();};CancelButton=cancel;
        apply.Click+=(_,_)=>{try{_editor.ValidateDefinitions();Result=_editor.Definitions;DialogResult=DialogResult.OK;Close();}catch(Exception ex){MessageBox.Show(this,ex.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Error);}};
    }
    internal void CheckEditing(){_editor.CheckEditing();foreach(var size in new[]{new Size(900,650),new Size(1100,760)}){ClientSize=size;PerformLayout();LayoutAudit.Check(Controls[0]);}}
}
