using PackLabelling.Contracts;

namespace PackLabelling.Core;

// Shared PLC handshake for initial prints and application retries. Callers retain
// responsibility for sending bytes, recording delivery and deciding retry eligibility.
internal sealed class ApplicatorPrintPreparation(MarkerOptions options,EquipmentOptions settings,
    RuntimeState state,IPrintRenderer renderer,PlcBus bus) {
    public async Task<byte[]> PrepareAsync(PrintJob job,PlcPermit permit,string sensorError,CancellationToken ct) {
        var bytes=await renderer.RenderAsync(job,ct);
        await bus.WriteAsync(options.ApplicatorPlcId,new(PlcCommandCode.AnnouncePrint,job.Sequence,(uint)state.BlowAfterSensorMs(job)),ct,permit);
        // This acknowledgement means the PLC has checked sensors and enabled the air assist.
        await bus.WaitAsync(options.ApplicatorPlcId,
            f=>f.PrintPermitSequence==job.Sequence&&f.Cycle==ApplicatorStep.Printing,
            settings.PrepareAckTimeoutMs,ct,permit);
        var frame=state.RequirePlc(options.ApplicatorPlcId,permit.Generation,permit.Frame.RunEpoch).Frame;
        if(frame.Fault||!frame.HomePosition||frame.PadContact||frame.LowerPosition||frame.LabelPresent)
            throw new IOException(sensorError);
        return bytes;
    }

    public Task PrintDispatchedAsync(PrintJob job,PlcPermit permit,CancellationToken ct)=>options.Transport=="WindowsDriver"?
        bus.WriteAsync(options.ApplicatorPlcId,new(PlcCommandCode.PrintDispatched,job.Sequence),ct,permit):Task.CompletedTask;

    public Task WaitForLabelAsync(PrintJob job,PlcPermit permit,CancellationToken ct)=>
        bus.WaitAsync(options.ApplicatorPlcId,
            f=>f.LabelReady&&f.LabelPresent&&f.PrintedSequence==job.Sequence&&f.Cycle==ApplicatorStep.AwaitingApply,
            settings.PrintedTimeoutMs,ct,permit);
}
