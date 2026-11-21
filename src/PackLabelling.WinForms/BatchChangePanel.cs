using PackLabelling.Contracts;
using System.ComponentModel;
namespace PackLabelling.WinForms;

internal sealed class BatchChangePanel : UserControl {
    internal const int PanelHeight=344;
    private readonly EquipmentClient _client;
    private readonly CancellationToken _stop;
    private readonly TextBox _message=new(){ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,BorderStyle=BorderStyle.None,Font=Theme.Font(20),BackColor=Theme.Widget};
    private readonly DataGridView _row=new();
    private readonly Button _yes=Theme.Button("ДА"),_no=Theme.Button("НЕТ");
    private readonly Label _batchCaption=Theme.Label("ПАРТИЯ",17),_dateCaption=Theme.Label("ДАТА ПАРТИИ",17);
    private readonly TextBox _batchNumber=new(){Font=Theme.ActionFont,MaxLength=10};
    private readonly DateTimePicker _batchDate=new(){Font=Theme.ActionFont,Format=DateTimePickerFormat.Custom,CustomFormat="dd.MM.yyyy"};
    private BatchProductCandidate? _candidate;
    private bool _busy;
    private long _version;
    [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public BatchChangeRequest? Request {get;private set;}
    public event Action? Dismissed;
    public event Action? Confirmed;
    public BatchChangePanel(EquipmentClient client,CancellationToken stop) {
        _client=client;_stop=stop;AutoScaleMode=AutoScaleMode.None;BackColor=Theme.Widget;Name="BatchChangeInline";
        _row.ReadOnly=true;_row.AllowUserToAddRows=false;_row.AllowUserToDeleteRows=false;_row.RowHeadersVisible=false;
        _row.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;_row.Font=Theme.Font(18);_row.BackgroundColor=Theme.Widget;
        _row.ColumnHeadersHeight=36;_row.RowTemplate.Height=48;
        foreach(var title in new[]{"EKN","Продукт","Партия","Дата партии"})_row.Columns.Add(title,title);
        _row.Columns[1].FillWeight=260;_row.Visible=false;
        _yes.Click+=async(_,_)=>await AcceptAsync();
        _no.Click+=(_,_)=>{Clear();Dismissed?.Invoke();};
        Controls.AddRange([_message,_row,_yes,_no,_batchCaption,_dateCaption,_batchNumber,_batchDate]);ShowOfflineFields(false);Visible=false;
    }
    public void ShowRequest(BatchChangeRequest request) {
        ++_version;Request=request;_candidate=null;_busy=false;_row.Visible=false;_row.Rows.Clear();
        ShowOfflineFields(false);
        _message.Text=$"СМЕНА ПАРТИИ · {(request.Kind==UnitKind.Roll?"РУЛОН":"ПОДДОН")}\r\n{request.Reason??"Подтвердите партию."}\r\nEKN линии: {request.LineProductCode} · выбран: {request.SelectedProductCode}. Прочитать текущую партию?";
        _yes.Text="ДА";_yes.Enabled=true;_no.Enabled=true;_no.Text="НЕТ";Visible=true;
    }
    public void Observe(UiSnapshot? snapshot,bool online) {
        if(Request is null)return;
        if(online&&snapshot?.BatchChanges?.Contains(Request)==true&&snapshot.Plcs.Any(p=>p.Id==Request.LineId&&p.CanCommand))return;
        Clear();Dismissed?.Invoke();
    }
    private async Task AcceptAsync() {
        var request=Request;if(_busy||request is null)return;
        long version=_version;_busy=true;_yes.Enabled=false;bool confirming=_candidate is not null;_no.Enabled=!confirming;
        _message.Text=confirming?"Сохранение выбранной партии…":"Поиск в ERP: "+request.LineProductCode+"…";
        try {
            var reply=await _client.SendAsync(new(Guid.NewGuid(),confirming?CommandKind.ConfirmBatchProduct:CommandKind.LookupBatchProduct,BatchChange:request,SelectionToken:_candidate?.Token,
                BatchNumber:confirming&&_candidate?.CanEditBatch==true?_batchNumber.Text.Trim():null,BatchDate:confirming&&_candidate?.CanEditBatch==true?DateOnly.FromDateTime(_batchDate.Value):null),_stop);
            if(IsDisposed||_stop.IsCancellationRequested||version!=_version)return;
            if(!reply.Accepted)throw new InvalidDataException(reply.Message);
            if(confirming){Clear();Confirmed?.Invoke();return;}
            var candidate=reply.BatchProduct??throw new InvalidDataException("Служба не вернула строку ERP.");
            if(candidate.Request!=request||candidate.Product.Code!=request.LineProductCode)throw new InvalidDataException("Строка ERP не соответствует коду линии.");
            ShowCandidate(candidate);
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) {}
          catch(Exception ex){if(!IsDisposed&&version==_version){_candidate=null;_row.Rows.Clear();_row.Visible=false;ShowOfflineFields(false);_message.Text=ex.Message;_yes.Text="ПОВТОРИТЬ";_no.Text="ОТМЕНА";}}
        finally{if(!IsDisposed&&version==_version){_busy=false;_yes.Enabled=true;_no.Enabled=true;}}
    }
    private void ShowCandidate(BatchProductCandidate candidate) {
        _candidate=candidate;_row.Rows.Clear();_row.Rows.Add(candidate.Product.Code,candidate.Product.Name,candidate.Product.Batch,candidate.Product.BatchDate==DateOnly.MinValue?"":candidate.Product.BatchDate.ToString("dd.MM.yyyy"));_row.Visible=true;
        ShowOfflineFields(candidate.Offline);_batchNumber.Text=candidate.Product.Batch;_batchDate.Value=candidate.Product.BatchDate==DateOnly.MinValue?DateTime.Today:candidate.Product.BatchDate.ToDateTime(TimeOnly.MinValue);
        _batchNumber.ReadOnly=!candidate.CanEditBatch;_batchDate.Enabled=candidate.CanEditBatch;
        _message.Text=candidate.Offline?(candidate.CanEditBatch?"ERP недоступна. Проверьте локальную продукцию и введите партию для автономной работы.":"ERP недоступна. Ручной ввод партии отключён администратором; новую партию нужно получить из ERP.")+(candidate.NewBatchRequired?" Для новой смены нужна другая партия или дата.":""):
            candidate.NewBatchRequired?"Началась новая смена. Подтвердите новую партию из ERP; прежняя партия не будет принята.":"Подтвердите выбор партии. Данные будут зафиксированы локально.";
        _yes.Text="ВЫБРАТЬ";_no.Text="ОТМЕНА";
    }
    private void ShowOfflineFields(bool visible){foreach(var c in new Control[]{_batchCaption,_dateCaption,_batchNumber,_batchDate})c.Visible=visible;}
    private void Clear(){++_version;Request=null;_candidate=null;_busy=false;ShowOfflineFields(false);Visible=false;}
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);if(_message is null)return;
        const int inset=12,gap=12,buttonHeight=56;
        int contentWidth=Math.Max(1,ClientSize.Width-2*inset),half=Math.Max(1,(contentWidth-gap)/2);
        int buttonTop=ClientSize.Height-inset-buttonHeight,buttonWidth=Math.Min(234,half);
        int fieldTop=buttonTop-gap-34,fieldWidth=Math.Min(176,half),dateLeft=inset+fieldWidth+gap;
        _message.SetBounds(inset,8,contentWidth,96);
        _row.SetBounds(inset,106,contentWidth,94);
        _batchCaption.SetBounds(inset,fieldTop-24,fieldWidth,24);_batchNumber.SetBounds(inset,fieldTop,fieldWidth,34);
        _dateCaption.SetBounds(dateLeft,fieldTop-24,fieldWidth,24);_batchDate.SetBounds(dateLeft,fieldTop,fieldWidth,34);
        int cancelLeft=ClientSize.Width-inset-buttonWidth;
        _yes.SetBounds(cancelLeft-gap-buttonWidth,buttonTop,buttonWidth,buttonHeight);
        _no.SetBounds(cancelLeft,buttonTop,buttonWidth,buttonHeight);
    }
    internal void CheckLayout()=>LayoutAudit.Check(this);
    internal void CheckConfirmationLayouts(string screenshot) {
        var request=Request??throw new InvalidOperationException("Batch request is missing.");
        var candidate=new BatchProductCandidate(Guid.NewGuid(),request,new(request.LineProductCode,"Тестовый продукт","123456",new DateOnly(2026,11,21)));
        Theme.Apply(this);
        foreach(bool offline in new[]{false,true}) {
            ShowCandidate(candidate with {Offline=offline,CanEditBatch=offline});
            CheckLayout();
            if(!_yes.Visible||!_no.Visible||_yes.Bottom!=ClientSize.Height-12||_yes.Size!=_no.Size)
                throw new InvalidOperationException("Batch confirmation buttons do not fit in their footer.");
            using var image=new Bitmap(Width,Height);
            DrawToBitmap(image,ClientRectangle);
            image.Save(screenshot+(offline?".batch-offline.png":".batch-online.png"),System.Drawing.Imaging.ImageFormat.Png);
        }
    }
}
