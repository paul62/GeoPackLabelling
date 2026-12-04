namespace PackLabelling.WinForms;

// Keep the responsive rules at runtime while retaining position and size edits
// made on the design surface. The reference rectangles are the original layout
// at the design size. Single-line editors choose their own height.
internal sealed class ResponsiveLayout
{
    private Dictionary<Control, Rectangle>? _adjustments;

    internal bool IsReady => _adjustments is not null;

    internal void Start(params (Control Control, Rectangle Reference)[] controls)
    {
        _adjustments = new Dictionary<Control, Rectangle>();
        foreach (var (control, reference) in controls)
        {
            var bounds = control.Bounds;
            bool automaticHeight = control is ComboBox or NumericUpDown or TextBox { Multiline: false };
            var adjustment = new Rectangle(bounds.X - reference.X, bounds.Y - reference.Y,
                bounds.Width - reference.Width, automaticHeight ? 0 : bounds.Height - reference.Height);
            if (adjustment != Rectangle.Empty)
                _adjustments.Add(control, adjustment);
        }
    }

    internal void SetBounds(Control control, Rectangle bounds) =>
        SetBounds(control, bounds.X, bounds.Y, bounds.Width, bounds.Height);

    internal void SetBounds(Control control, int x, int y, int width, int height)
    {
        if (control.Dock != DockStyle.None)
            return;
        var adjustment = _adjustments?.GetValueOrDefault(control) ?? Rectangle.Empty;
        control.SetBounds(x + adjustment.X, y + adjustment.Y,
            Math.Max(0, width + adjustment.Width), Math.Max(0, height + adjustment.Height));
    }
}
