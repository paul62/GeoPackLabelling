// WinForms designer layout for CustomFieldsForm.

#nullable disable

namespace PackLabelling.WinForms;

partial class CustomFieldsForm
{
    private void InitializeComponent()
    {
        _editor = new ComputedFieldsPanel();
        _layout = new TableLayoutPanel();
        _footer = new FlowLayoutPanel();
        _cancel = new RoundedButton();
        _apply = new RoundedButton();
        _layout.SuspendLayout();
        _footer.SuspendLayout();
        this.SuspendLayout();
        this.ClientSize = new Size(1000, 720);

        _editor.Name = "editor";
        _layout.Dock = DockStyle.Fill;
        _layout.RowCount = 2;
        _layout.ColumnCount = 1;
        _layout.Name = "layout";
        _footer.Dock = DockStyle.Fill;
        _footer.FlowDirection = FlowDirection.RightToLeft;
        _footer.Name = "footer";
        _cancel.Text = "Закрыть";
        _cancel.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _cancel.ForeColor = Color.White;
        _cancel.BackColor = Color.FromArgb(32, 92, 164);
        _cancel.FlatStyle = FlatStyle.Flat;
        _cancel.Height = 56;
        _cancel.Cursor = Cursors.Hand;
        _cancel.UseVisualStyleBackColor = false;
        _cancel.FlatAppearance.BorderSize = 0;
        _cancel.Width = 180;
        _cancel.Name = "cancel";
        _apply.Text = "Применить";
        _apply.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _apply.ForeColor = Color.White;
        _apply.BackColor = Color.FromArgb(32, 92, 164);
        _apply.FlatStyle = FlatStyle.Flat;
        _apply.Height = 56;
        _apply.Cursor = Cursors.Hand;
        _apply.UseVisualStyleBackColor = false;
        _apply.FlatAppearance.BorderSize = 0;
        _apply.Width = 180;
        _apply.Name = "apply";

        _layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 64F));
        _footer.Controls.Add(_cancel);
        _footer.Controls.Add(_apply);
        _layout.Controls.Add(_editor, 0, 0);
        _layout.Controls.Add(_footer, 0, 1);
        this.Controls.Add(_layout);

        this.Text = "Пользовательские параметры";
        this.AutoScaleMode = AutoScaleMode.None;
        this.BackColor = Color.FromArgb(241, 244, 248);
        this.StartPosition = FormStartPosition.CenterParent;
        this.MinimumSize = new Size(900, 650);
        this.CancelButton = _cancel;
        this.Name = "CustomFieldsForm";
        _layout.ResumeLayout(false);
        _footer.ResumeLayout(false);
        this.ResumeLayout(false);
        _layout.PerformLayout();
        _footer.PerformLayout();
    }

    private ComputedFieldsPanel _editor;
    private TableLayoutPanel _layout;
    private FlowLayoutPanel _footer;
    private RoundedButton _cancel;
    private RoundedButton _apply;
}
