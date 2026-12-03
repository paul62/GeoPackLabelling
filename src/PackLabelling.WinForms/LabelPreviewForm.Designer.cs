// WinForms designer layout for LabelPreviewForm.

#nullable disable

namespace PackLabelling.WinForms;

partial class LabelPreviewForm
{
    private void InitializeComponent()
    {
        _preview = new PreviewsPanel();
        this.SuspendLayout();
        this.ClientSize = new Size(1060, 720);

        _preview.Dock = DockStyle.Fill;
        _preview.Name = "preview";

        this.Controls.Add(_preview);

        this.Text = "Этикетка";
        this.StartPosition = FormStartPosition.CenterParent;
        this.MinimizeBox = false;
        this.Name = "LabelPreviewForm";
        this.ResumeLayout(false);
    }

    private PreviewsPanel _preview;
}
