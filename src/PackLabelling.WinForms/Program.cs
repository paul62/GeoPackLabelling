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
        Application.Run(new MainForm(pipe));
    }
}
