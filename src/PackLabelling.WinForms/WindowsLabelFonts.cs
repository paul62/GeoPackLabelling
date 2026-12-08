using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;
using PackLabelling.Infrastructure;
using PackLabelling.Labels;

namespace PackLabelling.WinForms;

internal static class WindowsLabelFonts {
    internal const string InstallCommand="--install-template-fonts";
    private const int MaxArgumentLength=24000;
    private const int MaxFontSize=64*1024*1024;
    private const string RegistryPath=@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts";
    private static readonly string[] Extensions=[".ttf",".otf",".ttc",".otc"];

    internal static async Task InstallForTemplateAsync(Control owner,byte[] mxl,LabelProfile profile) {
        try {
            var required=await Task.Run(()=>RequiredFonts(MxlDocument.Load(mxl),profile));
            var missing=await Task.Run(()=>MxlFontResolver.MissingForService(required));
            if(owner.IsDisposed)return;
            if(missing.Length==0) {
                MessageBox.Show(owner,"Все шрифты макета доступны службе.","Шрифты",MessageBoxButtons.OK,MessageBoxIcon.Information);
                return;
            }

            if(WindowsRegistrySettings.IsAdministrator) {
                Install(owner,missing);
                return;
            }

            string argument=Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(missing));
            if(argument.Length>MaxArgumentLength)throw new InvalidOperationException("Откройте редактор макетов от имени администратора.");
            var start=new ProcessStartInfo(Environment.ProcessPath??throw new InvalidOperationException("Не найден путь программы.")) {
                UseShellExecute=true,Verb="runas",WorkingDirectory=AppContext.BaseDirectory
            };
            start.ArgumentList.Add(InstallCommand);
            start.ArgumentList.Add(argument);
            using var process=Process.Start(start)??throw new InvalidOperationException("Установка шрифтов не запустилась.");
            await process.WaitForExitAsync();
        } catch(System.ComponentModel.Win32Exception ex) when(ex.NativeErrorCode==1223) { }
        catch(Exception ex){if(!owner.IsDisposed)ShowError(owner,ex);}
    }

    internal static void RunElevated(string argument) {
        try {
            WindowsRegistrySettings.RequireAdministrator();
            if(argument.Length>MaxArgumentLength)throw new ArgumentException("Список шрифтов слишком длинный.");
            var fonts=JsonSerializer.Deserialize<MxlFont[]>(Convert.FromBase64String(argument));
            if(fonts is not {Length:>0 and <=128}||
                fonts.Any(font=>font is null||string.IsNullOrWhiteSpace(font.Family)||font.Family.Length>128||font.Family.Any(char.IsControl)))
                throw new InvalidDataException("Список шрифтов макета повреждён.");
            Install(null,MxlFontResolver.MissingForService(fonts));
        } catch(Exception ex){ShowError(null,ex);}
    }

    private static MxlFont[] RequiredFonts(MxlDocument document,LabelProfile profile) {
        var namedText=document.NamedItems.Where(item=>item.Range is not null&&profile.NamedTextFields.ContainsKey(item.Name))
            .Select(item=>(item.Range!.Top,item.Range.Left)).ToHashSet();
        return document.Rows.SelectMany(row=>row.Cells)
            .Where(cell=>(cell.Text.Length>0||namedText.Contains((cell.Row,cell.Column)))&&
                document.CellRange(cell) is {} range&&range.Top==cell.Row&&range.Left==cell.Column)
            .Select(cell=>document.Fonts[(int)document.CellValue(cell,0)]).Distinct().ToArray();
    }

    private static void Install(IWin32Window? owner,MxlFont[] missing) {
        WindowsRegistrySettings.RequireAdministrator();
        if(missing.Length==0)return;
        if(MessageBox.Show(owner,"Недостающие шрифты:\r\n"+List(missing),"Установить шрифты для всех пользователей?",
            MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;

        string bundled=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","Fonts"));
        using var resolver=new MxlFontResolver(files:()=>[],system:_=>null);
        var remaining=missing.ToList();
        var errors=new List<string>();
        int installed=0;
        void InstallMatching(IEnumerable<string> files) {
            foreach(string file in files.Where(IsLocalFont).Distinct(StringComparer.OrdinalIgnoreCase)) {
                var before=remaining.ToArray();
                try {
                    using var source=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
                    if(source.Length is <12 or >MaxFontSize)continue;
                    var matches=before.Where(font=>resolver.ContainsFace(file,font)).ToArray();
                    if(matches.Length==0)continue;
                    InstallFile(source,Path.GetExtension(file).ToLowerInvariant());
                    installed++;
                    foreach(var font in matches)remaining.Remove(font);
                    if(remaining.Count==0)return;
                } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) {
                    errors.Add(Path.GetFileName(file)+" — "+ex.Message);
                }
            }
        }

        if(Directory.Exists(bundled))InstallMatching(Directory.EnumerateFiles(bundled,"*",new EnumerationOptions {
            RecurseSubdirectories=true,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint,MaxRecursionDepth=2
        }).Take(256));
        if(remaining.Count>0) {
            using var dialog=new OpenFileDialog {
                Title="Выберите файлы недостающих шрифтов",
                Filter="Шрифты Windows (*.ttf;*.otf;*.ttc;*.otc)|*.ttf;*.otf;*.ttc;*.otc",
                Multiselect=true,CheckFileExists=true,CheckPathExists=true
            };
            if(dialog.ShowDialog(owner)==DialogResult.OK)InstallMatching(dialog.FileNames);
        }

        if(installed>0)_=SendMessageTimeoutW(new IntPtr(0xffff),0x001d,UIntPtr.Zero,IntPtr.Zero,2,1000,out _);
        if(remaining.Count==0) {
            MessageBox.Show(owner,"Шрифты установлены.","Шрифты",MessageBoxButtons.OK,MessageBoxIcon.Information);
        } else {
            string details=errors.Count==0?"":"\r\n\r\n"+string.Join("\r\n",errors.Take(4));
            MessageBox.Show(owner,"По-прежнему отсутствуют:\r\n"+List(remaining)+details,
                "Шрифты",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
    }

    private static bool IsLocalFont(string path) {
        if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\",StringComparison.Ordinal)||
            !Extensions.Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase))return false;
        try {return !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return false;}
    }

    private static void InstallFile(FileStream source,string extension) {
        string hash=Convert.ToHexString(SHA256.HashData(source));
        source.Position=0;
        string file="PackLabelling-"+hash+extension;
        string directory=Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        if(string.IsNullOrWhiteSpace(directory))throw new IOException("Папка шрифтов Windows недоступна.");
        string destination=Path.Combine(directory,file);
        string temporary=Path.Combine(directory,Guid.NewGuid().ToString("N")+".tmp");
        string registration=file+((extension is ".otf" or ".otc")?" (OpenType)":" (TrueType)");
        bool created=false,loaded=false;
        using var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        using var fonts=machine.OpenSubKey(RegistryPath,writable:true)??throw new IOException("Реестр шрифтов Windows недоступен.");
        try {
            if(!File.Exists(destination)) {
                using(var copy=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))source.CopyTo(copy);
                File.Move(temporary,destination);
                created=true;
            } else {
                using var existing=File.OpenRead(destination);
                if(!Convert.ToHexString(SHA256.HashData(existing)).Equals(hash,StringComparison.Ordinal))
                    throw new IOException("В папке Windows уже есть другой файл "+file+".");
            }
            if(AddFontResourceW(destination)==0)throw new IOException("Windows не приняла файл шрифта.");
            loaded=true;
            if(fonts.GetValue(registration) is string registered&&!registered.Equals(file,StringComparison.OrdinalIgnoreCase))
                throw new IOException("В реестре Windows уже есть другая запись этого шрифта.");
            fonts.SetValue(registration,file,RegistryValueKind.String);
        } catch {
            if(loaded)_=RemoveFontResourceW(destination);
            if(created)File.Delete(destination);
            throw;
        } finally {File.Delete(temporary);}
    }

    private static string List(IEnumerable<MxlFont> fonts)=>string.Join("\r\n",fonts.Select(MxlFontResolver.Describe).Distinct().Take(20));
    private static void ShowError(IWin32Window? owner,Exception ex)=>
        MessageBox.Show(owner,ex.Message,"Установка шрифтов",MessageBoxButtons.OK,MessageBoxIcon.Error);

    [DllImport("gdi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern int AddFontResourceW(string path);
    [DllImport("gdi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveFontResourceW(string path);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr window,uint message,UIntPtr wParam,IntPtr lParam,uint flags,uint timeout,out UIntPtr result);
}
