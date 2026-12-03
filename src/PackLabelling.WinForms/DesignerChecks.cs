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
        }

        using var button = new Button { Bounds = new Rectangle(24, 16, 200, 48) };
        var layout = new ResponsiveLayout();
        layout.Start((button, new Rectangle(12, 8, 180, 44)));
        layout.SetBounds(button, 12, 100, 220, 44);
        if (button.Bounds != new Rectangle(24, 108, 240, 48))
            throw new InvalidOperationException("Responsive layout discarded the designer's position or size.");
    }
}
