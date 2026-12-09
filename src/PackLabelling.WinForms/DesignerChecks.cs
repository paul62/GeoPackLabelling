namespace PackLabelling.WinForms;

internal static class DesignerChecks
{
    internal static void CheckConstructors()
    {
        var forms = typeof(MainForm).Assembly.GetTypes()
            .Where(type => !type.IsAbstract && type.IsSubclassOf(typeof(Form)));
        foreach (var type in forms)
        {
            using var form = (Form)Activator.CreateInstance(type)!;
            form.CreateControl();
            if (form.Controls.Count == 0)
                throw new InvalidOperationException($"Designer constructor created an empty {type.Name}.");
            CheckButtonRendering(form);
        }

        using var button = new Button { Bounds = new Rectangle(24, 16, 200, 48) };
        var layout = new ResponsiveLayout();
        layout.Start((button, new Rectangle(12, 8, 180, 44)));
        layout.SetBounds(button, 12, 100, 220, 44);
        if (button.Bounds != new Rectangle(24, 108, 240, 48))
            throw new InvalidOperationException("Responsive layout discarded the designer's position or size.");
    }

    private static void CheckButtonRendering(Control surface)
    {
        foreach(Control child in surface.Controls) {
            if(child is RoundedButton button&&button.Width>=24&&button.Height>=24) {
                using var sample=new RoundedButton {Size=button.Size,BackColor=button.BackColor,ForeColor=button.ForeColor,
                    Font=button.Font,Text=button.Text};
                using var parent=new Panel {Size=sample.Size,BackColor=surface.BackColor.A==255?surface.BackColor:Theme.Canvas};
                parent.Controls.Add(sample);
                using var paint=new Bitmap(sample.Width,sample.Height);
                var corners=new[]{new Point(0,0),new Point(paint.Width-1,0),
                    new Point(0,paint.Height-1),new Point(paint.Width-1,paint.Height-1)};
                CheckCorners();
                sample.Enabled=false;
                CheckCorners();
                sample.Enabled=true;
                sample.ShowActivity(Theme.Green);
                CheckCorners();

                void CheckCorners() {
                    sample.DrawToBitmap(paint,sample.ClientRectangle);
                    foreach(var point in corners) {
                        var actual=paint.GetPixel(point.X,point.Y);
                        if(actual.ToArgb()!=parent.BackColor.ToArgb())
                            throw new InvalidOperationException($"Button corner differs from the background: {surface.Name}/{button.Text}, {point}, actual {actual.ToArgb():X8}, expected {parent.BackColor.ToArgb():X8}.");
                    }
                }
            }
            CheckButtonRendering(child);
        }
    }
}
