using PackLabelling.Contracts;

namespace PackLabelling.Core;

// Shared PLC handshake for initial prints and application retries. Callers retain
// responsibility for sending bytes, recording delivery and deciding retry eligibility.
internal sealed class ApplicatorPrintPreparation(MarkerOptions options,EquipmentOptions settings,
    RuntimeState state,IPrintRenderer renderer,PlcBus bus) {
    public async Task<byte[]> PrepareAsync(PrintJob job,PlcPermit permit,CancellationToken ct) {
        var bytes=await renderer.RenderAsync(job,ct);
        await bus.WriteAsync(options.ApplicatorPlcId,new(PlcCommandCode.AnnouncePrint,job.Sequence,(uint)state.BlowAfterSensorMs(job)),ct,permit,
            beforeCommit:()=>state.RequirePrinter(options.Id));
        // This acknowledgement means the PLC has checked sensors and enabled the air assist.
        await bus.WaitAsync(options.ApplicatorPlcId,
            f=>f.PrintPermitSequence==job.Sequence&&f.Cycle==ApplicatorStep.Printing,
            settings.PrepareAckTimeoutMs,ct,permit);
        return bytes;
    }

    public async Task WaitForLabelAsync(PrintJob job,PlcPermit permit,CancellationToken ct) {
        try {
            await bus.WaitAsync(options.ApplicatorPlcId,
                f=>f.LabelReady&&f.PrintedSequence==job.Sequence,
                settings.PrintedTimeoutMs,ct,permit);
        } catch(TimeoutException ex){throw new TimeoutException("Нет готовой этикетки.",ex);}
    }
}
