using PackLabelling.Contracts;

namespace PackLabelling.Core;

public sealed class RuntimeState {
    private readonly object _gate = new();
    private long _revision, _eventId;
    private readonly EquipmentOptions _options;
    private bool _running, _database;
    private ProductData _product = new("100241", "Упаковочный материал", "261010-01", new DateOnly(2026,10,10));
    private UnitData? _roll, _pallet;
    private readonly Dictionary<MarkerId, MarkerView> _markers;
    private readonly Dictionary<string, PlcView> _plcs;
    private readonly Dictionary<string, PlcFrame> _frames = [];
    private readonly Queue<JournalEntry> _journal = new();
    private PrintHistoryRow[] _history=[];
    private DatabaseSyncView _sync=new(false,0,null,"Синхронизация ещё не проверена");
    public void SetSynchronization(bool connected,long pending,DateTimeOffset? lastUtc,string? error) {
        lock(_gate) { _sync=new(connected,pending,lastUtc,Limit(error,500));_revision++; }
    }
    public void History(PrintHistoryRow[] rows){lock(_gate){_history=rows;_revision++;}}
    public RuntimeState(EquipmentOptions options) {
        _options = options;
        _markers = Enum.GetValues<MarkerId>().ToDictionary(id => id, id => new MarkerView(id,
            id == MarkerId.Roll ? "Маркиратор" : id == MarkerId.PalletSide1 ? "Маркиратор 1" : "Маркиратор 2",
            id == MarkerId.Roll ? "" : id == MarkerId.PalletSide1 ? "Сторона 1" : "Сторона 2",
            "Ожидание", options.Simulation?"Готов":"Не проверен", "Нет связи", false, false, null));
        _plcs = options.Plcs.ToDictionary(p => p.Id, p => new PlcView(p.Id,p.Role,false,DateTimeOffset.MinValue,null));
    }
    public bool Running { get { lock (_gate) return _running; } }
    public void SetRunning(bool value) { lock (_gate) { _running=value; _revision++; } }
    public void SetDatabase(bool value) { lock (_gate) { if (_database != value) { _database=value; _revision++; } } }
    public void SetProduct(ProductData product) { lock (_gate) { if(_product!=product){_roll=null;_pallet=null;} _product=product; _revision++; } }
    public void SetUnit(UnitData unit) { lock (_gate) { if(unit.Kind==UnitKind.Roll) _roll=unit; else _pallet=unit; _revision++; } }
    public void Plc(string id, PlcFrame? frame, string? error = null) {
        lock (_gate) {
            _plcs[id] = _plcs[id] with { Connected=frame is not null, LastSeen=DateTimeOffset.UtcNow, Error=Limit(error,500) };
            if (frame is not null) _frames[id]=frame; else _frames.Remove(id);
            foreach(var m in _options.Markers.Where(m => m.ApplicatorPlcId==id)) {
                var v = _markers[m.Id];
                _markers[m.Id]=v with { Applicator=frame is null ? "Нет связи" : frame.Fault ? "Ошибка" : frame.LabelReady ? "Отпечаток готов" : frame.Ready ? "Готов" : "Ожидание" };
            }
            _revision++;
        }
    }
    public PlcFrame? Frame(string id) { lock(_gate) return _frames.GetValueOrDefault(id); }
    public void Marker(MarkerId id, Func<MarkerView,MarkerView> update) { lock(_gate) { var v=update(_markers[id]);_markers[id]=v with{Error=Limit(v.Error,500)}; _revision++; } }
    public void Log(string zone, string message, string state="") {
        lock(_gate) {
            _journal.Enqueue(new(++_eventId,DateTimeOffset.Now,Limit(zone,48)!,Limit(message,160)!,Limit(state,32)!));
            while(_journal.Count>200) _journal.Dequeue();
            _revision++;
        }
    }
    public UiSnapshot Snapshot() {
        lock(_gate) return new(_revision,_options.Simulation,_running,_database,_product,_roll,_pallet,
            _markers.Values.OrderBy(m=>m.Id).ToArray(),_plcs.Values.ToArray(),_journal.Reverse().ToArray(),_history.ToArray(),_sync);
    }
    public bool AnyBusy { get { lock(_gate) return _markers.Values.Any(m=>m.Busy); } }
    private static string? Limit(string? value,int length)=>value is null?null:value[..Math.Min(value.Length,length)];
}
