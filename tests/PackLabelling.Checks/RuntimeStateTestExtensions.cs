using PackLabelling.Contracts;
using PackLabelling.Core;

// Legacy test scenarios express their old start/stop intent through the new controls.
// There is no global Start/Pause state in the production runtime.
internal static class RuntimeStateTestExtensions {
    public static void SetRunning(this RuntimeState state,bool value) {
        if(!value) {
            foreach(var marker in Enum.GetValues<MarkerId>())state.HoldAutomatic(marker,"Test scenario requires operator confirmation.");
            return;
        }
        foreach(var kind in Enum.GetValues<UnitKind>()) {
            if(!state.MarkingEnabled(kind)||!state.Snapshot().Plcs.Any(p=>(p.Role is PlcRole.RollLine or PlcRole.RollApplicator)==(kind==UnitKind.Roll)))continue;
            state.SetMarking(kind,false);state.SetMarking(kind,true);
        }
    }
}
