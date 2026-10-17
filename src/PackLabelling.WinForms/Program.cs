using System.Globalization;
namespace PackLabelling.WinForms;
internal static class Program {
    [STAThread]
    private static void Main(string[] args) {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("ru-RU");
        string pipe="PackLabelling.Equipment";
        for(int i=0;i<args.Length;i++)if(args[i]=="--pipe"&&i+1<args.Length)pipe=args[++i];
        using var form=new MainForm(pipe);
        int check=Array.IndexOf(args,"--check-layout");
        if(check>=0) {
            if(check+1>=args.Length)throw new ArgumentException("Supply a screenshot path.");
            string output=Path.GetFullPath(args[check+1]);
            form.WindowState=FormWindowState.Normal;form.FormBorderStyle=FormBorderStyle.None;form.MinimumSize=Size.Empty;form.ClientSize=new(1920,1000);
            form.StartPosition=FormStartPosition.Manual;form.Location=new(0,0);
            form.Shown+=async(_,_)=> {
                await Task.Delay(1800);
                try {
                    Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                    form.ClientSize=new(1920,1000);
                    if(form.ClientSize!=new Size(1920,1000)||form.Size!=new Size(1920,1000))throw new InvalidOperationException("1920x1000 check size was not applied.");
                    form.PerformLayout();form.Refresh();
                    await Task.Delay(250);
                    if(form.Size!=new Size(1920,1000))throw new InvalidOperationException("Native screenshot surface was clamped by the test desktop.");
                    string full=form.CheckLayout();
                    using(var bitmap=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(bitmap,new Rectangle(0,0,bitmap.Width,bitmap.Height));bitmap.Save(output,System.Drawing.Imaging.ImageFormat.Png);}
                    form.ClientSize=new(1600,900);
                    if(form.ClientSize!=new Size(1600,900)||form.Size!=new Size(1600,900))throw new InvalidOperationException("1600x900 check size was not applied.");
                    string small=form.CheckLayout();
                    File.WriteAllText(output+".json","["+full+","+small+"]");
                } catch(Exception ex){Environment.ExitCode=1;File.WriteAllText(output+".error.txt",ex.ToString());}
                finally{form.Close();}
            };
        }
        Application.Run(form);
    }
}
