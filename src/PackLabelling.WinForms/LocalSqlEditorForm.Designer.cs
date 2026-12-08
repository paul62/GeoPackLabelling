namespace PackLabelling.WinForms;

partial class LocalSqlEditorForm
{
    private void InitializeComponent()
    {
        _layout=new TableLayoutPanel();
        _query=new TextBox();
        _results=new TabControl();
        _status=new TextBox();
        _footer=new FlowLayoutPanel();
        _execute=new RoundedButton();
        _cancel=new RoundedButton();
        SuspendLayout();
        _layout.SuspendLayout();
        _footer.SuspendLayout();

        _layout.Dock=DockStyle.Fill;
        _layout.Padding=new Padding(12);
        _layout.ColumnCount=1;
        _layout.RowCount=4;
        _layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        _layout.RowStyles.Add(new RowStyle(SizeType.Percent,40));
        _layout.RowStyles.Add(new RowStyle(SizeType.Percent,60));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute,64));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute,52));

        _query.Name="query";
        _query.AccessibleName="SQL-запрос";
        _query.Dock=DockStyle.Fill;
        _query.Multiline=true;
        _query.AcceptsReturn=true;
        _query.AcceptsTab=true;
        _query.ScrollBars=ScrollBars.Both;
        _query.WordWrap=false;
        _query.Font=new Font("Consolas",15,FontStyle.Regular,GraphicsUnit.Pixel);

        _results.Name="results";
        _results.Dock=DockStyle.Fill;

        _status.Name="status";
        _status.AccessibleName="Результат запроса";
        _status.Dock=DockStyle.Fill;
        _status.Multiline=true;
        _status.ReadOnly=true;
        _status.ScrollBars=ScrollBars.Vertical;

        _footer.Name="footer";
        _footer.Dock=DockStyle.Fill;
        _footer.FlowDirection=FlowDirection.RightToLeft;
        _footer.WrapContents=false;

        _execute.Name="execute";
        _execute.Text="Выполнить";
        _execute.Size=new Size(152,42);
        _execute.Font=new Font("Segoe UI",18,FontStyle.Regular,GraphicsUnit.Pixel);
        _execute.BackColor=Color.FromArgb(32,92,164);
        _execute.ForeColor=Color.White;
        _execute.FlatStyle=FlatStyle.Flat;
        _execute.FlatAppearance.BorderSize=0;
        _execute.Enabled=false;

        _cancel.Name="cancel";
        _cancel.Text="Отменить";
        _cancel.Size=new Size(152,42);
        _cancel.Font=new Font("Segoe UI",18,FontStyle.Regular,GraphicsUnit.Pixel);
        _cancel.BackColor=Color.FromArgb(32,92,164);
        _cancel.ForeColor=Color.White;
        _cancel.FlatStyle=FlatStyle.Flat;
        _cancel.FlatAppearance.BorderSize=0;
        _cancel.Enabled=false;

        _footer.Controls.Add(_execute);
        _footer.Controls.Add(_cancel);
        _layout.Controls.Add(_query,0,0);
        _layout.Controls.Add(_results,0,1);
        _layout.Controls.Add(_status,0,2);
        _layout.Controls.Add(_footer,0,3);
        Controls.Add(_layout);
        AutoScaleMode=AutoScaleMode.Font;
        ClientSize=new Size(950,680);
        MinimumSize=new Size(680,460);
        StartPosition=FormStartPosition.CenterParent;
        Text="Редактор SQL";
        _footer.ResumeLayout(false);
        _layout.ResumeLayout(false);
        ResumeLayout(false);
    }

    private TableLayoutPanel _layout;
    private TextBox _query;
    private TabControl _results;
    private TextBox _status;
    private FlowLayoutPanel _footer;
    private RoundedButton _execute;
    private RoundedButton _cancel;
}
