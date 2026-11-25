using PackLabelling.Contracts;

namespace PackLabelling.Core;

// Shared PLC handshake for initial prints and application retries. Callers retain
// responsibility for sending bytes, recording delivery and deciding retry eligibility.
internal sealed class ApplicatorPrintPreparation(MarkerOptions options,EquipmentOptions settings,
    RuntimeState state,IPrintRenderer renderer,PlcBus bus) {
    public async Task<byte[]> PrepareAsync(PrintJob job,PlcPermit permit,string sensorError,CancellationToken ct) {
        state.RequirePrinter(options.Id);
        var bytes=await renderer.RenderAsync(job,ct);
        state.RequirePrinter(options.Id);
        await bus.WriteAsync(options.ApplicatorPlcId,new(PlcCommandCode.AnnouncePrint,job.Sequence,(uint)state.BlowAfterSensorMs(job)),ct,permit);
        // This acknowledgement means the PLC has checked sensors and enabled the air assist.
        await bus.WaitAsync(options.ApplicatorPlcId,
            f=>f.PrintPermitSequence==job.Sequence&&f.Cycle==ApplicatorStep.Printing,
            settings.PrepareAckTimeoutMs,ct,permit);
        var frame=state.RequirePlc(options.ApplicatorPlcId,permit.Generation,permit.Frame.RunEpoch).Frame;
        if(frame.Fault||!frame.HomePosition||frame.PadContact||frame.LowerPosition||frame.LabelPresent)
            throw new IOException(sensorError);
        state.RequirePrinter(options.Id);
        return bytes;
    }

    public async Task WaitForLabelAsync(PrintJob job,PlcPermit permit,CancellationToken ct) {
        try {
            await bus.WaitAsync(options.ApplicatorPlcId,
                f=>f.LabelReady&&f.LabelPresent&&f.PrintedSequence==job.Sequence&&f.Cycle==ApplicatorStep.AwaitingApply,
                settings.PrintedTimeoutMs,ct,permit);
        } catch(TimeoutException ex){throw new TimeoutException("Нет готовой этикетки.",ex);}
    }
}
