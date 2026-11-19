using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;
using PackLabelling.Service;

internal static class WindowsConfigurationChecks {
    private static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    public static async Task RunAsync() {
        Check(WindowsRegistrySettings.IsAdministrator,"Windows configuration checks require the CI administrator token.");
        using var restricted=RestrictedToken();
        WindowsIdentity.RunImpersonated(restricted,()=>Check(!WindowsRegistrySettings.IsAdministrator,"The restricted token still has an enabled Administrators SID."));
        string path=@"SOFTWARE\PackLabelling.Tests\"+Guid.NewGuid().ToString("N");
        try {
            var options=new EquipmentOptions{StationId="registry-check",LocalSqlConnectionString="Server=localhost;Database=PackLabelling;User Id=packlabelling_service;Password=Test_only_secret_2026!;Encrypt=True;TrustServerCertificate=True"};
            foreach(var role in new[]{PlcRole.RollLine,PlcRole.PalletLine,PlcRole.RollApplicator,PlcRole.PalletSide1Applicator,PlcRole.PalletSide2Applicator})options.Plcs.Add(new(){Id=role.ToString(),Role=role});
            foreach(var id in Enum.GetValues<MarkerId>())options.Markers.Add(new(){Id=id,ApplicatorPlcId=(id==MarkerId.Roll?PlcRole.RollApplicator:id==MarkerId.PalletSide1?PlcRole.PalletSide1Applicator:PlcRole.PalletSide2Applicator).ToString(),Transport="Tcp",TemplateFile="label.prn"});
            var value=RegisteredApplicationSettings.From(options);var store=new WindowsRegistrySettings(path);store.Save(value,0);
            var read=store.Read();Check(read?.Revision==1&&read.Application.StationId=="registry-check"&&read.LocalDatabase.Password=="Test_only_secret_2026!","Registry/DPAPI round trip changed credentials or identity.");
            using(var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64))using(var key=root.OpenSubKey(path)!) {
                var blob=(byte[])key.GetValue("Active")!;
                Check(!System.Text.Encoding.UTF8.GetString(blob).Contains("Test_only_secret",StringComparison.Ordinal),"Registry contains a plaintext password.");
                var security=key.GetAccessControl(AccessControlSections.Access|AccessControlSections.Owner);
                Check(security.AreAccessRulesProtected&&security.GetOwner(typeof(SecurityIdentifier)).Value=="S-1-5-32-544","Configuration key inherits broad permissions or has a user owner.");
                foreach(RegistryAccessRule rule in security.GetAccessRules(true,true,typeof(SecurityIdentifier))) {
                    string sid=rule.IdentityReference.Value;
                    if(sid is not ("S-1-5-18" or "S-1-5-32-544"))Check((rule.RegistryRights&(RegistryRights.SetValue|RegistryRights.CreateSubKey|RegistryRights.ChangePermissions|RegistryRights.TakeOwnership))==0,"A non-admin registry reader can change settings.");
                }
            }
            WindowsIdentity.RunImpersonated(restricted,()=>{bool denied=false;try{store.Save(value,1);}catch(UnauthorizedAccessException){denied=true;}Check(denied,"A filtered token saved protected registry settings.");});
            bool conflict=false;try{store.Save(value,0);}catch(InvalidOperationException){conflict=true;}Check(conflict&&store.Read()?.Revision==1,"An old editor overwrote current registry settings.");
            store.StageRecovery(value);Check(store.Read(pending:true)?.LocalDatabase.Password==value.LocalDatabase.Password,"Pending recovery credential was lost.");
            Console.WriteLine("PASS: HKLM64 DPAPI, administrator-only writes, filtered-token rejection, revision conflicts and pending recovery credentials");
        } finally {using var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);root.DeleteSubKeyTree(path,false);}
        await PipeAuthorizationAsync(restricted);
    }
    private static async Task PipeAuthorizationAsync(SafeAccessTokenHandle restricted) {
        var options=new EquipmentOptions{Simulation=true,PipeName="PackLabelling.AdminCheck."+Guid.NewGuid().ToString("N")};
        var state=new RuntimeState(options,marking:new(false,false));state.SetDatabase(true);var saved=new SaveStore();var catalog=new Catalog();var articles=new EditableCatalog();
        var commands=new OperatorCommands(state,new SimulationRepository(),[],settings:new(null,options,state),catalog:articles,windowsPrinters:catalog,applicationConfiguration:saved);
        using var server=new PipeServer(options,commands,state);var stopped=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);server.ShutdownRequested+=()=>stopped.TrySetResult();await server.StartAsync(default);
        try {
            UiReply Call(CommandKind kind) {
                using var pipe=new NamedPipeClientStream(".",options.PipeName,PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification);pipe.Connect(5000);
                var request=new UiRequest(Guid.NewGuid(),kind,ApplicationSettingsJson:"{}",ExpectedConfigurationRevision:0,ProductCode:"000001",ManualArticle:new(new(){["ProductEKN"]="000001",["ProductCategory"]="Тест"}),ExpectedArticleVersion:"version");
                using var timeout=new CancellationTokenSource(5000);
                PipeWire.WriteAsync(pipe,request,timeout.Token).GetAwaiter().GetResult();return PipeWire.ReadAsync<UiReply>(pipe,timeout.Token).GetAwaiter().GetResult();
            }
            foreach(var kind in new[]{CommandKind.GetEquipmentSettings,CommandKind.SaveEquipmentSettings,CommandKind.ListWindowsPrinters,CommandKind.SaveApplicationSettings,CommandKind.StopForSettings,CommandKind.ReadArticleForEdit,CommandKind.UpdateLocalArticle,CommandKind.DeleteLocalArticle})
                WindowsIdentity.RunImpersonated(restricted,()=>Check(!Call(kind).Accepted,"A raw non-admin pipe request bypassed the settings UI: "+kind));
            Check(saved.Calls==0&&catalog.Calls==0&&articles.Calls==0,"Rejected requests reached the registry, article editor or printer catalog.");
            WindowsIdentity.RunImpersonated(restricted,()=>Check(Call(CommandKind.Snapshot).Accepted,"An operator lost ordinary snapshot access."));
            WindowsIdentity.RunImpersonated(restricted,()=>Check(Call(CommandKind.ListLocalArticles).Accepted,"An operator lost read-only article catalog access."));
            Check(Call(CommandKind.ReadArticleForEdit).Accepted&&Call(CommandKind.UpdateLocalArticle).Accepted&&Call(CommandKind.DeleteLocalArticle).Accepted&&articles.Calls==3,"An administrator cannot edit local articles through the real pipe.");
            Check(Call(CommandKind.GetEquipmentSettings).Accepted,"An administrator cannot read settings.");
            Check(Call(CommandKind.ListWindowsPrinters).Accepted&&catalog.Calls==1&&catalog.Impersonation==TokenImpersonationLevel.None,"Printer enumeration did not run under the service identity.");
            Check(Call(CommandKind.SaveApplicationSettings).Accepted&&saved.Calls==1&&state.ConfigurationBlocked,"An admin save did not reserve configuration and require restart.");
            Check(Call(CommandKind.StopForSettings).Accepted,"An administrator could not request a safe configuration stop.");await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Console.WriteLine("PASS: real named-pipe client tokens deny non-admin settings and keep printer enumeration in the service account");
        } finally {await server.StopAsync(default);}
    }
    private sealed class SaveStore:IApplicationConfigurationStore {public int Calls;public Task SaveAsync(string configuration,long revision,CancellationToken ct){Calls++;return Task.CompletedTask;}}
    private sealed class EditableCatalog:ILocalArticleCatalog,IEditableArticleCatalog {
        public int Calls;
        public Task<ArticleTablePage> ListArticlesAsync(int offset,int size,CancellationToken ct)=>Task.FromResult(new ArticleTablePage(1,0,["ProductEKN"],[["000001"]]));
        public Task<ArticleEditView> ReadArticleForEditAsync(string code,CancellationToken ct){Calls++;return Task.FromResult(new ArticleEditView(code,"version",new(){["ProductEKN"]=code}));}
        public Task UpdateLocalArticleAsync(string code,string expected,ManualArticleDraft draft,CancellationToken ct){Calls++;return Task.CompletedTask;}
        public Task DeleteLocalArticleAsync(string code,string version,CancellationToken ct){Calls++;return Task.CompletedTask;}
    }
    private sealed class Catalog:IWindowsPrinterCatalog {public int Calls;public TokenImpersonationLevel Impersonation;public Task<WindowsPrinterCatalogView> ReadAsync(CancellationToken ct){Calls++;using var identity=WindowsIdentity.GetCurrent();Impersonation=identity.ImpersonationLevel;return Task.FromResult(new WindowsPrinterCatalogView(["fixture queue"],identity.Name));}}
    private static SafeAccessTokenHandle RestrictedToken() {
        using var identity=WindowsIdentity.GetCurrent(TokenAccessLevels.Duplicate|TokenAccessLevels.Query|TokenAccessLevels.Impersonate);
        var sid=new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null);byte[] bytes=new byte[sid.BinaryLength];sid.GetBinaryForm(bytes,0);
        IntPtr sidMemory=Marshal.AllocHGlobal(bytes.Length),entry=Marshal.AllocHGlobal(Marshal.SizeOf<SidAndAttributes>());
        try {
            Marshal.Copy(bytes,0,sidMemory,bytes.Length);Marshal.StructureToPtr(new SidAndAttributes{Sid=sidMemory},entry,false);
            if(!CreateRestrictedToken(identity.AccessToken,0,1,entry,0,IntPtr.Zero,0,IntPtr.Zero,out var token))throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            return token;
        } finally {Marshal.FreeHGlobal(entry);Marshal.FreeHGlobal(sidMemory);}
    }
    [StructLayout(LayoutKind.Sequential)]private struct SidAndAttributes {public IntPtr Sid;public uint Attributes;}
    [DllImport("advapi32.dll",SetLastError=true)][return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateRestrictedToken(SafeAccessTokenHandle token,uint flags,uint disableCount,IntPtr disableSids,uint deleteCount,IntPtr deletePrivileges,uint restrictCount,IntPtr restrictSids,out SafeAccessTokenHandle result);
}
