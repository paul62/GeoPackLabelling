#nullable disable

namespace PackLabelling.WinForms;

partial class PrintedRollBatchForm {
    private DataGridView _grid;
    private Button _previous;
    private Button _next;
    private Button _confirm;
    private Button _cancel;

    private void InitializeComponent() {
        _grid=new DataGridView();
        _previous=new Button();
        _next=new Button();
        _confirm=new Button();
        _cancel=new Button();
        var footer=new FlowLayoutPanel();
        var ekn=new DataGridViewTextBoxColumn();
        var number=new DataGridViewTextBoxColumn();
        var date=new DataGridViewTextBoxColumn();
        var active=new DataGridViewTextBoxColumn();
        SuspendLayout();
        ((System.ComponentModel.ISupportInitialize)_grid).BeginInit();

        Text="Сверка партии";
        ClientSize=new Size(660,500);
        MinimumSize=new Size(600,380);
        StartPosition=FormStartPosition.CenterParent;
        Font=new Font("Segoe UI",18F,FontStyle.Regular,GraphicsUnit.Pixel);
        ShowIcon=false;
        MinimizeBox=false;
        MaximizeBox=false;

        ekn.HeaderText="EKN";
        number.HeaderText="Номер партии";
        date.HeaderText="Дата партии";
        active.HeaderText="Активная";
        _grid.Columns.AddRange(ekn,number,date,active);
        _grid.Dock=DockStyle.Fill;
        _grid.ReadOnly=true;
        _grid.AllowUserToAddRows=false;
        _grid.AllowUserToDeleteRows=false;
        _grid.RowHeadersVisible=false;
        _grid.MultiSelect=false;
        _grid.SelectionMode=DataGridViewSelectionMode.FullRowSelect;
        _grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;
        _grid.ColumnHeadersHeight=42;
        _grid.RowTemplate.Height=34;

        _previous.Text="Назад";
        _next.Text="Далее";
        _confirm.Text="Сверить";
        _cancel.Text="Закрыть";
        _cancel.DialogResult=DialogResult.Cancel;
        _previous.Enabled=_next.Enabled=_confirm.Enabled=false;
        foreach(var button in new[]{_previous,_next,_confirm,_cancel}) {
            button.Size=new Size(134,42);
            button.Margin=new Padding(8,7,0,0);
        }
        footer.Dock=DockStyle.Bottom;
        footer.Height=56;
        footer.WrapContents=false;
        footer.Controls.AddRange([_previous,_next,_confirm,_cancel]);
        Controls.Add(_grid);
        Controls.Add(footer);
        AcceptButton=_confirm;
        CancelButton=_cancel;
        ((System.ComponentModel.ISupportInitialize)_grid).EndInit();
        ResumeLayout(false);
    }
}
