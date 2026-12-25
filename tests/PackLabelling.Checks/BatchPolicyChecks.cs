using System.Globalization;
using System.Text.Json;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;

internal static class BatchPolicyChecks {
    private static void Check(bool value,string message){if(!value)throw new Exception(message);}
    public static Task ShiftEdges() {
        var p=new BatchPolicyOptions{TimeZoneId="UTC"};p.Validate();
        DateTimeOffset At(int day,int hour,int minute)=>new(2026,11,day,hour,minute,0,TimeSpan.Zero);
        var before=p.Shift(At(10,7,59));var day=p.Shift(At(10,8,0));var night=p.Shift(At(10,20,0));
        Check(before.StartLocal==new DateTime(2026,11,9,20,0,0)&&day.StartLocal==new DateTime(2026,11,10,8,0,0)&&night.StartLocal==new DateTime(2026,11,10,20,0,0),"Shift boundaries or previous-night date are wrong.");
        Check(p.Shift(At(11,7,59)).Key==night.Key&&day.Key!=night.Key,"Midnight split a night shift or collapsed two shifts.");
        p.DayStart="07:30";p.NightStart="19:30";Check(p.Shift(At(10,7,30)).Name=="Дневная","Configured boundaries were ignored.");
        p.DayStart="25:00";bool failed=false;try{p.Validate();}catch(ArgumentException){failed=true;}Check(failed,"Invalid shift times were accepted.");return Task.CompletedTask;
    }
    public static async Task CurrentErpBatchMustMatchShift() {
        var f=new Context();
        f.MoveTo(new(2026,11,10,0,15,0,TimeSpan.Zero));
        f.Require();
        var source=f.Remote.Article;
        Check(!(await f.Lookup(currentErpOnly:true)).Accepted,"A date from a different shift was accepted.");
        f.Remote.Article=source with{Fields=source.Fields.SetItem("BatchDate","2026-11-09"),BatchTimeLocal=new(2026,11,9,19,59,0)};
        Check((await f.Lookup(currentErpOnly:true)).Message.Contains("вне смены",StringComparison.Ordinal),"An earlier shift was accepted.");
        var overnight=f.Remote.Article with{BatchTimeLocal=new(2026,11,9,20,0,0)};
        f.Remote.Article=overnight with{Fields=overnight.Fields.SetItem("ProductEKN","001235")};
        Check(!(await f.Lookup(currentErpOnly:true)).Accepted,"The current 1C row for a different EKN was accepted.");
        f.Remote.CurrentOverride=f.Remote.Article;
        f.Remote.Article=overnight with{BatchTimeLocal=null};
        Check((await f.Lookup(currentErpOnly:true)).Accepted,"An exact line EKN with a valid date was rejected when the global current row was different.");
        f.Remote.Missing=true;
        Check((await f.Lookup(currentErpOnly:true)).Message.Contains("Создайте или смените партию в 1С.",StringComparison.Ordinal),
            "A missing line EKN did not direct the operator to 1C.");
        f.Remote.Missing=false;
        f.Remote.Article=overnight;
        var lookup=await f.Lookup(currentErpOnly:true);
        Check(lookup.Accepted&&lookup.BatchProduct is {Offline:false},"A matching overnight batch was rejected: "+lookup.Message);
        f.Remote.Article=overnight with{Fields=overnight.Fields.SetItem("BatchNumber","43")};
        Check(!(await f.Confirm(lookup.BatchProduct!)).Accepted,"A stale 1C candidate could still be confirmed.");
        lookup=await f.Lookup(currentErpOnly:true);
        var confirmed=await f.Confirm(lookup.BatchProduct!);
        Check(confirmed.Accepted&&confirmed.Snapshot.Product.Batch=="43","The confirmed current 1C batch was not saved: "+confirmed.Message);
        f.Remote.Offline=true;
        f.Require();
        var offline=await f.Lookup(currentErpOnly:true);
        Check(offline.Accepted&&offline.BatchProduct is {Offline:true,CanEditBatch:false},
            "An unreachable ERP did not offer the locally stored article.");
    }
    public static async Task ManualSelectionWithoutLine() {
        var f=new Context(rearm:false);
        foreach(var plc in f.Options.Plcs)f.State.Plc(plc.Id,null);
        f.Clock.Utc=new(2026,11,10,9,0,0,TimeSpan.Zero);
        var date=new DateOnly(2026,11,10);
        f.Remote.Article=f.Remote.Article with {
            Fields=f.Remote.Article.Fields.SetItem("BatchDate","2026-11-10"),BatchTimeLocal=new(2026,11,10,8,15,0)
        };
        Task<UiReply> Select(string number,bool fromErp)=>f.Commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.SelectManualBatch,
            ProductEkn:"001234",BatchNumber:number,BatchDate:date,CurrentErpBatchOnly:fromErp),default);

        Check(!(await Select("43",true)).Accepted,"A changed ERP batch was selected without another confirmation.");
        var erp=await Select("42",true);
        Check(erp.Accepted&&erp.Snapshot.Product.Batch=="42"&&erp.Snapshot.BatchChanges?.Length==0,
            "The current ERP batch could not be selected without a PLC request: "+erp.Message);
        Check(!f.State.AwaitingStartupConfirmation(MarkerId.Roll),"Manual confirmation retained the startup hold.");
        f.Remote.Offline=true;
        f.Store.Registered.Add(("001234",43,date));
        int reads=f.Remote.Reads;
        Check(!(await Select("44",false)).Accepted&&f.State.Snapshot().Product.Batch=="42",
            "A nonexistent local batch replaced the selected product.");
        var local=await Select("43",false);
        Check(local.Accepted&&local.Snapshot.Product.Batch=="43"&&f.Remote.Reads==reads,
            "A registered local batch required a PLC request or ERP: "+local.Message);
        Check(f.State.TryReserveMarker(MarkerId.Roll,requiresMarking:false),"The test could not reserve an applicator.");
        Check(!(await Select("42",false)).Accepted&&f.State.Snapshot().Product.Batch=="43",
            "Manual batch selection changed a running job.");
    }
    public static async Task FrozenRowAndRestart() {
        var f=new Context();await f.ConfirmRemote();
        Check(f.State.AutomaticEnabled(UnitKind.Roll),"An enabled marker did not resume after batch confirmation: "+f.State.Snapshot().Marking?.RollMessage+"; hash="+f.State.Batches!.Read(f.Store.Current!)?.SourceHash+" / "+BatchCoordinator.Fingerprint(f.Store.Current!));
        int reads=f.Remote.Reads;f.Remote.Article=f.Remote.Article with{Fields=f.Remote.Article.Fields.SetItem("Mass1sqm","99")};
        var first=await f.Repository.GetUnitAsync(UnitKind.Roll,"000001",default);
        Check(first.LabelFields!["Масса1квм"]=="4,0"&&f.Remote.Reads==reads,"The active ERP snapshot was refreshed between units.");
        var again=new Context(f.Store,f.Clock,rearm:false);
        again.Feed(rollRequested:false);
        using(var database=new DatabaseWorker(again.Repository,again.State,again.Options)) {
            await database.StartAsync(default);
            using var timeout=new CancellationTokenSource(3000);
            while(string.IsNullOrEmpty(again.State.Snapshot().Product.Code))await Task.Delay(20,timeout.Token);
            await database.StopAsync(default);
        }
        Check(again.State.Snapshot().Product==f.State.Snapshot().Product&&again.Remote.Reads==0&&again.State.AutomaticEnabled(UnitKind.Roll),"Restart failed to restore the confirmed row locally without ERP.");
        var restored=await again.Repository.GetUnitAsync(UnitKind.Roll,"000002",default);
        Check(restored.LabelFields!["Масса1квм"]=="4,0","Restart changed frozen article fields.");
        f.MoveTo(new(2026,11,10,8,0,0,TimeSpan.Zero));again.Feed();
        Check(!f.State.AutomaticEnabled(UnitKind.Roll)&&!again.State.AutomaticEnabled(UnitKind.Roll),"08:00 did not require a new batch after restart.");
        f.Feed(rollRequested:false);
        Check(f.State.Snapshot().Problems?.Any(problem=>problem.Message=="Смените партию в 1С.")==true,
            "The shift change waited for a print request to notify the operator.");
        f.Feed();
        f.Require();var same=await f.Lookup();var rejected=await f.Confirm(same.BatchProduct!);
        Check(!rejected.Accepted&&rejected.Message.Contains("1С",StringComparison.Ordinal),"A new shift reused the previous ERP batch.");
        f.Remote.Article=f.Remote.Article with{Fields=f.Remote.Article.Fields.SetItem("BatchNumber","43"),CachedUtc=DateTimeOffset.UtcNow.AddMilliseconds(10)};
        var changed=await f.Lookup();var done=await f.Confirm(changed.BatchProduct!);
        Check(done.Accepted&&done.Snapshot.Product.Batch=="43"&&f.State.AutomaticEnabled(UnitKind.Roll),"The new ERP batch was not durably selected.");
        Check(first.Product.Batch=="42"&&first.LabelFields["Масса1квм"]=="4,0","Selecting a new batch changed an already frozen unit.");
    }
    public static async Task OfflineAndStaleConfirmation() {
        var f=new Context();await f.ConfirmRemote();f.MoveTo(new(2026,11,10,8,0,0,TimeSpan.Zero));f.Require();f.Remote.Offline=true;
        var found=await f.Lookup();Check(found.Accepted&&found.BatchProduct is {Offline:true,CanEditBatch:false,NewBatchRequired:true},"An unavailable ERP did not offer the cached exact product explicitly.");
        var before=f.State.Snapshot().Product;var invalid=await f.Confirm(found.BatchProduct!,"42",before.BatchDate);
        Check(!invalid.Accepted&&f.State.Snapshot().Product==before,"Offline confirmation silently reused the old shift batch.");
        var done=await f.Confirm(found.BatchProduct!,"44",new DateOnly(2026,11,10));
        Check(!done.Accepted&&f.State.Snapshot().Product==before,"IPC created an offline batch.");
        Check(!f.Store.Registered.Any(x=>x.Number==44),"Rejected batch persisted.");
        f.Remote.Offline=false;
        f.Remote.Article=BatchCoordinator.WithBatch(f.Remote.Article,"44",new(2026,11,10));
        var current=await f.Lookup();
        Check((await f.Confirm(current.BatchProduct!)).Accepted,"Could not import the replacement ERP batch.");
        f.Remote.Offline=true;
        var unit=await f.Repository.GetUnitAsync(UnitKind.Roll,"000003",default);
        Check(unit.LabelFields!["BatchNumber"]=="44"&&unit.LabelFields["УникКод"].Length==27&&unit.LabelFields.Keys.All(k=>!k.StartsWith("__packlabelling_",StringComparison.Ordinal)),"Copied batch/QR fields are invalid.");
        var restart=new Context(f.Store,f.Clock);await restart.Repository.TryRestoreConfirmedProductAsync("001234",default);
        Check(restart.State.Snapshot().Product.Batch=="44"&&restart.State.AutomaticEnabled(UnitKind.Roll),"Copied batch did not survive restart.");
        f.MoveTo(new(2026,11,10,19,59,0,TimeSpan.Zero));f.Require();var pending=await f.Lookup();
        f.Clock.Utc=f.Clock.Utc.AddMinutes(1);f.Feed();
        Check(!(await f.Confirm(pending.BatchProduct!,"45",new(2026,11,10))).Accepted,"A token from the prior shift was accepted at 20:00.");
        f.Clock.Utc=new(2026,11,10,7,0,0,TimeSpan.Zero);f.Feed();
        Check(!f.State.AutomaticEnabled(UnitKind.Roll),"Turning the clock back restored an old batch permit.");
        var missing=new Context();missing.Remote.Missing=true;missing.Require();Check(!(await missing.Lookup()).Accepted,"An empty ERP row produced a candidate.");
    }
    public static async Task StartWhenBothRequestsAsserted() {
        var previous=new Context();
        await previous.ConfirmRemote();
        await using var f=new Fixture(includeLines:true,clock:previous.Clock,repositoryFactory:(inner,state,options)=>{
            options.StationId=previous.Options.StationId;
            options.ErpArticles=previous.Options.ErpArticles;
            options.BatchPolicy.TimeZoneId="UTC";
            _=new BatchCoordinator(options,state);
            return new ArticleProductionRepository(inner,previous.Store,previous.Remote,options,state);
        });
        f.State.SetProduct(new("","", "",DateOnly.MinValue));
        f.LinePlcs[UnitKind.Pallet].Request=false;
        var line=f.LinePlcs[UnitKind.Roll];
        line.ProductCode="001234  ";
        line.ApplyRequest=true;
        await f.Start();
        f.State.SetDatabase(true);
        using var deadline=new CancellationTokenSource(5000);
        try {while(line.Completions==0)await Task.Delay(20,deadline.Token);}
        catch(OperationCanceledException) {
            throw new TimeoutException(string.Join(Environment.NewLine,f.State.Snapshot().Journal.Select(entry=>entry.Message)));
        }
        Check(line.Preparations==1&&f.Plcs[MarkerId.Roll].Applications==1&&f.Printers[MarkerId.Roll].Calls==1&&
            f.Repository.Jobs.Single().Stage==JobStage.Applied,
            "Requests asserted before startup did not print and then apply exactly once.");
        Check(f.State.Snapshot().BatchChanges?.Length==0,"The restored batch still prompted for confirmation.");
    }
    public static async Task ConfirmationRequiresActiveLineRequest() {
        var f=new Context();
        f.Require();
        var active=f.State.Snapshot().BatchChanges!.Single();
        f.Feed(rollRequested:false);
        Check(f.State.Snapshot().BatchChanges!.Length==0,"The prompt remained after the line withdrew its request.");
        var canceled=await f.Commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.LookupBatchProduct,BatchChange:active),default);
        Check(!canceled.Accepted,"The withdrawn request still allowed batch lookup.");
        f.Feed();
        f.Require();
        Check((await f.Lookup()).Accepted,"The active line request could not open a batch change again.");
    }
    public static async Task DisabledRequestCompletesWithoutHardware() {
        await using var f=new Fixture(includeLines:true);f.State.SetMarking(UnitKind.Roll,false);f.State.SetMarking(UnitKind.Pallet,false);
        await f.Start();f.State.SetDatabase(true);
        using var deadline=new CancellationTokenSource(4000);
        while(f.LinePlcs[UnitKind.Roll].Completions==0||f.LinePlcs[UnitKind.Pallet].Completions==0)await Task.Delay(20,deadline.Token);
        Check(f.Printers.Values.All(p=>p.Calls==0)&&f.Repository.Jobs.Length==0&&f.Plcs.Values.All(p=>p.Applications==0),"Disabled requests printed, moved an applicator or created a fake print history.");
        Check((await f.Repository.AcceptRequestAsync("RollLine/commissioning-1/1",default)).Stage==RequestStage.Completed,"Skipped request was not durable/idempotent.");
        f.LinePlcs[UnitKind.Roll].Request=true;await Task.Delay(200);
        Check(f.Repository.Jobs.Length==0&&f.Printers.Values.All(p=>p.Calls==0),"A repeated skipped request was printed.");
    }
    public static async Task InactiveSnapshotsAndOfflinePermission() {
        var f=new Context();await f.ConfirmRemote();
        var other=ArticleChecks.Example("005678");
        var change=new BatchChangeRequest("RollLine",UnitKind.Roll,8,other.Code,f.State.Snapshot().Product.Code,f.State.Batches!.Current.Key);
        var stamp=f.State.Batches.CreateConfirmation(change,other,other.Product(),false);
        await f.Store.SaveBatchConfirmationAsync(other,stamp,default,replaceSource:true);
        var restored=new Context(f.Store,f.Clock);await restored.Repository.TryRestoreConfirmedProductAsync("001234",default);
        Check(restored.State.Snapshot().Product.Code==""&&restored.Remote.Reads==0,"A previously used inactive product bypassed explicit selection after restart.");
        var blocked=new Context();await blocked.ConfirmRemote();blocked.MoveTo(new(2026,11,10,8,0,0,TimeSpan.Zero));
        blocked.Remote.Offline=true;blocked.Require();
        var candidate=(await blocked.Lookup()).BatchProduct!;
        Check(candidate.Offline&&!candidate.CanEditBatch,"Administrator prohibition did not reach the operator form.");
        Check(!(await blocked.Confirm(candidate,"99",new(2026,11,10))).Accepted,"A raw IPC request bypassed the disabled offline batch entry option.");
    }
    public static async Task UncertainRequestCannotBeSkipped() {
        foreach(var stage in new[]{RequestStage.Running,RequestStage.Uncertain}) {
            await using var f=new Fixture(includeLines:true);f.State.SetMarking(UnitKind.Roll,false);f.State.SetMarking(UnitKind.Pallet,false);
            const string key="RollLine/commissioning-1/1";await f.Repository.AcceptRequestAsync(key,default);await f.Repository.SetRequestStageAsync(key,stage,default);
            await f.Start();f.State.SetDatabase(true);await Task.Delay(500);
            Check(f.LinePlcs[UnitKind.Roll].Completions==0&&f.Printers.Values.All(p=>p.Calls==0)&&(await f.Repository.AcceptRequestAsync(key,default)).Stage==stage,"Disabling a marker fabricated success for an ambiguous active request.");
        }
    }
    public static async Task PalletFinishesAcrossShiftBoundary() {
        var article=ArticleChecks.Example("100241");var product=article.Product();var clock=new Clock();
        await using var f=new Fixture(includeLines:true,clock:clock,repositoryFactory:(inner,_,_)=>new BatchUnits(inner,product));
        f.State.SetMarking(UnitKind.Roll,false);f.State.SetMarking(UnitKind.Pallet,false);
        f.LinePlcs[UnitKind.Roll].Request=false;f.LinePlcs[UnitKind.Pallet].Request=false;
        f.LinePlcs[UnitKind.Pallet].Second!.Request=false;
        await f.Start();f.State.SetDatabase(true);f.Settings.BatchPolicy.TimeZoneId="UTC";
        var batches=new BatchCoordinator(f.Settings,f.State);
        var change=new BatchChangeRequest("PalletLine",UnitKind.Pallet,1,product.Code,"",batches.Current.Key);
        var stamp=batches.CreateConfirmation(change,article,product,false);
        var selected=article with{LocalFields=article.LocalFields.SetItem(BatchCoordinator.MetadataKey,BatchCoordinator.Serialize(stamp)).SetItem(BatchCoordinator.ActiveKey,"1")};
        batches.ObserveSelection(selected);f.State.SetProduct(product);f.State.SetMarking(UnitKind.Pallet,true);f.State.SetRunning(true);
        var line=f.LinePlcs[UnitKind.Pallet];line.ApplyRequest=true;line.Request=true;
        using var deadline=new CancellationTokenSource(7000);
        async Task Until(Func<bool> test){while(!test())await Task.Delay(20,deadline.Token);}
        await Until(()=>line.Completions==1&&f.State.Snapshot().Marking!.PalletCanChange);
        clock.Utc=new(2026,11,10,8,0,0,TimeSpan.Zero);
        await Until(()=>f.State.Snapshot().Plcs.All(p=>p.CanCommand));
        f.State.SetMarking(UnitKind.Pallet,false);f.State.SetMarking(UnitKind.Pallet,true);f.State.SetRunning(true);
        Check(!f.State.AutomaticEnabled(UnitKind.Pallet),"A new shift silently renewed the old batch.");
        line.Second!.ApplyRequest=true;line.Second.ApplySequence=11;line.Second.Request=true;
        await Until(()=>line.Second.Completions==1);
        Check(f.Repository.Jobs.Length==2&&f.Repository.Jobs.All(j=>j.Stage==JobStage.Applied&&j.Unit.Product==product),"The two pallet sides used different batches or repeated a label at the shift boundary.");
        line.OfferedSequence=2;line.UnitNumber=1285;line.ApplySequence=2;line.Request=true;
        await Until(()=>f.State.Snapshot().BatchChanges!.Any(r=>r.Kind==UnitKind.Pallet));
        Check(f.Repository.Jobs.Length==2&&f.Printers[MarkerId.PalletSide1].Calls==1&&f.Printers[MarkerId.PalletSide2].Calls==1,"A new pallet printed before the new shift batch was confirmed.");
    }
    private sealed class BatchUnits(IProductionRepository inner,ProductData product):IProductionRepository {
        public Task<ProductData> GetProductAsync(string code,CancellationToken ct)=>Task.FromResult(product);
        public async Task<UnitData> GetUnitAsync(UnitKind kind,string number,CancellationToken ct)=>(await inner.GetUnitAsync(kind,number,ct)) with{Product=product};
        public Task<UnitData?> ReadFrozenPalletAsync(string number,string code,CancellationToken ct)=>inner.ReadFrozenPalletAsync(number,code,ct);
        public Task<RequestRecord?> ReadRequestAsync(string key,CancellationToken ct)=>inner.ReadRequestAsync(key,ct);
        public Task<RequestRecord> AcceptRequestAsync(string key,CancellationToken ct,string? unitIdentity=null)=>inner.AcceptRequestAsync(key,ct,unitIdentity);
        public Task<bool> TryStartRequestAsync(string key,CancellationToken ct)=>inner.TryStartRequestAsync(key,ct);
        public Task SetRequestStageAsync(string key,RequestStage stage,CancellationToken ct)=>inner.SetRequestStageAsync(key,stage,ct);
        public Task<PrintJob> GetOrCreateJobAsync(string key,MarkerId marker,UnitData unit,CancellationToken ct)=>inner.GetOrCreateJobAsync(key,marker,unit,ct);
        public Task SetJobStageAsync(Guid id,JobStage stage,string? error,CancellationToken ct)=>inner.SetJobStageAsync(id,stage,error,ct);
        public Task<uint> NextSequenceAsync(CancellationToken ct)=>inner.NextSequenceAsync(ct);
        public Task RecoverAsync(CancellationToken ct)=>inner.RecoverAsync(ct);
        public Task<bool> PingAsync(CancellationToken ct)=>inner.PingAsync(ct);
        public Task<PrintHistoryRow[]> ReadHistoryAsync(CancellationToken ct)=>inner.ReadHistoryAsync(ct);
    }
    internal sealed class Clock:TimeProvider {
        public DateTimeOffset Utc=new(2026,11,10,7,59,0,TimeSpan.Zero);private long _ticks;
        public override DateTimeOffset GetUtcNow()=>Utc;public override long TimestampFrequency=>TimeSpan.TicksPerSecond;public override long GetTimestamp()=>Interlocked.Increment(ref _ticks);
    }
    public static async Task CopyOnly() {
        var f=new Context();
        var date=new DateOnly(2026,10,16);
        Task<UiReply> Copy(string n)=>f.Commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.AddLocalBatch,
            ProductEkn:"001234",BatchNumber:n,BatchDate:date),default);
        Check(!(await Copy("43")).Accepted&&f.Store.Registered.Count==0,"IPC invented a new batch.");
        Check(!(await Copy("42")).Accepted&&f.Store.Registered.Count==0,"Legacy copy command accepted.");
        f.Remote.Offline=true;
        Check(!(await Copy("42")).Accepted,"Copy without ERP succeeded.");
        var product=f.Remote.Article.Product() with{Batch=""};
        try {
            await f.Repository.GetOrCreateJobAsync("no-batch",MarkerId.Roll,new UnitData(UnitKind.Roll,"1",product,1,1),default);
        } catch(InvalidOperationException ex) when(ex.Message.Contains("выберите партию")) {return;}
        throw new Exception("Job without a batch was accepted.");
    }
    private sealed class Store:IArticleStore,IArticleBatchStore,ILocalBatchCatalog {
        public Task<(PrintHistoryRow[] Rows,long RollCount)> ListBatchProductsAsync(long id,int offset,int pageSize,CancellationToken ct)=>throw new NotSupportedException();
        public Task<BatchTablePage> ListBatchesAsync(int offset,int pageSize,CancellationToken ct,long? focusId=null)=>throw new NotSupportedException();
        public Task<bool> DeleteEmptyBatchAsync(long id,CancellationToken ct)=>throw new NotSupportedException();
        public Task<BatchRegistration> AddBatchAsync(string ekn,int number,DateOnly date,ArticleRecord? source,CancellationToken ct) {
            Check(source?.Ekn==ekn&&source.Batch()==(number,date),"Expected the original ERP row.");
            return Task.FromResult(new BatchRegistration(1,Registered.Add((ekn,number,date))));
        }
        public ArticleRecord? Current;
        public readonly HashSet<(string Ekn,int Number,DateOnly Date)> Registered=[];
        public Task<ArticleRecord?> ReadActiveArticleAsync(CancellationToken ct)=>Task.FromResult(Current?.LocalFields.GetValueOrDefault(BatchCoordinator.ActiveKey)=="1"?Current:null);
        public Task<ArticleRecord?> ReadArticleAsync(string code,CancellationToken ct)=>Task.FromResult(Current?.Code==code?Current:null);
        public Task StoreArticleAsync(ArticleRecord row,CancellationToken ct){Current=row with{LocalFields=Current?.LocalFields??row.LocalFields};return Task.CompletedTask;}
        public Task<ArticleRecord> SaveBatchConfirmationAsync(ArticleRecord expected,BatchConfirmation confirmation,CancellationToken ct,bool replaceSource=false,bool existingBatchOnly=false){
            var batch=(expected.Code,int.Parse(confirmation.Product.Batch,CultureInfo.InvariantCulture),confirmation.Product.BatchDate);
            if(existingBatchOnly&&!Registered.Contains(batch))throw new InvalidOperationException("Партия отсутствует.");
            Registered.Add(batch);
            if(replaceSource)Current=expected with{LocalFields=Current?.LocalFields??expected.LocalFields};
            if(Current is null||!Current.Fields.SequenceEqual(expected.Fields))throw new InvalidOperationException("Article changed");
            Current=BatchCoordinator.WithBatch(Current,confirmation.Product.Batch,confirmation.Product.BatchDate) with{LocalFields=Current.LocalFields.SetItem(BatchCoordinator.MetadataKey,BatchCoordinator.Serialize(confirmation)).SetItem(BatchCoordinator.ActiveKey,"1")};return Task.FromResult(Current);
        }
    }
    private sealed class Remote:IErpArticleSource,ICurrentErpArticleSource {
        public ArticleRecord Article=ArticleChecks.Example();public ArticleRecord? CurrentOverride;public bool Offline,Missing;public int Reads;
        public Task<ArticleRecord?> ReadArticleAsync(string code,CancellationToken ct){Reads++;if(Offline)throw new ErpUnavailableException("ERP unavailable");return Task.FromResult(Missing?null:Article);}
        public Task<ArticleRecord?> ReadCurrentArticleAsync(CancellationToken ct)=>CurrentOverride is {} row?
            Task.FromResult<ArticleRecord?>(row):ReadArticleAsync("",ct);
    }
    private sealed class Context {
        public readonly Store Store;public readonly Remote Remote=new();public readonly Clock Clock;public readonly EquipmentOptions Options;
        public readonly RuntimeState State;public readonly ArticleProductionRepository Repository;public readonly OperatorCommands Commands;
        private uint _heartbeat;
        public Context(Store? store=null,Clock? clock=null,bool rearm=true) {
            Store=store??new();Clock=clock??new();Options=EquipmentSettingsChecks.Options(false);Options.ConnectionString="";Options.BatchPolicy.TimeZoneId="UTC";Options.ErpArticles.Enabled=true;
            State=new(Options,Clock);_=new BatchCoordinator(Options,State);State.SetDatabase(true);Feed();
            Repository=new(new SimulationRepository(),Store,Remote,Options,State,Clock);Commands=new(State,Repository,[],options:Options);
            if(rearm)Rearm();
        }
        public void Feed(bool rollRequested=true) {
            foreach(var p in Options.Plcs)State.Plc(p.Id,new(7,rollRequested&&p.Role==PlcRole.RollLine,true,false,false,123,0,0,true,++_heartbeat,1,ProductCode:"001234"),new(PlcExecutionState.Running,Clock.GetTimestamp(),Clock.Utc,null));
            foreach(var printer in DeviceAvailabilityWorker.Targets(Options).Where(t=>t.Kind==NetworkDeviceKind.Printer))
                State.Availability(printer,new(DeviceProbeStatus.Reachable,"TCP"));
        }
        public void MoveTo(DateTimeOffset value) {
            // A test clock jump also trips the existing watchdog. Rearm that unrelated
            // hold explicitly; the persisted batch/shift guard must remain blocked.
            Clock.Utc=value;Feed();Rearm();
        }
        public void Rearm(){foreach(var marker in Enum.GetValues<MarkerId>())State.ResetCycleHold(marker);}
        public void Require()=>State.RequireBatchChange(PlcRole.RollLine.ToString(),UnitKind.Roll,7,"001234");
        public Task<UiReply> Lookup(bool currentErpOnly=false)=>Commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.LookupBatchProduct,BatchChange:State.Snapshot().BatchChanges!.Single(),CurrentErpBatchOnly:currentErpOnly),default);
        public Task<UiReply> Confirm(BatchProductCandidate candidate,string? number=null,DateOnly? date=null)=>Commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.ConfirmBatchProduct,BatchChange:candidate.Request,SelectionToken:candidate.Token,BatchNumber:number,BatchDate:date),default);
        public async Task ConfirmRemote(){Require();var lookup=await Lookup();Check(lookup.Accepted,"Initial lookup failed: "+lookup.Message);var done=await Confirm(lookup.BatchProduct!);Check(done.Accepted,"Initial confirmation failed: "+done.Message);}
    }
}
