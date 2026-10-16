using PackLabelling.Contracts;
namespace PackLabelling.WinForms;
internal static class TouchDialogs {
    public static void Message(Form owner,string message,string title) {
        using var form=new Form{Text=title,StartPosition=FormStartPosition.CenterParent,ClientSize=new(760,300),FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false};
        var body=new TextBox{Text=message,ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,Font=Theme.Font(22),BorderStyle=BorderStyle.None,BackColor=SystemColors.Control,Location=new(20,20),Size=new(720,190)};
        var close=Theme.Button("Закрыть");close.SetBounds(520,226,220,54);close.DialogResult=DialogResult.OK;
        form.Controls.AddRange([body,close]);form.AcceptButton=close;form.CancelButton=close;form.ShowDialog(owner);
    }
    public static string? Product(Form owner,string current) {
        using var form=new Form{Text="Продукт",StartPosition=FormStartPosition.CenterParent,ClientSize=new(520,170),FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false};
        var input=new TextBox{Text=current,Font=Theme.Font(28),Location=new(20,20),Width=480,MaxLength=64};
        var ok=Theme.Button("Выбрать");ok.SetBounds(20,95,234,54);ok.DialogResult=DialogResult.OK;
        var cancel=Theme.Button("Отмена");cancel.SetBounds(266,95,234,54);cancel.DialogResult=DialogResult.Cancel;
        form.Controls.AddRange([input,ok,cancel]);form.AcceptButton=ok;form.CancelButton=cancel;
        return form.ShowDialog(owner)==DialogResult.OK?input.Text.Trim():null;
    }
    public static void Journal(Form owner,UiSnapshot? snapshot,bool history=false) {
        if(snapshot is null)return;
        using var form=new Form{Text=history?"История печати":"Журнал",StartPosition=FormStartPosition.CenterParent,Size=new(1400,800)};
        var grid=new DataGridView{Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,RowHeadersVisible=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,Font=Theme.Font(20),BackgroundColor=Color.White};
        grid.RowTemplate.Height=42;grid.ColumnHeadersHeight=50;
        grid.Columns.Add("time","Время");grid.Columns.Add("zone","Зона");grid.Columns.Add("message","Событие");grid.Columns.Add("state","Состояние");
        grid.Columns[0].FillWeight=15;grid.Columns[1].FillWeight=25;grid.Columns[2].FillWeight=100;grid.Columns[3].FillWeight=20;
        var rows=history?snapshot.History.Select((r,i)=>new JournalEntry(i,r.Time,DisplayNames.Marker(r.Marker),
            r.UnitNumber+(r.Synchronized is false?" · ожидает синхронизации":""),DisplayNames.Stage(r.Stage))).ToArray():snapshot.Journal;
        foreach(var r in rows)
            grid.Rows.Add(r.Time.ToLocalTime().ToString("HH:mm:ss"),r.Zone,r.Message,r.State);
        form.Controls.Add(grid);form.ShowDialog(owner);
    }
    public static void Settings(Form owner,UiSnapshot? snapshot) {
        if(snapshot is null)return;
        using var form=new Form{Text=snapshot.Simulation?"Настройки · имитация":"Состояние оборудования",StartPosition=FormStartPosition.CenterParent,Size=new(1400,700)};
        var grid=new DataGridView{Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,RowHeadersVisible=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,Font=Theme.Font(20)};
        grid.RowTemplate.Height=58;grid.ColumnHeadersHeight=56;
        grid.Columns.Add("id","Устройство");grid.Columns.Add("role","Назначение");grid.Columns.Add("connected","Связь");
        grid.Columns.Add("execution","Программа");grid.Columns.Add("heartbeat","Heartbeat / запуск");grid.Columns.Add("error","Состояние");
        grid.Columns[5].FillWeight=180;
        foreach(var p in snapshot.Plcs)grid.Rows.Add(p.Id,DisplayNames.Role(p.Role),p.Connected?"На связи":"Нет связи",
            DisplayNames.Execution(p.Execution),$"{p.Heartbeat?.ToString()??"—"} / {p.RunEpoch?.ToString()??"—"}",p.Error??"Готов");
        grid.Rows.Add("PostgreSQL","Локальный учёт",snapshot.DatabaseConnected?"Готова":"Не готова","","","Задания и данные автономной работы");
        if(snapshot.Databases is { } sync) {
            grid.Rows.Add("MS SQL Server","Удалённая база",sync.RemoteConnected?"На связи":"Автономно","","",sync.Error??"Готов");
            grid.Rows.Add("Синхронизация","Передача результатов",$"Ожидают: {sync.PendingRecords}","","",sync.LastSynchronizedUtc?.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss")??"Передач ещё не было");
        }
        form.Controls.Add(grid);form.ShowDialog(owner);
    }
    public static void Previews(Form owner,LabelPreviewData? roll,LabelPreviewData? pallet,LabelPreviewData? palletSide2) {
        using var form=new Form{Text="Шаблоны",StartPosition=FormStartPosition.CenterParent,Size=new(1500,850)};
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=3,Padding=new(20)};
        layout.ColumnStyles.Add(new(SizeType.Percent,33));layout.ColumnStyles.Add(new(SizeType.Percent,34));layout.ColumnStyles.Add(new(SizeType.Percent,33));
        var a=new LabelPreview(UnitKind.Roll){Dock=DockStyle.Fill};
        var b=new LabelPreview(UnitKind.Pallet){Dock=DockStyle.Fill};
        if(roll is not null)a.ShowPreview(roll);else a.Clear("Предпросмотр рулона недоступен");
        if(pallet is not null)b.ShowPreview(pallet);else b.Clear("Предпросмотр поддона недоступен");
        var c=new LabelPreview(UnitKind.Pallet){Dock=DockStyle.Fill};
        if(palletSide2 is not null)c.ShowPreview(palletSide2);else c.Clear("Предпросмотр второй стороны недоступен");
        layout.Controls.Add(a,0,0);layout.Controls.Add(b,1,0);layout.Controls.Add(c,2,0);
        form.Controls.Add(layout);form.ShowDialog(owner);
    }
}
