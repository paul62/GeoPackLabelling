using PackLabelling.Contracts;
using PackLabelling.Core;

internal static class PalletPositionChecks {
    private static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    private static async Task Eventually(Func<bool> ready){using var timeout=new CancellationTokenSource(6000);while(!ready())await Task.Delay(20,timeout.Token);}
    public static async Task IndependentRequests() {
        await using var f=new Fixture(includeLines:true);await f.Start();f.State.SetDatabase(true);f.State.SetMarking(UnitKind.Roll,false);f.State.SetRunning(true);
        var second=f.LinePlcs[UnitKind.Pallet].Second!;
        await Eventually(()=>f.LinePlcs[UnitKind.Pallet].Preparations==1);
        Check(f.Printers[MarkerId.PalletSide2].Calls==0,"First pallet request also printed side 2.");
        f.LinePlcs[UnitKind.Pallet].ApplyRequest=true;await Eventually(()=>f.LinePlcs[UnitKind.Pallet].Completions==1);
        Check(f.Plcs[MarkerId.PalletSide1].Applications==1&&f.Plcs[MarkerId.PalletSide2].Applications==0,"First apply request moved both applicators.");
        second.Request=true;await Eventually(()=>second.Preparations==1);
        Check(f.Plcs[MarkerId.PalletSide2].Applications==0,"Side 2 applied before its own request.");
        second.ApplyRequest=true;second.ApplySequence=11;await Eventually(()=>second.Completions==1);
        Check(f.Plcs[MarkerId.PalletSide2].Applications==1&&f.Printers.Values.Sum(p=>p.Calls)==2,"Sequential pallet requests duplicated a successful side.");
    }
    public static async Task FailureIsolation() {
        await using var f=new Fixture(includeLines:true);f.Plcs[MarkerId.PalletSide1].NoLabelFailures=1;
        await f.Start();f.State.SetDatabase(true);f.State.SetMarking(UnitKind.Roll,false);f.State.SetRunning(true);
        await Eventually(()=>f.LinePlcs[UnitKind.Pallet].Rejections==1);
        Check(f.Printers[MarkerId.PalletSide2].Calls==0&&f.LinePlcs[UnitKind.Pallet].Second!.Completions==0,"A side-1 failure touched the independent side-2 channel.");
    }
}
