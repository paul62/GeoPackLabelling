using System.Text.Json;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;

internal static class BatchProductChecks {
    private static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    public static async Task ExactSelection() {
        foreach(var kind in Enum.GetValues<UnitKind>()) {
            var f=new Fixture(kind);var old=f.State.Snapshot().Product;
            var lookup=await f.Lookup();var found=lookup.BatchProduct!;
            Check(lookup.Accepted && found.Product.Code=="00001234" && f.Source.Codes.SequenceEqual(new[]{"00001234"}),"Lookup did not use exactly the triggering line code.");
            Check(f.State.Snapshot().Product==old && f.Local.Writes==0 && f.Local.Reads==0,"Displaying an ERP row selected or cached it prematurely.");
            var wire=JsonSerializer.Deserialize<UiReply>(JsonSerializer.Serialize(lookup,WireJson.Options),WireJson.Options)!;
            Check(wire.BatchProduct==found,"The filtered candidate did not survive IPC.");
            f.Source.Current=ArticleChecks.Example("00009999"); // Confirm the row that was shown, without a second unfiltered read.
            var done=await f.Confirm(found);
            Check(done.Accepted && done.Snapshot.Product==found.Product && !done.Snapshot.Running && done.Snapshot.BatchChanges!.Length==0,"Confirmation did not select the displayed batch in pause.");
            Check(f.Local.Writes==1 && f.Source.Codes.Count==1 && !done.Snapshot.Article!.Offline,"The selected ERP row was not durably cached.");
            Check((await f.Repository.GetUnitAsync(kind,"000001",default)).Product==found.Product,"Production and UI selected different articles.");
            Check(!(await f.Confirm(found)).Accepted,"A consumed selection token was accepted twice.");
        }
    }
    public static async Task RemoteFailures() {
        foreach(var mode in new[]{"offline","missing","duplicate","wrong-code"}) {
            var f=new Fixture();f.Local.Current=ArticleChecks.Example();f.Source.Mode=mode;
            var old=f.State.Snapshot().Product;var result=await f.Lookup();
            Check(!result.Accepted && result.BatchProduct is null && result.Snapshot.Product==old,"An invalid ERP result was offered for selection: "+mode);
            Check(f.Local.Reads==0 && f.Local.Writes==0,"Batch lookup fell back to a local row: "+mode);
        }
    }
    public static async Task ManualOfflineSelection() {
        var f=new Fixture();f.Local.Current=ArticleChecks.Example();f.Source.Mode="offline";
        Check(!(await f.Lookup()).Accepted,"Batch lookup silently used the local cache.");
        var selected=await f.Commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.SelectProduct,ProductCode:"00001234"),default);
        Check(selected.Accepted && selected.Snapshot.Product.Code=="00001234" && selected.Snapshot.Article?.Offline==true,
            "An explicit manual offline selection was blocked by the batch-change request.");
        Check(!selected.Snapshot.Running && selected.Snapshot.BatchChanges!.Length==0 && f.Local.Writes==0,
            "Manual offline selection resumed production, left a resolved mismatch or rewrote the cache.");
    }
    public static async Task ChangedDuringLookup() {
        foreach(var mode in new[]{"code","sequence","epoch","disconnect","reconnect","request"}) {
            var f=new Fixture();var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finish=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Source.BeforeRead=async()=>{started.SetResult();await finish.Task;};
            var pending=f.Lookup();await started.Task;
            f.Change(mode);finish.SetResult();var result=await pending;
            Check(!result.Accepted && result.BatchProduct is null && f.Local.Writes==0,"A changed line offered a stale lookup: "+mode);
        }
    }
    public static async Task StaleConfirmation() {
        foreach(var mode in new[]{"code","sequence","epoch","disconnect","reconnect","request","selected","busy","label","expired","token","database"}) {
            var f=new Fixture();var found=(await f.Lookup()).BatchProduct!;var old=f.State.Snapshot().Product;
            if(mode=="expired"){f.Clock.Advance(121);f.Feed();}
            else if(mode=="token")found=found with{Token=Guid.NewGuid()};
            else f.Change(mode);
            var afterChange=f.State.Snapshot().Product;var result=await f.Confirm(found);
            Check(!result.Accepted && result.Snapshot.Product==afterChange,"An invalid confirmation changed the selected product: "+mode);
            bool selected=false;try{await f.Repository.GetUnitAsync(UnitKind.Roll,"1",default);selected=true;}catch(ReferenceDataUnavailableException){ }
            Check(!selected,"A rejected confirmation changed the production article: "+mode);
        }
    }
    public static async Task ChangedDuringLocalWrite() {
        var f=new Fixture();var found=(await f.Lookup()).BatchProduct!;var old=f.State.Snapshot().Product;
        f.Local.BeforeWrite=()=>f.Change("code");
        var result=await f.Confirm(found);
        Check(!result.Accepted && result.Snapshot.Product==old && f.Local.Writes==1,"A line change during the SQL cache write committed a stale selection.");
        bool selected=false;try{await f.Repository.GetUnitAsync(UnitKind.Roll,"1",default);selected=true;}catch(ReferenceDataUnavailableException){ }
        Check(!selected,"Failed atomic confirmation changed the repository's selected article.");
    }
    public static async Task QueryValidation() {
        foreach(var table in new[]{"dbo.labeldata; DROP TABLE x","dbo.[labeldata]","labeldata","dbo.x WHERE 1=1","dbo.x--","a.b.c"}) {
            bool rejected=false;try{_=new ErpArticleSource("",table);}catch(ArgumentException){rejected=true;}
            Check(rejected,"An unsafe ERP table identifier was accepted.");
        }
        var source=new ErpArticleSource("", "dbo.labeldata");
        foreach(var code in new[]{"123456789","","12 34"}) {
            bool rejected=false;try{await source.ReadArticleAsync(code,default);}catch(ArgumentException){rejected=true;}
            Check(rejected,"An invalid code reached SQL instead of being rejected.");
        }
    }
    private sealed class Fixture {
        public readonly Clock Clock=new();public readonly RuntimeState State;public readonly Source Source=new();public readonly Store Local=new();
        public readonly ArticleProductionRepository Repository;public readonly OperatorCommands Commands;
        private readonly PlcOptions _line;private readonly BatchChangeRequest _change;
        private PlcFrame _frame;private uint _hb;
        public Fixture(UnitKind kind=UnitKind.Roll) {
            _line=new(){Id=kind+"Line",Role=kind==UnitKind.Roll?PlcRole.RollLine:PlcRole.PalletLine};
            var options=new EquipmentOptions{Plcs=[_line],ErpArticles=new(){Enabled=true,OfflineQr=new(){QRRandomLength=4}}};
            State=new(options,Clock,new(false,false));State.SetDatabase(true);
            _frame=new(7,true,true,false,false,123,0,0,true,1,1,ProductCode:"00001234");Feed();
            State.RequireBatchChange(_line.Id,kind,7,"00001234");_change=State.Snapshot().BatchChanges!.Single();
            Repository=new(new SimulationRepository(),Local,Source,options,State);Commands=new(State,Repository,[],options:options);
        }
        public void Feed(){_frame=_frame with{Heartbeat=++_hb};State.Plc(_line.Id,_frame,new(PlcExecutionState.Running,Clock.GetTimestamp(),Clock.GetUtcNow(),null));}
        public void Change(string mode) {
            switch(mode) {
                case "code":_frame=_frame with{ProductCode="00009999"};Feed();break;
                case "sequence":_frame=_frame with{RequestSequence=8};Feed();break;
                case "epoch":_frame=_frame with{RunEpoch=2};Feed();break;
                case "request":_frame=_frame with{Request=false};Feed();break;
                case "disconnect":State.Plc(_line.Id,null);break;
                case "reconnect":State.Plc(_line.Id,null);Feed();break;
                case "selected":State.SetProduct(ArticleChecks.Example("00007777").Product());break;
                case "busy":State.Marker(MarkerId.PalletSide2,v=>v with{Busy=true});break;
                case "label":State.Marker(MarkerId.Roll,v=>v with{CanApply=true});break;
                case "database":State.SetDatabase(false);break;
            }
        }
        public Task<UiReply> Lookup()=>Commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.LookupBatchProduct,BatchChange:_change),default);
        public Task<UiReply> Confirm(BatchProductCandidate candidate)=>Commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.ConfirmBatchProduct,BatchChange:candidate.Request,SelectionToken:candidate.Token),default);
    }
    private sealed class Source : IErpArticleSource {
        public ArticleRecord Current=ArticleChecks.Example();public string Mode="";public List<string> Codes=[];public Func<Task>? BeforeRead;
        public async Task<ArticleRecord?> ReadArticleAsync(string code,CancellationToken ct) {
            Codes.Add(code);if(BeforeRead is not null)await BeforeRead();
            return Mode switch {"offline"=>throw new ErpUnavailableException("ERP offline"),"duplicate"=>throw new InvalidDataException("ERP duplicates"),
                "missing"=>null,"wrong-code"=>ArticleChecks.Example("00009999"),_=>Current};
        }
    }
    private sealed class Store : IArticleStore {
        public ArticleRecord? Current;public int Reads,Writes;public Action? BeforeWrite;
        public Task<ArticleRecord?> ReadArticleAsync(string code,CancellationToken ct){Reads++;return Task.FromResult(Current?.Code==code?Current:null);}
        public Task StoreArticleAsync(ArticleRecord article,CancellationToken ct){Writes++;BeforeWrite?.Invoke();Current=article;return Task.CompletedTask;}
    }
    private sealed class Clock : TimeProvider {
        private long _ticks;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>_ticks;
        public override DateTimeOffset GetUtcNow()=>new DateTimeOffset(2026,10,18,12,0,0,TimeSpan.Zero).AddTicks(_ticks);
        public void Advance(int seconds)=>_ticks+=TimeSpan.FromSeconds(seconds).Ticks;
    }
}
