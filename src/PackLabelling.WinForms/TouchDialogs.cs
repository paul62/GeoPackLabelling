using PackLabelling.Contracts;
namespace PackLabelling.WinForms;
internal static class TouchDialogs {
    public static CommandKind? Operations(Form owner,bool canStart,bool canPause,UiSnapshot? snapshot,EquipmentClient client,CancellationToken ct) {
        using var form=new Form{Text="Маркировка",StartPosition=FormStartPosition.CenterParent,ClientSize=new(760,310),FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,BackColor=Theme.Canvas};
        var state=Theme.Label("Режим: "+(snapshot?.Running==true?"работа":"пауза"),24);state.SetBounds(12,12,736,42);
        CommandKind? selected=null;
        var start=Theme.Button("Пуск");start.SetBounds(12,60,365,56);start.Enabled=canStart;
        var pause=Theme.Button("Пауза");pause.SetBounds(383,60,365,56);pause.Enabled=canPause;
        start.Click+=(_,_)=>{selected=CommandKind.Start;form.Close();};pause.Click+=(_,_)=>{selected=CommandKind.Pause;form.Close();};
        var equipment=Theme.Button("Оборудование");equipment.SetBounds(12,122,365,56);equipment.Enabled=snapshot is not null;
        equipment.Click+=(_,_)=>Settings(form,snapshot);
        var journal=Theme.Button("Журнал событий");journal.SetBounds(383,122,365,56);journal.Enabled=snapshot is not null;
        journal.Click+=(_,_)=>Journal(form,snapshot,false,client,ct);
        var close=Theme.Button("Закрыть");close.SetBounds(383,240,365,56);close.DialogResult=DialogResult.Cancel;
        form.Controls.AddRange([state,start,pause,equipment,journal,close]);form.CancelButton=close;form.ShowDialog(owner);return selected;
    }
    public static void Message(Form owner,string message,string title) {
        using var form=new Form{Text=title,StartPosition=FormStartPosition.CenterParent,ClientSize=new(760,300),FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false};
        var body=new TextBox{Text=message,ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,Font=Theme.Font(22),BorderStyle=BorderStyle.None,BackColor=SystemColors.Control,Location=new(20,20),Size=new(720,190)};
        var close=Theme.Button("Закрыть");close.SetBounds(520,226,220,56);close.DialogResult=DialogResult.OK;
        form.Controls.AddRange([body,close]);form.AcceptButton=close;form.CancelButton=close;form.ShowDialog(owner);
    }
    public static string? Product(Form owner,string current) {
        using var form=new Form{Text="Артикулы",StartPosition=FormStartPosition.CenterParent,ClientSize=new(520,170),FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false};
        var input=new TextBox{Text=current,Font=Theme.Font(28),Location=new(20,20),Width=480,MaxLength=64};
        var ok=Theme.Button("Выбрать");ok.SetBounds(20,95,234,56);ok.DialogResult=DialogResult.OK;
        var cancel=Theme.Button("Отмена");cancel.SetBounds(266,95,234,56);cancel.DialogResult=DialogResult.Cancel;
        form.Controls.AddRange([input,ok,cancel]);form.AcceptButton=ok;form.CancelButton=cancel;
        return form.ShowDialog(owner)==DialogResult.OK?input.Text.Trim():null;
    }
    public static void Journal(Form owner,UiSnapshot? snapshot,bool history=false,EquipmentClient? client=null,CancellationToken ct=default) {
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
        if(history && client is not null)grid.CellDoubleClick+=async(_,e)=> {
            if(e.RowIndex<0 || e.RowIndex>=snapshot.History.Length)return;
            try{ShowImage(form,await client.GetPreviewAsync(snapshot.History[e.RowIndex].Id,ct));}
            catch(Exception ex) when(!ct.IsCancellationRequested){Message(form,ex.Message,"Предпросмотр");}
        };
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
        grid.Rows.Add("SQL Server Express","Локальный учёт",snapshot.DatabaseConnected?"Готова":"Не готова","","","Задания и данные автономной работы");
        if(snapshot.Databases is { } sync) {
            grid.Rows.Add("MS SQL Server","Удалённая база",sync.RemoteConnected?"На связи":"Автономно","","",sync.Error??"Готов");
            grid.Rows.Add("Синхронизация","Передача результатов",$"Ожидают: {sync.PendingRecords}","","",sync.LastSynchronizedUtc?.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss")??"Передач ещё не было");
        }
        form.Controls.Add(grid);form.ShowDialog(owner);
    }
    public static async Task PreviewsAsync(Form owner,UiSnapshot? snapshot,EquipmentClient client,CancellationToken ct) {
        if(snapshot is null)return;
        using var form=new Form{Text="Подготовленные отпечатки",StartPosition=FormStartPosition.CenterParent,Size=new(1500,850)};
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=3,Padding=new(20)};
        foreach(var marker in Enum.GetValues<MarkerId>()) {
            layout.ColumnStyles.Add(new(SizeType.Percent,100f/3));
            var control=new LabelPreview(marker==MarkerId.Roll?UnitKind.Roll:UnitKind.Pallet){Dock=DockStyle.Fill};
            layout.Controls.Add(control);
            control.Click+=(_,_)=>{if(control.Preview is {} image)ShowImage(form,image);};
            var info=(snapshot.Previews??[]).SingleOrDefault(p=>p.Marker==marker);
            if(info is not null) {
                try{control.ShowPreview(await client.GetPreviewAsync(info.JobId,ct));}
                catch(Exception ex) when(!ct.IsCancellationRequested){control.ShowPreview(null,ex.Message);}
            }
        }
        if(owner.IsDisposed || ct.IsCancellationRequested)return;
        form.Controls.Add(layout);form.ShowDialog(owner);
    }
    public static void ShowImage(Form owner,LabelPreviewImage image) {
        using var form=new Form{Text=$"Отпечаток · {image.Info.JobId}",StartPosition=FormStartPosition.CenterParent,Size=new(1400,900)};
        var control=new LabelPreview(image.Info.Marker==MarkerId.Roll?UnitKind.Roll:UnitKind.Pallet){Dock=DockStyle.Fill};
        var notes=new TextBox{Dock=DockStyle.Bottom,Height=85,ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,Font=Theme.Font(18),
            Text=$"PRN SHA-256: {image.Info.PrnSha256}\r\n"+string.Join("\r\n",image.Info.Warnings)};
        control.ShowPreview(image);form.Controls.Add(control);form.Controls.Add(notes);form.ShowDialog(owner);
    }
}
