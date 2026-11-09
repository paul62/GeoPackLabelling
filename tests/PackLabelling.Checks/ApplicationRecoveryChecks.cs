using PackLabelling.Contracts;
using PackLabelling.Core;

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
}
