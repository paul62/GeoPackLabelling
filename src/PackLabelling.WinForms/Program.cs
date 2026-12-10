using System.Globalization;
namespace PackLabelling.WinForms;
internal static class Program {
    [STAThread]
    private static void Main(string[] args) {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Theme.Install();
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("ru-RU");
#if FORM_TEST_ONLY
        const bool formTest=true; // This distribution cannot connect to an equipment service.
#else
        bool formTest=args.Contains("--form-demo",StringComparer.OrdinalIgnoreCase);
#endif
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
#if SCREEN_SAVER_ONLY
        ScreenSaver.TryRun(args,()=>ReadPipeName(args),formTest,standalone:true);
#else
        if(ScreenSaver.TryRun(args,()=>ReadPipeName(args),formTest))return;
#if !FORM_TEST_ONLY
        if(args.Length==2&&args[0]==WindowsLabelFonts.InstallCommand) {
            WindowsLabelFonts.RunElevated(args[1]);
            return;
        }
#endif
        if(args.SequenceEqual(new[]{"--configure-label-printers"})) {
            while(true)try {
                if(!PackLabelling.Infrastructure.WindowsRegistrySettings.IsAdministrator) {
                    var start=new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath??throw new InvalidOperationException("Не найден путь программы.")){UseShellExecute=true,Verb="runas",WorkingDirectory=AppContext.BaseDirectory};
                    start.ArgumentList.Add("--configure-label-printers");System.Diagnostics.Process.Start(start);return;
                }
                Application.Run(new LabelPrinterSetupForm(fixture:false));
                return;
            } catch(System.ComponentModel.Win32Exception ex) when(ex.NativeErrorCode==1223){return;}
              catch(Exception ex){
                if(MessageBox.Show(ex.Message,"Настройка принтеров",MessageBoxButtons.RetryCancel,MessageBoxIcon.Error)!=DialogResult.Retry)return;
            }
        }
        using var form=new MainForm(ReadPipeName(args),formTest,args.Contains("--open-settings",StringComparer.Ordinal),
            args.Contains("--service-action",StringComparer.Ordinal),args.Contains("--start-service",StringComparer.Ordinal));
        int check=Array.IndexOf(args,"--check-layout");
        if(check>=0) {
            if(check+1>=args.Length)throw new ArgumentException("Supply a screenshot path.");
            string output=Path.GetFullPath(args[check+1]);
            form.WindowState=FormWindowState.Normal;form.MinimumSize=Size.Empty;form.ClientSize=new(1920,1000);
            form.StartPosition=FormStartPosition.Manual;form.Location=new(0,0);
            form.Shown+=async(_,_)=> {
                await Task.Delay(1800);
                try {
                    Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                    if(formTest)DesignerChecks.CheckConstructors();
                    if(args.Contains("--check-offline-settings",StringComparer.Ordinal)) {
                        foreach(var size in new[]{new Size(1920,1000),new Size(1600,900)}) {
                            form.ClientSize=size;await form.CheckOfflineSettingsAsync();
                            using var offlineImage=form.RenderLayout();offlineImage.Save(output+"."+size.Width+".png",System.Drawing.Imaging.ImageFormat.Png);
                        }
                        File.WriteAllText(output+".json","{\"OfflineSettings\":true,\"PasswordRoundTrip\":true}");return;
                    }
                    form.ClientSize=new(1920,1000);
                    if(form.ClientSize!=new Size(1920,1000))throw new InvalidOperationException("1920x1000 check size was not applied.");
                    form.PerformLayout();form.Refresh();
                    await Task.Delay(250);
                    string full=form.CheckLayout();
                    using(var bitmap=form.RenderLayout()){bitmap.Save(output,System.Drawing.Imaging.ImageFormat.Png);}
                    await form.CheckTabPagesAsync(output+".1920x1000");
                    form.ClientSize=new(1600,900);
                    if(form.ClientSize!=new Size(1600,900))throw new InvalidOperationException("1600x900 check size was not applied.");
                    string small=form.CheckLayout();
                    using(var bitmap=form.RenderLayout()){bitmap.Save(output+".1600x900.png",System.Drawing.Imaging.ImageFormat.Png);}
                    await form.CheckTabPagesAsync(output);
                    File.WriteAllText(output+".json","["+full+","+small+"]");
                } catch(Exception ex){Environment.ExitCode=1;File.WriteAllText(output+".error.txt",ex.ToString());}
                finally{form.Close();}
            };
        }
        Application.Run(form);
#endif
    }

    private static string ReadPipeName(string[] args)
    {
        string pipe=PackLabelling.Infrastructure.WindowsRegistrySettings.ReadPipeName();
        for(int i=0;i<args.Length;i++)if(args[i]=="--pipe"&&i+1<args.Length)pipe=args[++i];
        return pipe;
    }
}


