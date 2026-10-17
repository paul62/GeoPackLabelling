using System.Text.Json;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Labels;

internal static class PreviewChecks {
    private static void Check(bool value,string message){if(!value)throw new Exception(message);}
    public static PrintArtifact Sample(PrintJob job) {
        var p=LabelChecks.Profile();var r=new MxlConverter().Convert(MxlDocument.Load(LabelChecks.Source()),p,LabelChecks.Values());
        return PrintArtifact.Create(job,new(r.Prn,r.Png,r.Raster.Width,r.Raster.Height,p.Dpi,p.Rotation,p.Language,r.Warnings.ToArray()));
    }
    private static PrintJob Job()=>new(Guid.NewGuid(),"preview",MarkerId.Roll,new(UnitKind.Roll,"000001",new("test","Материал","batch",new(2026,10,16)),10,0),7,JobStage.Queued,DateTimeOffset.UtcNow);
    public static async Task FreezeAndIpc() {
        var job=Job();var original=Sample(job);var store=new MemoryPrintArtifactStore();
        var source=new PreparedSource(original);var state=new RuntimeState(new());state.SetUnit(job.Unit);
        var renderer=new ArchivedPrintRenderer(source,store,state);
        Check((await renderer.RenderAsync(job,default)).SequenceEqual(original.Prn),"Outgoing PRN changed.");
        source.Fail=true;
        var restarted=new ArchivedPrintRenderer(source,store,state);
        Check((await restarted.RenderAsync(job,default)).SequenceEqual(original.Prn)&&source.Calls==1,"Stored job was rendered again after the source changed.");
        var read=(await store.ReadArtifactAsync(job.Id,default))!;
        Check(read.SameAs(original),"Stored PNG/metadata differ.");read.Prn[0]^=1;
        Check((await store.ReadArtifactAsync(job.Id,default))!.SameAs(original),"A caller mutated the stored artifact.");
        var commands=new OperatorCommands(state,new PackLabelling.Infrastructure.SimulationRepository(),[],store);
        var image=await commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.Preview,JobId:job.Id),default);
        Check(image.Accepted && image.Preview!.Png!.SequenceEqual(original.Png!),"IPC returned another image.");
        using var wire=new MemoryStream();await PipeWire.WriteAsync(wire,image,default);wire.Position=0;
        var received=await PipeWire.ReadAsync<UiReply>(wire,default);
        Check(received.Preview!.Info.JobId==job.Id && LabelIdentity.Hash(received.Preview.Png!)==original.Info.PngSha256,"IPC image lost job identity.");
        Check(!JsonSerializer.Serialize(state.Snapshot(),WireJson.Options).Contains("\"png\":",StringComparison.Ordinal),"Status polling embeds the bitmap.");
        state.SetUnit(job.Unit with{LengthMetres=11});Check(state.Snapshot().Previews!.Length==0,"Old preview survived new unit data.");
        bool rejected=false;try{await restarted.RenderAsync(job with{Unit=job.Unit with{Number="other"}},default);}catch(InvalidDataException){rejected=true;}
        Check(rejected,"Stored preview accepted different frozen job data.");
        var damaged=original with{Png=(byte[])original.Png!.Clone()};damaged.Png![24]^=1;
        rejected=false;try{damaged.Validate(job);}catch(InvalidDataException){rejected=true;}Check(rejected,"Damaged PNG was accepted.");
    }
    public static async Task ArchiveFailureBlocksPrint() {
        await using var f=new Fixture(state=>new ArchivedPrintRenderer(new RawSource(),new BrokenStore(),state));await f.Start();
        Check(f.Markers[MarkerId.Roll].TryQueue(MarkerAction.PrintOnly,"archive-failure",f.Roll,out var completion),"Queue rejected.");
        bool failed=false;try{await completion.WaitAsync(TimeSpan.FromSeconds(3));}catch(IOException){failed=true;}
        Check(failed && f.Printers[MarkerId.Roll].Calls==0 && f.Repository.Jobs.Single().Stage==JobStage.Failed,"Storage failure reached the printer or lost the failed job.");
    }
    private sealed class PreparedSource(PrintArtifact original) : IPreparedPrintRenderer {
        public bool Fail;public int Calls;
        public Task<byte[]> RenderAsync(PrintJob job,CancellationToken ct)=>throw new NotSupportedException();
        public Task<PreparedPrint> PrepareAsync(PrintJob job,CancellationToken ct) {
            Calls++;if(Fail)throw new IOException("Source changed or disappeared.");
            var i=original.Info;return Task.FromResult(new PreparedPrint(original.Prn,original.Png,i.Width,i.Height,i.Dpi,i.Rotation,i.Language,i.Warnings));
        }
    }
    private sealed class RawSource : IPreparedPrintRenderer {
        public Task<byte[]> RenderAsync(PrintJob job,CancellationToken ct)=>throw new NotSupportedException();
        public Task<PreparedPrint> PrepareAsync(PrintJob job,CancellationToken ct)=>Task.FromResult(new PreparedPrint([1,2,3]));
    }
    private sealed class BrokenStore : IPrintArtifactStore {
        public Task<PrintArtifact?> ReadArtifactAsync(Guid id,CancellationToken ct)=>Task.FromResult<PrintArtifact?>(null);
        public Task SaveArtifactAsync(PrintArtifact artifact,CancellationToken ct)=>throw new IOException("Injected локальной SQL БД archive failure.");
    }
}
