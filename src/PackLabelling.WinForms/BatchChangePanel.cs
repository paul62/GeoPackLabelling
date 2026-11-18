using PackLabelling.Contracts;
using System.ComponentModel;
namespace PackLabelling.WinForms;

internal sealed class BatchChangePanel : UserControl {
    private readonly EquipmentClient _client;
    private readonly CancellationToken _stop;
    private readonly TextBox _message=new(){ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,BorderStyle=BorderStyle.None,Font=Theme.Font(20),BackColor=Theme.Widget};
    private readonly DataGridView _row=new();
    private readonly Button _yes=Theme.Button("ДА"),_no=Theme.Button("НЕТ");
    private readonly Label _batchCaption=Theme.Label("ПАРТИЯ (АВТОНОМНО)",17),_dateCaption=Theme.Label("ДАТА ПАРТИИ",17);
    private readonly TextBox _batchNumber=new(){Font=Theme.Font(20),MaxLength=10};
    private readonly DateTimePicker _batchDate=new(){Font=Theme.Font(20),Format=DateTimePickerFormat.Custom,CustomFormat="dd.MM.yyyy"};
    private BatchProductCandidate? _candidate;
    private bool _invalid,_busy;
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
        foreach(var title in new[]{"Артикул","Продукт","Партия","Дата партии"})_row.Columns.Add(title,title);
        _row.Columns[1].FillWeight=260;_row.Visible=false;
        _yes.Click+=async(_,_)=>await AcceptAsync();
        _no.Click+=(_,_)=>{Clear();Dismissed?.Invoke();};
        Controls.AddRange([_message,_row,_yes,_no,_batchCaption,_dateCaption,_batchNumber,_batchDate]);ShowOfflineFields(false);Visible=false;
    }
    public void ShowRequest(BatchChangeRequest request) {
        ++_version;Request=request;_candidate=null;_invalid=false;_busy=false;_row.Visible=false;_row.Rows.Clear();
        ShowOfflineFields(false);
        _message.Text=$"СМЕНА ПАРТИИ · {(request.Kind==UnitKind.Roll?"РУЛОН":"ПОДДОН")}\r\n{request.Reason??"Поступил запрос выбора продукции."}\r\nКод линии: {request.LineProductCode} · выбран: {request.SelectedProductCode}. Прочитать текущую партию?";
        _yes.Text="ДА";_yes.Enabled=true;_no.Enabled=true;_no.Text="НЕТ";Visible=true;
    }
    public void Observe(UiSnapshot? snapshot,bool online) {
        if(Request is null || _invalid)return;
        if(online&&snapshot?.BatchChanges?.Contains(Request)==true&&snapshot.Plcs.Any(p=>p.Id==Request.LineId&&p.CanCommand))return;
        _invalid=true;_candidate=null;_row.Rows.Clear();_row.Visible=false;_yes.Enabled=false;
        _message.Text="Запрос смены партии изменился или потеряна связь с линией. Закройте сообщение и проверьте новый запрос.";
    }
    private async Task AcceptAsync() {
        var request=Request;if(_busy||_invalid||request is null)return;
        long version=_version;_busy=true;_yes.Enabled=false;bool confirming=_candidate is not null;_no.Enabled=!confirming;
        _message.Text=confirming?"Сохранение выбранной партии…":"Поиск в ERP: "+request.LineProductCode+"…";
        try {
            var reply=await _client.SendAsync(new(Guid.NewGuid(),confirming?CommandKind.ConfirmBatchProduct:CommandKind.LookupBatchProduct,BatchChange:request,SelectionToken:_candidate?.Token,
                BatchNumber:confirming&&_candidate?.CanEditBatch==true?_batchNumber.Text.Trim():null,BatchDate:confirming&&_candidate?.CanEditBatch==true?DateOnly.FromDateTime(_batchDate.Value):null),_stop);
            if(IsDisposed||_stop.IsCancellationRequested||version!=_version)return;
            if(!reply.Accepted)throw new InvalidDataException(reply.Message);
            if(confirming){Clear();Confirmed?.Invoke();return;}
            if(_invalid)return;
            var candidate=reply.BatchProduct??throw new InvalidDataException("Служба не вернула строку ERP.");
            if(candidate.Request!=request||candidate.Product.Code!=request.LineProductCode)throw new InvalidDataException("Строка ERP не соответствует коду линии.");
            _candidate=candidate;_row.Rows.Clear();_row.Rows.Add(candidate.Product.Code,candidate.Product.Name,candidate.Product.Batch,candidate.Product.BatchDate==DateOnly.MinValue?"":candidate.Product.BatchDate.ToString("dd.MM.yyyy"));_row.Visible=true;
            ShowOfflineFields(candidate.Offline);_batchNumber.Text=candidate.Product.Batch;_batchDate.Value=candidate.Product.BatchDate==DateOnly.MinValue?DateTime.Today:candidate.Product.BatchDate.ToDateTime(TimeOnly.MinValue);
            _batchNumber.ReadOnly=!candidate.CanEditBatch;_batchDate.Enabled=candidate.CanEditBatch;
            _message.Text=candidate.Offline?(candidate.CanEditBatch?"ERP недоступна. Проверьте локальную продукцию и введите партию для автономной работы.":"ERP недоступна. Ручной ввод партии отключён администратором; новую партию нужно получить из ERP.")+(candidate.NewBatchRequired?" Для новой смены нужна другая партия или дата.":""):
                candidate.NewBatchRequired?"Началась новая смена. Подтвердите новую партию из ERP; прежняя партия не будет принята.":"Подтвердите выбор партии. Данные будут зафиксированы локально.";
            _yes.Text="ВЫБРАТЬ";_no.Text="ОТМЕНА";
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) {}
          catch(Exception ex){if(!IsDisposed&&version==_version&&!_invalid){_candidate=null;_row.Rows.Clear();_row.Visible=false;ShowOfflineFields(false);_message.Text=ex.Message;_yes.Text="ПОВТОРИТЬ";_no.Text="ОТМЕНА";}}
        finally{if(!IsDisposed&&version==_version){_busy=false;_yes.Enabled=!_invalid;_no.Enabled=true;}}
    }
    private void ShowOfflineFields(bool visible){foreach(var c in new Control[]{_batchCaption,_dateCaption,_batchNumber,_batchDate})c.Visible=visible;}
    private void Clear(){++_version;Request=null;_candidate=null;_busy=false;ShowOfflineFields(false);Visible=false;}
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);if(_message is null)return;
        _message.SetBounds(12,8,Math.Max(1,Width-24),96);
        _row.SetBounds(12,106,Math.Max(1,Width-24),94);
        _batchCaption.SetBounds(12,202,270,24);_batchNumber.SetBounds(12,228,270,34);
        _dateCaption.SetBounds(300,202,270,24);_batchDate.SetBounds(300,228,270,34);
        _yes.SetBounds(Math.Max(12,Width-492),272,234,56);_no.SetBounds(Math.Max(258,Width-246),272,234,56);
    }
    internal void CheckLayout()=>LayoutAudit.Check(this);
}
