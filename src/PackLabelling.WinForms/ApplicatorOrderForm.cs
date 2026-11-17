using PackLabelling.Contracts;
namespace PackLabelling.WinForms;

internal sealed class ApplicatorOrderForm:Form {
    private MarkerId[] _order;
    private readonly ListBox _list=new(){Dock=DockStyle.Fill,Font=Theme.Font(20)};
    internal MarkerId[] Result=>_order.ToArray();
    internal ApplicatorOrderForm(MarkerId[] order) {
        _order=order.ToArray();Text="Расположение аппликаторов";AutoScaleMode=AutoScaleMode.None;ClientSize=new(640,310);MinimumSize=new(640,310);StartPosition=FormStartPosition.CenterParent;BackColor=Theme.Canvas;
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,RowCount=3,ColumnCount=1,Padding=new(16)};layout.RowStyles.Add(new(SizeType.Percent,100));layout.RowStyles.Add(new(SizeType.Absolute,52));layout.RowStyles.Add(new(SizeType.Absolute,52));layout.Controls.Add(_list,0,0);
        var tools=new FlowLayoutPanel{Dock=DockStyle.Fill};foreach(string text in new[]{"←","→","Развернуть"}){var button=Theme.Button(text);button.Font=Theme.Font(16);button.Width=text.Length>2?180:80;button.Height=40;tools.Controls.Add(button);button.Click+=(_,_)=>{if(text=="Развернуть"){Array.Reverse(_order);RefreshOrder(0);}else Move(text=="←"?-1:1);};}layout.Controls.Add(tools,0,1);
        var footer=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft};Button cancel=Theme.Button("Отмена"),save=Theme.Button("Сохранить");cancel.Width=save.Width=160;cancel.Height=save.Height=40;footer.Controls.AddRange([cancel,save]);layout.Controls.Add(footer,0,2);Controls.Add(layout);cancel.Click+=(_,_)=>{DialogResult=DialogResult.Cancel;Close();};save.Click+=(_,_)=>{DialogResult=DialogResult.OK;Close();};CancelButton=cancel;RefreshOrder(0);
    }
    private void RefreshOrder(int selected){_list.Items.Clear();for(int i=0;i<_order.Length;i++)_list.Items.Add((i+1)+" · "+DisplayNames.Marker(_order[i]));_list.SelectedIndex=selected;}
    private void Move(int direction){int i=_list.SelectedIndex,j=i+direction;if(i<0||j<0||j>=_order.Length)return;(_order[i],_order[j])=(_order[j],_order[i]);RefreshOrder(j);}
    internal void CheckEditing(){_list.SelectedIndex=0;Move(1);if(_order[1]!=MarkerId.Roll)throw new InvalidOperationException("Applicator order did not move the original device identity.");PerformLayout();LayoutAudit.Check(Controls[0]);}
}
