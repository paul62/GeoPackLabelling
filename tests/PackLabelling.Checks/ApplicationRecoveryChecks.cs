using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;

internal static class ApplicationRecoveryChecks {
    private static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    public static async Task TwoAttempts() {
        foreach(int failures in new[]{1,2}) {
            await using var f=new Fixture(recoveries:true);f.Plcs[MarkerId.Roll].ApplyFailures=failures;await f.Start();
            var unit=f.Roll with{LabelFields=System.Collections.Immutable.ImmutableSortedDictionary.Create<string,string>().Add("УникКод","UNCHANGED-QR000000000000000")};
            f.Markers[MarkerId.Roll].TryQueue(MarkerAction.PrintAndApply,"retry-apply",unit,out var done);
            try{await done.WaitAsync(TimeSpan.FromSeconds(6));Check(failures==1,"Two failures completed without operator input.");}
            catch(ApplicationRecoveryRequiredException){Check(failures==2,"First failure did not get its second attempt.");}
            Check(f.Plcs[MarkerId.Roll].Applications==2&&f.Printers[MarkerId.Roll].Calls==2,"Wrong application/print attempt count.");
            Check(f.Repository.Jobs.All(j=>j.Unit.LabelFields!["УникКод"]=="UNCHANGED-QR000000000000000"),"Retry changed the code.");
            var pending=await f.Repository.ReadRollRecoveriesAsync(default);
            Check(failures==1?pending.Length==0:pending.Length==1&&pending[0].Attempts==2,"Wrong recovery prompt state.");
        }
    }
    public static async Task PalletSides() {
        foreach(var id in new[]{MarkerId.PalletSide1,MarkerId.PalletSide2}) {
            await using var f=new Fixture(recoveries:true);f.Plcs[id].ApplyFailures=1;await f.Start();
            f.Markers[id].TryQueue(MarkerAction.PrintAndApply,"pallet-attempt",f.Pallet,out var done);await done.WaitAsync(TimeSpan.FromSeconds(6));
            Check(f.Plcs[id].Applications==2&&f.Plcs.Where(p=>p.Key!=id).All(p=>p.Value.Applications==0),"A pallet retry moved another applicator.");
        }
    }
    public static async Task RetryPreparationFailures() {
        foreach(string failure in new[]{"permit","confirmation","transport"}) {
            Action beforeRetry=()=>{};
            await using var f=new Fixture(_=>new RetryRenderer(()=>beforeRetry()),recoveries:true);
            var plc=f.Plcs[MarkerId.Roll];
            var printer=f.Printers[MarkerId.Roll];
            plc.ApplyFailures=1;
            f.Settings.PrepareAckTimeoutMs=1000;
            f.Settings.PrintedTimeoutMs=1000;
            f.Settings.Markers[0].MaxPrintAttempts=3;
            beforeRetry=()=>{
                if(failure=="permit")plc.IssuePrintPermit=false;
                if(failure=="confirmation")plc.ConfirmPrint=false;
                if(failure=="transport")printer.Fail=true;
            };
            await f.Start();
            Check(f.Markers[MarkerId.Roll].TryQueue(MarkerAction.PrintAndApply,"retry-"+failure,f.Roll,out var done),"Queue rejected.");
            try {
                await done.WaitAsync(TimeSpan.FromSeconds(6));
                throw new Exception("Retry preparation failure was accepted: "+failure);
            } catch(ApplicationRecoveryRequiredException) { }
            Check(plc.Applications==1,"An unconfirmed retry moved the applicator: "+failure);
            Check(printer.Calls==(failure=="permit"?1:2),"Retry printed without permission or repeated an uncertain delivery: "+failure);
            Check(f.Repository.Jobs.Length==2&&f.Repository.Jobs.All(j=>j.Stage==JobStage.Uncertain),"Failed retry lost its durable audit: "+failure);
            var pending=await f.Repository.ReadRollRecoveriesAsync(default);
            Check(pending.Length==1&&pending[0].Attempts==2,"Failed retry did not require operator recovery: "+failure);
        }
    }
    private sealed class RetryRenderer(Action beforeRetry):IPrintRenderer {
        private int _calls;
        public Task<byte[]> RenderAsync(PrintJob job,CancellationToken ct) {
            if(++_calls==2)beforeRetry();
            return new SimulationRenderer().RenderAsync(job,ct);
        }
    }
}
