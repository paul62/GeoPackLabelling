namespace PackLabelling.WinForms;
internal static class LayoutAudit {
    public static void Check(Control parent) {
        parent.PerformLayout();var controls=parent.Controls.Cast<Control>().Where(c=>c.Visible).ToArray();
        foreach(var control in controls)if(!parent.ClientRectangle.Contains(control.Bounds))throw new InvalidOperationException($"{parent.Name}: control clipped: {control.GetType().Name} {control.Text}, {control.Bounds} in {parent.ClientRectangle}");
        for(int i=0;i<controls.Length;i++)for(int j=i+1;j<controls.Length;j++)if(controls[i].Bounds.IntersectsWith(controls[j].Bounds))
            throw new InvalidOperationException(parent.Name+": controls overlap: "+controls[i].GetType().Name+" / "+controls[j].GetType().Name);
    }
}
