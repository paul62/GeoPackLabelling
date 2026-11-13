using System.Diagnostics;
using System.Drawing.Printing;

namespace PackLabelling.WinForms;

// Opens the installed driver's own editors. No guessed DEVMODE offsets, raw
// backfeed commands, queue reassignment, service access or print jobs.
internal sealed class LabelPrinterSetupForm : Form {
    private readonly bool _fixture;
    private readonly Label _title=Theme.Label("НАСТРОЙКА ПРИНТЕРОВ ЭТИКЕТОК",24),_intro=Theme.Label("Выберите очередь. Размер этикетки, отделитель и обратная подача задаются в штатном драйвере. Для автоматической печати сохраните общие параметры очереди для службы.",18);
    private readonly Label _printerLabel=Theme.Label("ПРИНТЕР WINDOWS",18),_paperLabel=Theme.Label("ФОРМАТЫ, СООБЩЁННЫЕ ДРАЙВЕРОМ · ПРОВЕРКА",17);
    private readonly ComboBox _printer=new(){DropDownStyle=ComboBoxStyle.DropDownList,Font=Theme.Font(18),MaxDropDownItems=12},_papers=new(){DropDownStyle=ComboBoxStyle.DropDownList,Font=Theme.Font(18),MaxDropDownItems=12};
    private readonly TextBox _notes=new(){Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,Font=Theme.Font(18),BackColor=Theme.Widget};
    private readonly Button _driver=Theme.Button("НАСТРОЙКИ ДРАЙВЕРА"),_shared=Theme.Button("ПАРАМЕТРЫ ДЛЯ СЛУЖБЫ"),_refresh=Theme.Button("ОБНОВИТЬ"),_close=Theme.Button("ЗАКРЫТЬ");
    private bool _busy,_populating;
    private string _details="";
    private const string Instructions="\r\n\r\nФормат создаётся и выбирается в редакторе этикеток драйвера.\r\nРулон: обычно 100 × 75 мм. Поддон при повороте профиля MXL 90°: 100 × 150 мм. Сверьте фактический профиль.\r\nРазрешение вашего принтера: 203 dpi; масштаб 100%; одна копия.\r\n\r\nДля службы: «Параметры для службы» → «Дополнительно» → «Параметры печати по умолчанию» / Printing Defaults.\r\nОкно «Настройки драйвера» / Printing Preferences относится к текущему пользователю.\r\n\r\nДля отделителя: настройте режим отделения и обратную подачу. У PM43 Start Adjust задаёт движение перед печатью (минус — назад), Stop Adjust — после печати (плюс — вперёд). Названия зависят от драйвера и прошивки; единицы измерения проверьте в его настройках.\r\nРасстояния подберите под пластину отделителя. Помощник не задаёт их автоматически.\r\n\r\nЭтот список форматов служит для проверки. Применяйте формат внутри драйвера. После сохранения нажмите «Обновить». Подробности: LABEL-PRINTER-SETUP.md в архиве.";
    internal LabelPrinterSetupForm(bool fixture=false) {
        _fixture=fixture;Text="PackLabelling — настройка принтеров этикеток";AutoScaleMode=AutoScaleMode.None;BackColor=Theme.Canvas;StartPosition=FormStartPosition.CenterScreen;
        ClientSize=new(1000,740);MinimumSize=new(900,650);
        foreach(var button in new[]{_driver,_shared,_refresh,_close})button.Font=Theme.Font(18);
        Controls.AddRange([_title,_intro,_printerLabel,_printer,_paperLabel,_papers,_notes,_driver,_shared,_refresh,_close]);
        _printer.SelectedIndexChanged+=async(_,_)=>{if(!_populating&&!_fixture)await ReadDriverAsync();};
        _papers.SelectedIndexChanged+=(_,_)=>RenderNotes();
        _driver.Click+=(_,_)=>OpenDriver(false);_shared.Click+=(_,_)=>OpenDriver(true);
        _refresh.Click+=async(_,_)=>await RefreshAsync();_close.Click+=(_,_)=>Close();CancelButton=_close;
        if(!fixture)Shown+=async(_,_)=>await RefreshAsync();
        _details="Очереди читаются на этом ПК. Служба оборудования для настройки драйвера не требуется.";RenderNotes();UpdateEnabled();
    }
    internal static ProcessStartInfo DriverCommand(string printer,bool shared) {
        if(string.IsNullOrWhiteSpace(printer)||printer.Contains('\0'))throw new InvalidDataException("Выберите очередь Windows.");
        var command=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"rundll32.exe")){UseShellExecute=false,CreateNoWindow=true};
        command.ArgumentList.Add("printui.dll,PrintUIEntry");command.ArgumentList.Add(shared?"/p":"/e");command.ArgumentList.Add("/n");command.ArgumentList.Add(printer);return command;
    }
    private void OpenDriver(bool shared) {
        if(_busy||_printer.SelectedItem is not string printer)return;
        try {Process.Start(DriverCommand(printer,shared));}
        catch(Exception ex){_details="Не удалось открыть настройки драйвера: "+ex.Message;RenderNotes();}
    }
    private void UpdateEnabled() {
        _printer.Enabled=_refresh.Enabled=!_busy;_papers.Enabled=!_busy&&_papers.Items.Count>0;
        _driver.Enabled=_shared.Enabled=!_busy&&_printer.SelectedItem is string;
    }
    private async Task RefreshAsync() {
        if(_busy||_fixture)return;_busy=true;UpdateEnabled();string? selected=_printer.SelectedItem as string;
        try {
            _details="Чтение очередей Windows…";RenderNotes();
            var names=await Task.Run(()=>PrinterSettings.InstalledPrinters.Cast<string>().Order(StringComparer.CurrentCultureIgnoreCase).ToArray()).WaitAsync(TimeSpan.FromSeconds(15));
            if(IsDisposed)return;
            _populating=true;
            try{_printer.Items.Clear();_printer.Items.AddRange(names);_printer.SelectedIndex=selected is not null&&names.Contains(selected)?Array.IndexOf(names,selected):names.Length>0?0:-1;}
            finally{_populating=false;}
            if(names.Length==0){_papers.Items.Clear();_details="Очередей нет. Установите драйвер и локальную очередь на этом ПК. Инструкция: WINDOWS-PRINTER-SETUP.md.";RenderNotes();}
        } catch(Exception ex){if(!IsDisposed){_details="Не удалось прочитать очереди: "+ex.Message;RenderNotes();}}
        finally{if(!IsDisposed){_busy=false;UpdateEnabled();}}
        if(!IsDisposed&&_printer.SelectedItem is string)await ReadDriverAsync();
    }
    private async Task ReadDriverAsync() {
        if(_busy||_printer.SelectedItem is not string printer)return;_busy=true;UpdateEnabled();
        try {
            _papers.Items.Clear();_details="Чтение форматов драйвера…";RenderNotes();
            var result=await Task.Run(()=> {
                var settings=new PrinterSettings{PrinterName=printer};
                if(!settings.IsValid)throw new InvalidDataException("Очередь недоступна: "+printer);
                var page=settings.DefaultPageSettings;var resolution=page.PrinterResolution;
                string details=$"Очередь: {printer}\r\nПараметры текущего пользователя: {Paper(page.PaperSize)}; ориентация: {(page.Landscape?"альбомная":"книжная")}.\r\nРазрешение, сообщённое драйвером: {(resolution.X>0&&resolution.Y>0?$"{resolution.X} × {resolution.Y} dpi":"режим "+resolution.Kind+"; проверьте в драйвере")}.";
                return (Details:details,Papers:settings.PaperSizes.Cast<PaperSize>().Select(Paper).Distinct().ToArray());
            }).WaitAsync(TimeSpan.FromSeconds(15));
            if(IsDisposed)return;
            _papers.Items.AddRange(result.Papers);if(_papers.Items.Count>0)_papers.SelectedIndex=0;
            _details=result.Details;RenderNotes();
        } catch(Exception ex){if(!IsDisposed){_details="Не удалось прочитать настройки: "+ex.Message+". Окна штатного драйвера можно открыть кнопками ниже.";RenderNotes();}}
        finally{if(!IsDisposed){_busy=false;UpdateEnabled();}}
    }
    private static string Paper(PaperSize paper)=>$"{paper.PaperName} · {paper.Width*0.254:0.##} × {paper.Height*0.254:0.##} мм";
    private void RenderNotes()=>_notes.Text=_details+(_papers.SelectedItem is string paper?"\r\nВыбран для проверки: "+paper:"")+Instructions;
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);if(_notes is null)return;int w=ClientSize.Width,h=ClientSize.Height,button=(w-36)/2;
        _title.SetBounds(12,10,w-24,38);_intro.SetBounds(12,56,w-24,68);
        _printerLabel.SetBounds(12,132,w-24,28);_printer.SetBounds(12,164,w-24,36);
        _paperLabel.SetBounds(12,212,w-24,28);_papers.SetBounds(12,244,w-24,36);
        _notes.SetBounds(12,292,w-24,Math.Max(1,h-436));
        _driver.SetBounds(12,h-132,button,52);_shared.SetBounds(24+button,h-132,button,52);
        _refresh.SetBounds(12,h-68,button,52);_close.SetBounds(24+button,h-68,button,52);
        _printer.DropDownWidth=_papers.DropDownWidth=Math.Max(400,w-24);
    }
    internal static void CheckLayoutSizes() {
        using var form=new LabelPrinterSetupForm(fixture:true);
        form._populating=true;form._printer.Items.Add("PM43 — рулон / длинное имя установленного драйвера");form._printer.SelectedIndex=0;form._populating=false;
        form._papers.Items.Add("Этикетка 100 × 75 мм");form._papers.SelectedIndex=0;form.UpdateEnabled();
        foreach(var size in new[]{new Size(900,650),new Size(1200,800)}) {
            form.ClientSize=size;form.PerformLayout();var controls=form.Controls.Cast<Control>().ToArray();
            for(int i=0;i<controls.Length;i++) {
                if(!form.ClientRectangle.Contains(controls[i].Bounds))throw new InvalidOperationException("Printer setup control clipped.");
                for(int j=i+1;j<controls.Length;j++)if(controls[i].Bounds.IntersectsWith(controls[j].Bounds))throw new InvalidOperationException("Printer setup controls overlap.");
            }
            if(form._driver.Size!=form._shared.Size||form._refresh.Size!=form._close.Size)throw new InvalidOperationException("Printer setup buttons differ in size.");
        }
        const string printer="Очередь с пробелами и символами & #";
        foreach(bool shared in new[]{false,true}) {
            var start=DriverCommand(printer,shared);
            if(start.ArgumentList.Count!=4||start.ArgumentList[1]!=(shared?"/p":"/e")||start.ArgumentList[3]!=printer||start.UseShellExecute)throw new InvalidOperationException("Printer driver dialog command lost its queue or opened the wrong settings.");
        }
    }
}
