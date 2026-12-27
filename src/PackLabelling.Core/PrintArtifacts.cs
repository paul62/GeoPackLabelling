using PackLabelling.Contracts;

namespace PackLabelling.Core;

public sealed record PreparedPrint(byte[] Prn,byte[]? Png=null,int Width=0,int Height=0,int Dpi=0,int Rotation=0,
    string Language="Raw",string[]? Warnings=null,int BlowAfterSensorMs=0,WindowsMediaFormat? WindowsMedia=null);
// Legacy member Prn holds opaque archived print payload. For WindowsDriver it is a
// PNG image and no PRN is created. The legacy SQL column is kept for migration safety.
public sealed record PrintArtifact(LabelPreviewInfo Info,byte[] Prn,byte[]? Png) {
    public bool SameAs(PrintArtifact other)=>System.Text.Json.JsonSerializer.Serialize(Info,WireJson.Options)==System.Text.Json.JsonSerializer.Serialize(other.Info,WireJson.Options)
        && Prn.AsSpan().SequenceEqual(other.Prn) && (Png is null?other.Png is null:other.Png is not null&&Png.AsSpan().SequenceEqual(other.Png));
    public void Validate(PrintJob? job=null) {
        if(Info.BlowAfterSensorMs is <0 or >10000)throw new InvalidDataException("Некорректное время поддува.");
        Info.WindowsMedia?.Validate();
        if(Prn.Length is <1 or >16*1024*1024 || LabelIdentity.Hash(Prn)!=Info.PrnSha256)
            throw new InvalidDataException("Повреждён сохранённый PRN задания.");
        if(Png is not null && (Png.Length>LabelIdentity.MaximumPngBytes || Png.Length<24 ||
            !Png.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}) || LabelIdentity.Hash(Png)!=Info.PngSha256 ||
            Info.Width<1 || Info.Height<1 || (long)Info.Width*Info.Height>8000000 ||
            System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(Png.AsSpan(16,4))!=Info.Width ||
            System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(Png.AsSpan(20,4))!=Info.Height ||
            Info.Dpi is not (203 or 300 or 406) || Info.Rotation is not (0 or 90 or 180 or 270)))
            throw new InvalidDataException("Повреждено сохранённое изображение задания.");
        if(Png is null && Info.PngSha256 is not null)throw new InvalidDataException("Нет изображения сохранённого задания.");
        if(Info.Language=="WindowsDriver" && (Png is null || !Prn.AsSpan().SequenceEqual(Png) || Info.PrnSha256!=Info.PngSha256))
            throw new InvalidDataException("Архив WindowsDriver должен содержать один проверенный PNG для печати и просмотра.");
        if(job is not null && (Info.JobId!=job.Id || Info.Marker!=job.Marker || Info.Sequence!=job.Sequence ||
            Info.UnitSha256!=LabelIdentity.UnitHash(job.Unit)))throw new InvalidDataException("Изображение относится к другому заданию или данным изделия.");
    }
    public static PrintArtifact Create(PrintJob job,PreparedPrint print) {
        var result=new PrintArtifact(new(job.Id,job.Marker,job.Unit.Number,job.Unit.Product.Code,LabelIdentity.UnitHash(job.Unit),
            job.Sequence,job.CreatedUtc,print.Width,print.Height,print.Dpi,print.Rotation,print.Language,
            (print.Warnings??[]).Take(64).Select(w=>w[..Math.Min(w.Length,500)]).ToArray(),LabelIdentity.Hash(print.Prn),
            print.Png is null?null:LabelIdentity.Hash(print.Png),print.BlowAfterSensorMs,print.WindowsMedia),print.Prn,print.Png);
        result.Validate(job);return result;
    }
}
public interface IPreparedPrintRenderer : IPrintRenderer {
    Task<PreparedPrint> PrepareAsync(PrintJob job,CancellationToken ct);
}
public interface IPrintArtifactStore {
    Task<PrintArtifact?> ReadArtifactAsync(Guid id,CancellationToken ct);
    Task SaveArtifactAsync(PrintArtifact artifact,CancellationToken ct);
}

// Persist the exact outgoing bytes and PNG before the printer is announced or contacted.
public sealed class ArchivedPrintRenderer(IPreparedPrintRenderer renderer,IPrintArtifactStore store,RuntimeState state) : IPrintRenderer,IPrintTemplateValidator {
    public void ValidateTemplate(UnitData unit,MarkerId marker) {
        if(renderer is IPrintTemplateValidator validator)validator.ValidateTemplate(unit,marker);
    }
    public async Task<byte[]> RenderAsync(PrintJob job,CancellationToken ct) {
        state.ClearPreview(job.Marker);
        var artifact=await store.ReadArtifactAsync(job.Id,ct);
        if(artifact is null) {
            if(job.RetryRoot is {} root) {
                var original=await store.ReadArtifactAsync(root,ct)??throw new InvalidDataException("Нет исходного отпечатка для повтора.");original.Validate();
                var source=job.RetrySourceUnit??job.Unit;
                var rebound=job.Unit.LabelFields?.GetValueOrDefault(ManualArticles.LineRequestKey) is {} key
                    ?ManualArticles.WithLineRequest(source,key):source;
                if(original.Info.Marker!=job.Marker||original.Info.UnitSha256!=LabelIdentity.UnitHash(source)||
                    LabelIdentity.UnitHash(rebound)!=LabelIdentity.UnitHash(job.Unit))
                    throw new InvalidDataException("Данные повтора отличаются от исходных.");
                artifact=PrintArtifact.Create(job,new(original.Prn,original.Png,original.Info.Width,original.Info.Height,original.Info.Dpi,original.Info.Rotation,original.Info.Language,original.Info.Warnings,original.Info.BlowAfterSensorMs,original.Info.WindowsMedia));
            } else artifact=PrintArtifact.Create(job,await renderer.PrepareAsync(job,ct));
            await store.SaveArtifactAsync(artifact,ct);
        }
        artifact.Validate(job);
        state.Preview(artifact.Info);
        return artifact.Prn;
    }
}

public sealed class MemoryPrintArtifactStore : IPrintArtifactStore {
    private readonly Dictionary<Guid,PrintArtifact> _items=[];
    private readonly object _gate=new();
    public Task<PrintArtifact?> ReadArtifactAsync(Guid id,CancellationToken ct) {
        ct.ThrowIfCancellationRequested();lock(_gate)return Task.FromResult(_items.TryGetValue(id,out var a)?Copy(a):null);
    }
    public Task SaveArtifactAsync(PrintArtifact artifact,CancellationToken ct) {
        ct.ThrowIfCancellationRequested();artifact.Validate();lock(_gate) {
            if(_items.TryGetValue(artifact.Info.JobId,out var old) && !old.SameAs(artifact))
                throw new InvalidDataException("Сохранённый отпечаток нельзя заменить.");
            _items[artifact.Info.JobId]=Copy(artifact);
            if(_items.Count>1000)_items.Remove(_items.Values.MinBy(a=>a.Info.CreatedUtc)!.Info.JobId);
        }return Task.CompletedTask;
    }
    private static PrintArtifact Copy(PrintArtifact a)=>a with{Info=a.Info with{Warnings=(string[])a.Info.Warnings.Clone()},Prn=(byte[])a.Prn.Clone(),Png=a.Png is null?null:(byte[])a.Png.Clone()};
}
