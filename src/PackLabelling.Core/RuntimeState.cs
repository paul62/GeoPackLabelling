using PackLabelling.Contracts;

namespace PackLabelling.Core;

public sealed class RuntimeState {
    private readonly object _gate = new();
    private long _revision, _eventId;
    private readonly Dictionary<string,(DeviceAvailabilityView View,long Timestamp)> _availability=[];
    private readonly EquipmentOptions _options;
    public BatchCoordinator? Batches {get;private set;}
    public void UseBatchCoordinator(BatchCoordinator value){lock(_gate){Batches=value;_revision++;}}
    private bool _database;
    private const string StartupHold="Подтвердите партию для запуска маркировки.";
    private readonly Dictionary<MarkerId,string> _automaticHolds=[];
    private int _serviceWrites;
    private bool _configurationChanging,_configurationRestartRequired;
    private string? _configurationError,_changingArticle;
    private MarkingMode _marking;
    private readonly Action<MarkingMode>? _saveMarking;
    private readonly HashSet<MarkerId> _lineMarkers=[],_pendingDisable=[];
    private readonly Dictionary<UnitKind,int> _lineOperations=new(){{UnitKind.Roll,0},{UnitKind.Pallet,0}};
    private ProductData _product = new("100241", "Упаковочный материал", "261010-01", new DateOnly(2026,10,10));
    private UnitData? _roll, _pallet;
    private readonly Dictionary<MarkerId, MarkerView> _markers;
    private readonly Dictionary<string, PlcView> _plcs;
    private readonly Dictionary<string, PlcFrame> _frames = [];
    private readonly Dictionary<string,PlcDbSnapshot> _plcDb=[];
    public void ObservePlcDb(string id,PlcDbSnapshot value){lock(_gate)_plcDb[id]=value;}
    public PlcDbSnapshot? ReadPlcDb(string id){lock(_gate)return _plcDb.GetValueOrDefault(id);}
    public int BlowAfterSensorMs(PrintJob job){lock(_gate)
        return _previews.TryGetValue(job.Marker,out var info)&&info.JobId==job.Id?info.BlowAfterSensorMs:0;
    }
    private readonly Dictionary<string,(long Timestamp,DateTimeOffset Utc)> _heartbeatAt = [];
    private readonly Dictionary<string,int> _heartbeatTimeouts;
    public TimeProvider Clock { get; }
    public PlcTraceBuffer PlcTrace { get; }
    private readonly Queue<JournalEntry> _journal = new();
    private const int ApplicatorJournalCapacity = 200;
    private readonly Queue<ApplicatorJournalEntry> _applicatorAlarms = new(), _applicatorWork = new();
    private readonly Dictionary<MarkerId, ApplicatorAlarmView> _currentAlarms = [];
    private readonly HashSet<MarkerId> _lostApplicatorLinks=[];
    private readonly Dictionary<MarkerId, ApplicatorStep> _applicatorSteps = [];
    private PrintHistoryRow[] _history=[];
    private RollRecoveryView[] _rollRecoveries=[];
    private readonly Dictionary<MarkerId,LabelPreviewInfo> _previews=[];
    private ArticleSelectionView? _article;
    private readonly Dictionary<string,BatchChangeRequest> _batchChanges=[];
    public void RequireBatchChange(string line,UnitKind kind,uint sequence,string code) {lock(_gate){
        var next=new BatchChangeRequest(line,kind,sequence,code,_product.Code,Batches?.Current.Key,
            code.Trim()!=_product.Code.Trim()?"EKN линии отличается от выбранного.":Batches?.AdmissionReason(_product));
        if(_batchChanges.TryGetValue(line,out var previous)&&previous==next)return;
        _batchChanges[line]=next;_revision++;
        Log(kind==UnitKind.Roll?"Рулон":"Поддон",$"Смените партию: EKN линии {code}, выбран {_product.Code}.","Смена партии");
    }}
    public void Article(ArticleSelectionView value){lock(_gate){_article=value;_revision++;}}
    public void ClearPreview(MarkerId marker){lock(_gate){_previews.Remove(marker);_revision++;}}
    public void Preview(LabelPreviewInfo info){lock(_gate){_previews[info.Marker]=info;_revision++;}}
    private DatabaseSyncView _sync=new(false,0,null,"Синхронизация ещё не проверена");
    public void SetSynchronization(bool connected,long pending,DateTimeOffset? lastUtc,string? error) {
        lock(_gate) { _sync=new(connected,pending,lastUtc,Limit(error,500));_revision++; }
    }
    public void History(PrintHistoryRow[] rows){lock(_gate){_history=rows;_revision++;}}
    public void RollRecoveries(RollRecoveryView[] rows){lock(_gate){_rollRecoveries=rows;_revision++;}}
    public RuntimeState(EquipmentOptions options,TimeProvider? clock=null,MarkingMode? marking=null,Action<MarkingMode>? saveMarking=null) {
        _marking=marking??new();_saveMarking=saveMarking;
        foreach(var marker in Enum.GetValues<MarkerId>())_automaticHolds[marker]=StartupHold;
        _options = options;
        if(!options.Simulation)_product=new("","Артикул не выбран","",DateOnly.MinValue);
        Clock=clock??TimeProvider.System;
        PlcTrace=new(options.Plcs,Clock);
        _heartbeatTimeouts=PlcAreas.Expand(options.Plcs).ToDictionary(p=>p.Id,p=>p.HeartbeatTimeoutMs);
        _markers = Enum.GetValues<MarkerId>().ToDictionary(id => id, id => new MarkerView(id,
            id == MarkerId.Roll ? "Маркиратор" : id == MarkerId.PalletSide1 ? "Маркиратор 1" : "Маркиратор 2",
            id == MarkerId.Roll ? "" : id == MarkerId.PalletSide1 ? "Сторона 1" : "Сторона 2",
            "Ожидание", options.Simulation?"Готов":"Не проверен", "Нет связи", false, false, null));
        _plcs = PlcAreas.Expand(options.Plcs).ToDictionary(p => p.Id, p => new PlcView(p.Id,p.Role,false,DateTimeOffset.MinValue,null));
    }
    public IDisposable BeginServiceWrite(string plcId,string outputName) {
        lock(_gate) {
            ExpirePlcs();
            if(!MarkingStopped||_serviceWrites>0||_configurationChanging||_configurationRestartRequired||_lineOperations.Values.Any(n=>n>0)||
                _markers.Values.Any(m=>m.Busy||m.CanApply))
                throw new InvalidOperationException("Сервисное управление возможно только в безопасном останове без подготовленных этикеток.");
            if(!_plcs.TryGetValue(plcId,out var plc)||!plc.CanCommand||!_frames.TryGetValue(plcId,out var frame)||!frame.ServiceModeActive)
                throw new InvalidOperationException("ПЛК не подтвердил сервисный режим и устойчивую связь.");
            if(!frame.ServiceOutputs.Any(s=>s.Name==outputName))
                throw new InvalidOperationException("Выход не сконфигурирован для сервисного управления.");
            _serviceWrites++;_revision++;return new ServiceLease(this);
        }
    }
    private sealed class ServiceLease(RuntimeState owner):IDisposable {
        private int _disposed;
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)!=0)return;lock(owner._gate){owner._serviceWrites--;owner._revision++;}}
    }
    public bool ServiceWriteValid(string plcId,long generation,uint epoch) {
        lock(_gate) {
            ExpirePlcs();
            return MarkingStopped&&_serviceWrites>0&&!_configurationChanging&&!_configurationRestartRequired&&
                _plcs.TryGetValue(plcId,out var plc)&&plc.CanCommand&&plc.Generation==generation&&plc.RunEpoch==epoch&&
                _frames.TryGetValue(plcId,out var frame)&&frame.ServiceModeActive;
        }
    }
    public bool MarkingEnabled(UnitKind kind) {lock(_gate)return Enabled(kind);}
    public bool MarkingEnabled(MarkerId marker) {lock(_gate)return _marking.IsEnabled(marker);}
    public PcPlcStatus PcStatus(PlcRole role,uint heartbeat,uint epoch,byte area=0) {lock(_gate){
        ExpirePlcs();
        var marker=MarkerFor(role==PlcRole.PalletLine&&area==1?PlcRole.PalletSide2Line:role);
        bool managesPrinter=(role is PlcRole.RollApplicator or PlcRole.PalletSide1Applicator or PlcRole.PalletSide2Applicator)&&
            _options.Markers.Any(x=>x.Id==marker&&x.Transport=="WindowsDriver");
        return new(heartbeat,epoch,_marking.IsEnabled(marker),AutomaticBlockReason(marker) is null,area,
            managesPrinter,managesPrinter&&AvailabilityView(NetworkDeviceKind.Printer,marker.ToString())?.Status==DeviceProbeStatus.Reachable);
    }}
    public bool MarkingStopped {get{lock(_gate)return !_marking.RollEnabled&&!Enabled(UnitKind.Pallet);}}
    public void PcStatusSent(string id,PcPlcStatus sent) {lock(_gate){
        if(!_plcs.TryGetValue(id,out var plc)||!plc.Connected||plc.RunEpoch!=sent.RunEpoch)return;
        var exchange=plc.Exchange??new(null,null,null,null,[]);
        _plcs[id]=plc with{Exchange=exchange with{PcHeartbeat=sent.Heartbeat,PcStatusSentUtc=Clock.GetUtcNow(),MarkingEnabled=sent.MarkingEnabled,AutomaticEnabled=sent.AutomaticEnabled}};
        _revision++;
    }}
    public bool AwaitingStartupConfirmation(MarkerId marker){lock(_gate)return _automaticHolds.GetValueOrDefault(marker)==StartupHold;}
    public bool AutomaticEnabled(UnitKind kind,bool frozenContinuation=false) {lock(_gate){ExpirePlcs();return AutomaticBlockReason(kind,ignoreBatch:frozenContinuation) is null;}}
    public bool AutomaticEnabled(MarkerId marker,bool frozenContinuation=false) {lock(_gate){ExpirePlcs();return AutomaticBlockReason(marker,ignoreBatch:frozenContinuation) is null;}}
    private static UnitKind KindFor(MarkerId marker)=>marker==MarkerId.Roll?UnitKind.Roll:UnitKind.Pallet;
    private static MarkerId MarkerFor(PlcRole role)=>role switch {
        PlcRole.RollLine or PlcRole.RollApplicator=>MarkerId.Roll,
        PlcRole.PalletLine or PlcRole.PalletSide1Applicator=>MarkerId.PalletSide1,
        PlcRole.PalletSide2Line or PlcRole.PalletSide2Applicator=>MarkerId.PalletSide2,
        _=>throw new ArgumentOutOfRangeException(nameof(role))
    };
    private static MarkerId[] MarkersFor(UnitKind kind)=>kind switch {
        UnitKind.Roll=>[MarkerId.Roll],UnitKind.Pallet=>[MarkerId.PalletSide1,MarkerId.PalletSide2],
        _=>throw new ArgumentOutOfRangeException(nameof(kind))
    };
    private string? AutomaticBlockReason(UnitKind kind,bool ignoreBatch=false) {
        var markers=MarkersFor(kind).Where(_marking.IsEnabled).ToArray();
        if(markers.Length==0)return "Маркировка отключена.";
        string? reason=null;
        foreach(var marker in markers) {
            var blocked=AutomaticBlockReason(marker,ignoreBatch:ignoreBatch);
            if(blocked is null)return null;
            reason??=blocked;
        }
        return reason;
    }
    private string? AutomaticBlockReason(MarkerId marker,bool ignoreHold=false,bool ignoreBatch=false) {
        var kind=KindFor(marker);
        if(!_marking.IsEnabled(marker))return "Маркировка отключена.";
        if(_changingArticle==_product.Code)return "Обновляется выбранный артикул.";
        if(ConfigurationBlocked)return "Перезапустите службу для применения настроек.";
        if(_serviceWrites>0)return "Выполняется сервисная команда.";
        if(!_database)return "Нет связи с локальной SQL-базой.";
        if(!ignoreBatch&&string.IsNullOrWhiteSpace(_product.Code))return "Подтвердите артикул и партию по запросу линии.";
        if(!ignoreHold&&_automaticHolds.TryGetValue(marker,out var reason))return reason;
        if(!ignoreBatch&&_batchChanges.Values.Any(x=>x.Kind==kind&&_plcs.TryGetValue(x.LineId,out var line)&&_marking.IsEnabled(MarkerFor(line.Role))))return "Смените партию по запросу линии.";
        if(!ignoreBatch&&Batches?.AdmissionReason(_product) is {} batchReason)return batchReason;
        if(_rollRecoveries.Any(x=>x.Marker==marker))return "Подтвердите результат неудачного нанесения.";
        var plcs=_plcs.Values.Where(p=>MarkerFor(p.Role)==marker).ToArray();
        if(plcs.Length==0)return "ПЛК для этой группы маркировки не настроены.";
        if(plcs.FirstOrDefault(p=>!p.CanCommand) is {} unavailable) {
            return $"{DeviceAvailabilityText.Role(unavailable.Role)} ({unavailable.Id}) · нет связи.";
        }
        foreach(var plc in plcs) {
            if(!_frames.TryGetValue(plc.Id,out var frame))continue;
            if(frame.ServiceModeActive)return $"{DeviceAvailabilityText.Role(plc.Role)} ({plc.Id}) · включён сервисный режим.";
            if(frame.Fault)return $"{DeviceAvailabilityText.Role(plc.Role)} ({plc.Id}) · авария {(ushort)frame.FaultCode}.";
        }
        if(_markers[marker].Error is not null)return "Проверьте результат и сбросьте ошибку аппликатора.";
        return null;
    }
    public void HoldAutomatic(MarkerId marker,string reason) {lock(_gate){
        if(_automaticHolds.TryGetValue(marker,out var previous)&&previous==reason)return;
        _automaticHolds[marker]=reason;_revision++;
    }}
    private bool Enabled(UnitKind kind)=>MarkersFor(kind).Any(_marking.IsEnabled);
    private bool CanChangeMarking(UnitKind kind)=>!ConfigurationBlocked&&_lineOperations[kind]==0&&MarkersFor(kind).All(CanChangeMarker);
    private bool CanChangeMarker(MarkerId marker)=>!ConfigurationBlocked&&!_lineMarkers.Contains(marker)&&!_markers[marker].Busy&&!_markers[marker].CanApply;
    public bool ConfigurationBlocked {get{lock(_gate)return _configurationChanging||_configurationRestartRequired;}}
    public IDisposable BeginConfigurationChange() {lock(_gate) {
        if(!MarkingStopped||_configurationChanging||AnyBusy||_markers.Values.Any(m=>m.CanApply))
            throw new InvalidOperationException("Для изменения настроек отключите маркировку рулона и поддона и завершите все задания и подготовленные отпечатки.");
        _configurationChanging=true;_revision++;return new ConfigurationLease(this);
    }}
    private sealed class ConfigurationLease(RuntimeState owner):IDisposable {
        private int _disposed;
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)!=0)return;lock(owner._gate){owner._configurationChanging=false;owner._revision++;}}
    }
    public void ConfigurationSaved(bool uncertain=false){lock(_gate){_configurationRestartRequired=true;
        _configurationError=uncertain?"Сохранение адресов не подтверждено. Перезапустите службу, чтобы перечитать настройки из локальной БД.":null;_revision++;}}
    public void SetMarking(UnitKind kind,bool enabled,MarkerId? marker=null) {
        lock(_gate) {
            if(marker is {} selected&&KindFor(selected)!=kind)throw new ArgumentException("Маркиратор не относится к этому типу изделия.");
            var affected=(marker is {} id?new[]{id}:MarkersFor(kind)).Where(id=>_marking.IsEnabled(id)!=enabled).ToArray();
            if(affected.Length==0)return;
            if(marker is {} waiting&&!enabled&&!ConfigurationBlocked&&!CanChangeMarker(waiting)) {
                if(_pendingDisable.Contains(waiting))return;
                _saveMarking?.Invoke(WithMarkerMode(PendingMarkingMode(_marking),waiting,false));
                _pendingDisable.Add(waiting);
                _revision++;
                Log(MarkingSource(waiting),"Маркировка отключится после завершения текущего задания.","Ожидание");
                return;
            }
            if(marker is {} single?!CanChangeMarker(single):!CanChangeMarking(kind))
                throw new InvalidOperationException("Завершите задание и нанесение подготовленного отпечатка перед переключением маркировки.");
            var next=_marking;
            foreach(var side in affected)next=WithMarkerMode(next,side,enabled);
            if(enabled) {
                var previous=_marking;
                try {
                    _marking=next;ExpirePlcs();
                    foreach(var side in affected.Where(side=>marker.HasValue||_plcs.Values.Any(p=>MarkerFor(p.Role)==side)))
                        if(AutomaticBlockReason(side,ignoreHold:true,ignoreBatch:Batches is not null) is {} reason)throw new InvalidOperationException(reason);
                } finally {_marking=previous;}
            }
            _saveMarking?.Invoke(PendingMarkingMode(next));
            _marking=next;
            foreach(var side in affected) {
                if(enabled)_automaticHolds.Remove(side);
                else ClearMarkerBatchChanges(side);
                _pendingDisable.Remove(side);
            }
            _revision++;
            string source=marker switch {MarkerId.PalletSide1=>"Поддон · сторона 1",MarkerId.PalletSide2=>"Поддон · сторона 2",_=>kind==UnitKind.Roll?"Рулон":"Поддон"};
            Log(source,enabled?"Маркировка включена.":"Маркировка отключена. Новые необработанные запросы линии будут подтверждены без печати и нанесения.",enabled?"Включено":"Отключено");
        }
    }
    private static MarkingMode WithMarkerMode(MarkingMode mode,MarkerId marker,bool enabled) {
        if(marker==MarkerId.Roll)return mode with{RollEnabled=enabled};
        bool side1=marker==MarkerId.PalletSide1?enabled:mode.IsEnabled(MarkerId.PalletSide1);
        bool side2=marker==MarkerId.PalletSide2?enabled:mode.IsEnabled(MarkerId.PalletSide2);
        return mode with{PalletSide1Enabled=side1,PalletSide2Enabled=side2,PalletEnabled=side1||side2};
    }
    private MarkingMode PendingMarkingMode(MarkingMode mode) {
        foreach(var side in _pendingDisable)mode=WithMarkerMode(mode,side,false);
        return mode;
    }
    private static string MarkingSource(MarkerId marker)=>marker switch {
        MarkerId.Roll=>"Рулон",MarkerId.PalletSide1=>"Поддон · сторона 1",_=>"Поддон · сторона 2"
    };
    private void ClearMarkerBatchChanges(MarkerId marker) {
        foreach(var line in _batchChanges.Keys.Where(line=>_plcs.TryGetValue(line,out var plc)&&MarkerFor(plc.Role)==marker).ToArray())
            _batchChanges.Remove(line);
    }
    private void ApplyPendingDisable(MarkerId marker) {
        if(!_pendingDisable.Contains(marker)||!CanChangeMarker(marker))return;
        _pendingDisable.Remove(marker);
        _marking=WithMarkerMode(_marking,marker,false);
        ClearMarkerBatchChanges(marker);
        Log(MarkingSource(marker),"Маркировка отключена. Новые запросы будут подтверждены без печати и нанесения.","Отключено");
    }
    public bool LineBusy(UnitKind kind){lock(_gate)return _lineOperations[kind]>0;}
    public bool TryReserveMarker(MarkerId id,bool lineOwned=false,bool requiresMarking=true,bool continuePrepared=false) {
        lock(_gate) {
            var kind=id==MarkerId.Roll?UnitKind.Roll:UnitKind.Pallet;
            if(ConfigurationBlocked||_serviceWrites>0||(requiresMarking&&(_changingArticle==_product.Code||!_marking.IsEnabled(id)||(!lineOwned&&!continuePrepared&&_pendingDisable.Contains(id))))||_markers[id].Busy||(!lineOwned&&_lineOperations[kind]>0)||(lineOwned&&!_lineMarkers.Contains(id)))return false;
            _markers[id]=_markers[id] with{Busy=true};_revision++;return true;
        }
    }
    public IDisposable? TryBeginLine(UnitKind kind,MarkerId? marker=null,bool automatic=false,bool bypass=false,bool frozenContinuation=false) {
        lock(_gate) {
            bool enabled=marker is {} side?_marking.IsEnabled(side):Enabled(kind);
            string? blocked=automatic?(marker is {} target?AutomaticBlockReason(target,ignoreBatch:frozenContinuation):AutomaticBlockReason(kind,ignoreBatch:frozenContinuation)):null;
            if(_serviceWrites>0||ConfigurationBlocked||enabled==bypass||blocked is not null)return null;
            if(marker is {} id) {
                if(_lineMarkers.Contains(id)||_pendingDisable.Contains(id)||_markers[id].Busy||_markers[id].CanApply)return null;
                _lineMarkers.Add(id);
            } else if(!CanChangeMarking(kind))return null;
            _lineOperations[kind]++;_revision++;return new LineLease(this,kind,marker);
        }
    }
    private sealed class LineLease(RuntimeState owner,UnitKind kind,MarkerId? marker):IDisposable {
        private int _disposed;
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)!=0)return;lock(owner._gate){owner._lineOperations[kind]--;if(marker is {} id){owner._lineMarkers.Remove(id);owner.ApplyPendingDisable(id);}owner._revision++;}}
    }
    public bool Running {get{lock(_gate){ExpirePlcs();return AutomaticBlockReason(UnitKind.Roll) is null||AutomaticBlockReason(UnitKind.Pallet) is null;}}}
    public void SetDatabase(bool value) { lock (_gate) { if (_database != value) { if(_database&&!value)foreach(var marker in Enum.GetValues<MarkerId>())HoldAutomatic(marker,"Потеряна связь с SQL. Проверьте результат и выключите/включите маркировку.");_database=value; _revision++; } } }
    public void SetProduct(ProductData product) { lock (_gate) { _roll=null;_pallet=null;_previews.Clear();_product=product;foreach(var id in _batchChanges.Keys.ToArray()){if(_batchChanges[id].LineProductCode.Trim()==product.Code.Trim())_batchChanges.Remove(id);else _batchChanges[id]=_batchChanges[id] with{SelectedProductCode=product.Code};} _revision++; } }
    public void TryRestoreConfirmedProduct(ProductData product,Action select) {lock(_gate){
        if(_changingArticle==product.Code||!string.IsNullOrWhiteSpace(_product.Code)||AnyBusy||_markers.Values.Any(m=>m.CanApply)||ConfigurationBlocked)return;
        select();SetProduct(product);
    }}
    public PlcPermit RequireBatchProduct(BatchChangeRequest expected,long? generation=null,uint? epoch=null) {lock(_gate) {
        if(Batches is null&&!MarkingStopped)throw new InvalidOperationException("Для смены партии отключите маркировку рулона и поддона.");
        Batches?.RequireCurrent(expected);
        if(!_batchChanges.TryGetValue(expected.LineId,out var current) || current!=expected || _product.Code!=expected.SelectedProductCode)
            throw new InvalidOperationException("Запрос смены партии изменился. Повторите поиск по текущему коду линии.");
        var permit=RequirePlc(expected.LineId,generation,epoch);
        var role=expected.Kind==UnitKind.Roll?PlcRole.RollLine:PlcRole.PalletLine;
        if((_plcs[expected.LineId].Role!=role && !(expected.Kind==UnitKind.Pallet&&_plcs[expected.LineId].Role==PlcRole.PalletSide2Line)) || !permit.Frame.Request || permit.Frame.RequestSequence!=expected.RequestSequence || permit.Frame.ProductCode.Trim()!=expected.LineProductCode)
            throw new InvalidOperationException("Код продукта или запрос линии изменился. Повторите поиск.");
        return permit;
    }}
    public void ConfirmBatchProduct(BatchChangeRequest expected,PlcPermit original,ProductData product,Action selectArticle) {lock(_gate) {
        RequireBatchProduct(expected,original.Generation,original.Frame.RunEpoch);
        if(!_database || AnyBusy || _markers.Values.Any(m=>m.CanApply))
            throw new InvalidOperationException("Завершите текущие задания и проверьте локальную базу перед сменой партии.");
        if(product.Code!=expected.LineProductCode)throw new InvalidDataException("Артикул не соответствует коду продукта линии.");
        // Commit both the production article and UI product under the same state lock.
        selectArticle();SetProduct(product);
        foreach(var marker in MarkersFor(expected.Kind))
            if(_automaticHolds.GetValueOrDefault(marker)==StartupHold)_automaticHolds.Remove(marker);
    }}
    public IDisposable BeginArticleIdentityChange(string key) {lock(_gate) {
        if(_changingArticle is not null||(_product.Code==key&&(AnyBusy||_markers.Values.Any(m=>m.CanApply))))
            throw new InvalidOperationException("Завершите задания и нанесение подготовленных этикеток для выбранного артикула.");
        _changingArticle=key;_revision++;return new ArticleIdentityLease(this);
    }}
    private sealed class ArticleIdentityLease(RuntimeState owner):IDisposable {
        public void Dispose(){lock(owner._gate){owner._changingArticle=null;owner._revision++;}}
    }
    public void ClearChangedArticle(string key,Action clearArticle) {lock(_gate) {
        if(_product.Code!=key)return;
        clearArticle();_article=null;
        SetProduct(new("","Артикул не выбран","",DateOnly.MinValue));
    }}
    public void SetUnit(UnitData unit) { lock (_gate) {
        foreach(var p in _previews.Values.Where(p=>(p.Marker==MarkerId.Roll)==(unit.Kind==UnitKind.Roll) && p.UnitSha256!=LabelIdentity.UnitHash(unit)).ToArray())_previews.Remove(p.Marker);
        if(unit.Kind==UnitKind.Roll) _roll=unit; else _pallet=unit; _revision++;
    } }
    public void PlcCpu(string id,PlcCpuStatus status) {
        lock(_gate){
            var previous=_plcs[id].Cpu;
            _plcs[id]=_plcs[id] with{Cpu=status};_revision++;
            var previousMode=previous?.Mode??PlcCpuMode.Unknown;
            if(previousMode!=status.Mode&&(previousMode!=PlcCpuMode.Unknown||status.Mode!=PlcCpuMode.Run))
                Log(id,$"ЦПУ: {previousMode} → {status.Mode}; S7.Net: "+
                    (status.ResponseCode is {} code?$"0x{code:X2}":"—")+
                    $"; ответ: {status.ReadUtc:O}"+(status.Error is {} error?"; "+error:""),"Режим ЦПУ");
        }
    }
    public void Plc(string id, PlcFrame? frame, PlcLiveness? health=null,string? error=null,bool protocolError=false) {
        lock (_gate) {
            ExpirePlcs();
            if(frame is not null && health is null)throw new ArgumentException("PLC frames require a liveness observation.");
            var old=_plcs[id];
            if(frame is not null&&_batchChanges.TryGetValue(id,out var mismatch)) {
                if(!frame.Request||frame.RequestSequence!=mismatch.RequestSequence||frame.ProductCode.Trim()!=mismatch.LineProductCode||
                    frame.ProductCode.Trim()==_product.Code.Trim()&&Batches?.AdmissionReason(_product) is null)_batchChanges.Remove(id);
                else _batchChanges[id]=mismatch with{RequestSequence=frame.RequestSequence,LineProductCode=frame.ProductCode.Trim(),SelectedProductCode=_product.Code};
            }
            var execution=frame is null?(protocolError?PlcExecutionState.ProtocolError:PlcExecutionState.NoConnection):health!.Execution;
            bool allowed=frame is not null&&execution==PlcExecutionState.Running;
            if(allowed && (!frame!.ProgramRunning||frame.RunEpoch==0))throw new ArgumentException("Invalid RUN observation.");
            bool interrupted=old.CanCommand&&(!allowed||old.RunEpoch!=frame!.RunEpoch);
            string? reason=Limit(error??health?.Error,500);
            if(frame is not null && reason is not null && (execution is PlcExecutionState.HeartbeatLost or PlcExecutionState.Stopped)
                && (execution!=old.Execution || reason!=old.Error)) {
                var physical=_options.Plcs.FirstOrDefault(device=>device.Id==id || PlcAreas.HasSecond(device)&&PlcAreas.SecondId(device.Id)==id);
                if(physical is not null)
                    PlcTrace.Add(physical,PlcTraceDirection.Error,"Контроль обмена",$"{id} · {reason}");
            }
            _plcs[id] = old with { Connected=frame is not null,LastSeen=frame is null?old.LastSeen:Clock.GetUtcNow(),
                Error=reason,Execution=execution,Heartbeat=frame?.Heartbeat,RunEpoch=frame?.RunEpoch,
                Generation=old.Generation+(interrupted?1:0),Exchange=frame is null?null:
                    new(old.RunEpoch==frame.RunEpoch?old.Exchange?.PcHeartbeat:null,old.RunEpoch==frame.RunEpoch?old.Exchange?.PcStatusSentUtc:null,
                        old.RunEpoch==frame.RunEpoch?old.Exchange?.MarkingEnabled:null,old.RunEpoch==frame.RunEpoch?old.Exchange?.AutomaticEnabled:null,
                        [new("Запрос",frame.Request),new("Готов",frame.Ready),new("Этикетка готова",frame.LabelReady),new("Запрос нанесения",frame.ApplyRequest),new("Печать завершена",frame.PrintFinished),new("Авария",frame.Fault)],
                        frame.PcHeartbeatHealthy,frame.ProductCode,frame.ProgramRunning?frame.CpuErrorActive:null,frame.ProgramRunning?frame.CpuRunActive:null) };
            if(allowed){_frames[id]=frame!;_heartbeatAt[id]=(health!.LastHeartbeatTimestamp,health.LastHeartbeatUtc);}
            else {_frames.Remove(id);_heartbeatAt.Remove(id);}
            if(interrupted)PauseForPlc(id,reason??"Изменился запуск ПЛК.");
            foreach(var m in _options.Markers.Where(m => m.ApplicatorPlcId==id)) {
                var v = _markers[m.Id];
                ObserveApplicatorLink(m.Id,execution,reason);
                ObserveApplicator(m.Id,allowed?frame:null);
                string phase=v.Busy&&allowed?frame!.Cycle switch {ApplicatorStep.Forward=>"Ход вперёд",ApplicatorStep.Returning=>"Возврат",_=>v.Phase}:v.Phase;
                _markers[m.Id]=v with { Applicator=!allowed?ExecutionText(execution):frame!.Fault?"Ошибка":frame.Cycle switch {
                        ApplicatorStep.AirAssist=>"Поддув",ApplicatorStep.Printing=>"Печать",ApplicatorStep.Forward=>"Ход вперёд",
                        ApplicatorStep.Returning=>"Возврат",_=>frame.LabelReady?"Отпечаток готов":frame.Ready?"Готов":"Ожидание"},
                    CanApply=allowed&&!frame!.Fault&&frame.LabelReady&&frame.LabelPresent&&v.CanApply,Phase=phase };
                ApplyPendingDisable(m.Id);
            }
            _revision++;
        }
    }
    public PlcFrame? Frame(string id) { lock(_gate){ExpirePlcs();return _frames.GetValueOrDefault(id);} }
    public PlcPermit RequirePlc(string id,long? expectedGeneration=null,uint? expectedRunEpoch=null) {
        lock(_gate) {
            ExpirePlcs();var view=_plcs[id];
            if(!view.CanCommand||!_frames.TryGetValue(id,out var frame))throw new IOException($"ПЛК {id}: {view.Error??ExecutionText(view.Execution)}");
            if((expectedGeneration.HasValue&&view.Generation!=expectedGeneration.Value)||
                (expectedRunEpoch.HasValue&&frame.RunEpoch!=expectedRunEpoch.Value))
                throw new IOException($"ПЛК {id}: задание относится к прежнему соединению или запуску; требуется проверка результата.");
            return new(frame,view.Generation);
        }
    }
    private void ExpirePlcs() {
        long now=Clock.GetTimestamp();
        var utc=Clock.GetUtcNow();
        foreach(var id in _heartbeatAt.Keys.ToArray()) {
            var seen=_heartbeatAt[id];var timeout=TimeSpan.FromMilliseconds(_heartbeatTimeouts[id]);
            if(Clock.GetElapsedTime(seen.Timestamp,now)<timeout&&utc-seen.Utc<timeout)continue;
            var view=_plcs[id];
            if(!view.CanCommand)continue;
            const string reason="Истёк срок подтверждения heartbeat ПЛК.";
            _plcs[id]=view with {Execution=PlcExecutionState.HeartbeatLost,Error=reason,Generation=view.Generation+1,Exchange=null};
            _frames.Remove(id);_heartbeatAt.Remove(id);
            foreach(var m in _options.Markers.Where(m=>m.ApplicatorPlcId==id)) {
                _markers[m.Id]=_markers[m.Id] with {Applicator="НЕТ СВЯЗИ",CanApply=false};
                ObserveApplicatorLink(m.Id,PlcExecutionState.HeartbeatLost,reason);
                ObserveApplicator(m.Id,null);
            }
            PauseForPlc(id,reason);_revision++;
        }
    }
    private void PauseForPlc(string id,string reason) {
        HoldAutomatic(MarkerFor(_plcs[id].Role),reason+" Проверьте результат и выключите/включите маркировку этого узла.");
        Log(id,reason+" Проверьте результат и выключите/включите маркировку этого узла.","Контроль ПЛК");
    }
    private static string ExecutionText(PlcExecutionState state)=>DeviceAvailabilityText.Execution(state);
    public void Marker(MarkerId id, Func<MarkerView,MarkerView> update) { lock(_gate) { var v=update(_markers[id]);_markers[id]=v with{Error=Limit(v.Error,500)};ApplyPendingDisable(id);_revision++; } }
    public void Log(string zone, string message, string state="") {
        lock(_gate) {
            _journal.Enqueue(new(++_eventId,DateTimeOffset.Now,Limit(zone,48)!,Limit(message,160)!,Limit(state,32)!));
            while(_journal.Count>200) _journal.Dequeue();
            _revision++;
        }
    }
    public void LogApplicatorWork(MarkerId id, string zone, string message, string state) {
        lock(_gate) {
            Log(zone,message,state);
            AddApplicatorEntry(_applicatorWork,id,state,message);
        }
    }
    public void ServiceOutputSent(string plcId, string output, bool active) {
        lock(_gate) {
            string command = output+" = "+(active?"ВКЛ":"ВЫКЛ");
            Log(plcId,"Сервисная команда: "+command+". Проверьте фактическое состояние выхода.","Сервис");
            foreach(var marker in _options.Markers.Where(m=>m.ApplicatorPlcId==plcId))
                AddApplicatorEntry(_applicatorWork,marker.Id,"Команда отправлена",command);
        }
    }
    private void ObserveApplicatorLink(MarkerId marker,PlcExecutionState execution,string? reason) {
        if(execution==PlcExecutionState.Running) {
            if(_lostApplicatorLinks.Remove(marker))
                AddApplicatorEntry(_applicatorAlarms,marker,"Связь восстановлена","Обмен с ПЛК аппликатора подтверждён.");
        } else if(execution is PlcExecutionState.NoConnection or PlcExecutionState.ProtocolError or PlcExecutionState.HeartbeatLost) {
            if(_lostApplicatorLinks.Add(marker))
                AddApplicatorEntry(_applicatorAlarms,marker,"Нет связи",reason??"Потерян обмен с ПЛК аппликатора.");
        }
    }
    private void ObserveApplicator(MarkerId id, PlcFrame? frame) {
        var last = _currentAlarms.GetValueOrDefault(id) ?? new ApplicatorAlarmView(id,false);
        if(frame is null) {
            // Keep the last confirmed alarm so a communications outage does not clear it.
            _currentAlarms[id] = last with { Known = false };
            _applicatorSteps.Remove(id);
            return;
        }
        ushort? code = frame.Fault ? (ushort)frame.FaultCode : null;
        string? message = frame.Fault ? ApplicatorAlarms.Text(frame.FaultCode) : null;
        if(last.Code != code) {
            if(last.Code is {} previous)
                AddApplicatorEntry(_applicatorAlarms,id,"Снята",$"{previous} · {last.Message}");
            if(code is {} current) {
                AddApplicatorEntry(_applicatorAlarms,id,"Возникла",$"{current} · {message}");
                Log(_markers[id].Title,message!,"Авария");
            }
        }
        _currentAlarms[id] = new(id,true,code,message);
        bool hadStep = _applicatorSteps.TryGetValue(id,out var prior);
        _applicatorSteps[id] = frame.Cycle;
        if(hadStep && prior == frame.Cycle) return;
        string? phase = frame.Cycle switch {
            ApplicatorStep.Idle when hadStep => "Ожидание",
            ApplicatorStep.AirAssist => "Поддув",
            ApplicatorStep.Printing => "Печать",
            ApplicatorStep.AwaitingApply => "Этикетка на подушке",
            ApplicatorStep.Forward => "Ход вперёд",
            ApplicatorStep.Returning => "Возврат",
            _ => null
        };
        if(phase is not null) AddApplicatorEntry(_applicatorWork,id,"Цикл ПЛК",phase);
    }
    private void AddApplicatorEntry(Queue<ApplicatorJournalEntry> journal, MarkerId id, string state, string message) {
        journal.Enqueue(new(++_eventId,Clock.GetUtcNow(),id,state,Limit(message,500)!));
        if(journal.Count>ApplicatorJournalCapacity) journal.Dequeue();
    }
    public ApplicatorJournalView ReadApplicatorJournal() {
        lock(_gate) {
            ExpirePlcs();
            return new(_applicatorAlarms.Reverse().ToArray(),_applicatorWork.Reverse().ToArray());
        }
    }
    public void Availability(DeviceProbeTarget target,DeviceProbeResult result) {
        lock(_gate) {
            string key=target.Kind+"/"+target.Id;_availability.TryGetValue(key,out var old);var utc=Clock.GetUtcNow();
            var view=new DeviceAvailabilityView(target.Kind,target.Id,target.Endpoint,result.Method,result.Status,utc,
                result.Status==DeviceProbeStatus.Reachable?utc:old.View?.LastSuccessUtc,result.RoundTripMs,Limit(result.Error,500));
            _availability[key]=(view,Clock.GetTimestamp());_revision++;
            if(old.View is not null&&old.View.Status!=view.Status)Log(target.Id,DeviceAvailabilityText.Status(view.Status)+" · "+view.Method+(view.Error is {} e?": "+e:""),"Доступность");
        }
    }
    private DeviceAvailabilityView? AvailabilityView(NetworkDeviceKind kind,string id) {
        if(_options.Simulation||(!_options.Availability.Enabled&&(kind!=NetworkDeviceKind.Printer||
            !_options.Markers.Any(m=>m.Id.ToString()==id&&m.Transport=="WindowsDriver"))))return null;
        const string suffix="/side-2";if(kind==NetworkDeviceKind.Plc&&!_options.Plcs.Any(p=>p.Id==id)&&id.EndsWith(suffix,StringComparison.Ordinal))id=id[..^suffix.Length];
        if(!_availability.TryGetValue(kind+"/"+id,out var saved))return new(kind,id,"","Проверка",DeviceProbeStatus.Unknown);
        if(Clock.GetElapsedTime(saved.Timestamp)>=TimeSpan.FromMilliseconds(_options.Availability.ExpiryMs)||Clock.GetUtcNow()-saved.View.CheckedUtc>=TimeSpan.FromMilliseconds(_options.Availability.ExpiryMs))
            return saved.View with{Status=DeviceProbeStatus.Unknown,Error="Результат проверки устарел."};
        return saved.View;
    }
    private OperatorProblem[] ActiveProblems() {
        if(_options.Simulation)return [];
        var problems=new List<OperatorProblem>();
        foreach(var line in _plcs.Values.Where(p=>p.Role is PlcRole.RollLine or PlcRole.PalletLine or PlcRole.PalletSide2Line)) {
            var marker=MarkerFor(line.Role);
            if(!_marking.IsEnabled(marker)||!_frames.TryGetValue(line.Id,out var request)||!request.Request)continue;
            var equipment=_options.Markers.SingleOrDefault(m=>m.Id==marker);
            var applicator=equipment is null?null:_frames.GetValueOrDefault(equipment.ApplicatorPlcId);
            string? reason=request.RequestSequence==0?"Запрос без номера.":!ArticleProductionRepository.ValidEkn(request.ProductCode.Trim())?"Неверный EKN.":
                request.Fault?"Авария линии.":_batchChanges.ContainsKey(line.Id)?null:AutomaticBlockReason(marker);
            if(reason is null&&!_batchChanges.ContainsKey(line.Id)&&_lineOperations[KindFor(marker)]==0&&applicator is {Ready:false,Cycle:ApplicatorStep.Idle}) {
                reason=!applicator.HomePosition?"Аппликатор не дома.":applicator.LabelPresent?"Подушка занята.":
                    applicator.PadContact||applicator.LowerPosition?"Проверьте датчики аппликатора.":
                    equipment?.Transport=="WindowsDriver"&&AvailabilityView(NetworkDeviceKind.Printer,marker.ToString())?.Status!=DeviceProbeStatus.Reachable?
                        "Очередь принтера недоступна.":"Аппликатор не готов.";
            }
            if(reason is not null)problems.Add(new(line.Id,DeviceAvailabilityText.Role(line.Role)+" · "+reason));
        }
        foreach(var marker in _markers.Values.Where(m=>!m.Busy&&m.Error is not null))
            problems.Add(new(marker.Id.ToString(),_markers[marker.Id].Title+" · "+Limit(marker.Error,180)));
        return problems.ToArray();
    }
    public UiSnapshot Snapshot() {
        lock(_gate) {ExpirePlcs();return new(_revision,_options.Simulation,Running,_database,_product,_roll,_pallet,
            _markers.Values.OrderBy(m=>m.Id).Select(MarkerSnapshot).ToArray(),
            _plcs.Values.Select(p=>p with{Availability=AvailabilityView(NetworkDeviceKind.Plc,p.Id)}).ToArray(),_journal.Reverse().ToArray(),_history.ToArray(),_sync,_previews.Values.OrderBy(p=>p.Marker).ToArray(),_article,new(_marking.RollEnabled,Enabled(UnitKind.Pallet),CanChangeMarking(UnitKind.Roll),CanChangeMarking(UnitKind.Pallet),_lineOperations[UnitKind.Roll]>0,_lineOperations[UnitKind.Pallet]>0,AutomaticBlockReason(UnitKind.Roll) is null,AutomaticBlockReason(UnitKind.Pallet) is null,AutomaticBlockReason(UnitKind.Roll),AutomaticBlockReason(UnitKind.Pallet),_marking.IsEnabled(MarkerId.PalletSide1),_marking.IsEnabled(MarkerId.PalletSide2),_pendingDisable.Contains(MarkerId.Roll),_pendingDisable.Contains(MarkerId.PalletSide1),_pendingDisable.Contains(MarkerId.PalletSide2)),_batchChanges.Values.ToArray(),new(_options.LineNumber,_configurationChanging,_configurationRestartRequired,_configurationError),
            _plcs.Values.Select(plc=>_frames.TryGetValue(plc.Id,out var f)?
                new PlcServiceIoView(plc.Id,f.ServiceModeActive,f.ServiceInputs,f.ServiceOutputs):
                new PlcServiceIoView(plc.Id,false,[],[])).ToArray(),_rollRecoveries.ToArray(),WireJson.ApplicationSettingsVersion,
            _currentAlarms.Values.Select(alarm=>alarm.Known?alarm:new ApplicatorAlarmView(alarm.Marker,false)).ToArray(),ActiveProblems());}
    }
    private MarkerView MarkerSnapshot(MarkerView marker) {
        string id=_options.Markers.SingleOrDefault(m=>m.Id==marker.Id)?.ApplicatorPlcId??"";
        string applicator=_plcs.TryGetValue(id,out var plc)&&!plc.CanCommand?
            DeviceAvailabilityText.Plc((plc with{Availability=AvailabilityView(NetworkDeviceKind.Plc,id)}).Communication):marker.Applicator;
        var alarm=_currentAlarms.GetValueOrDefault(marker.Id);
        return marker with {
            Applicator=applicator,
            Availability=AvailabilityView(NetworkDeviceKind.Printer,marker.Id.ToString()),
            Error=alarm is {Known:true,Message:{} message}?message:marker.Error
        };
    }
    public bool AnyBusy { get { lock(_gate) return _markers.Values.Any(m=>m.Busy)||_lineOperations.Values.Any(n=>n>0)||_serviceWrites>0; } }
    private static string? Limit(string? value,int length)=>value is null?null:value[..Math.Min(value.Length,length)];
}





