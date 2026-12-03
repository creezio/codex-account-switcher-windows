using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Creezio.Switcher
{
    internal static class InstanceRules
    {
        public static bool ValidId(string id) { Guid value; return id != null && id.Length == 32 && Guid.TryParseExact(id,"N",out value); }
        public static void Normalize(VaultData data)
        {
            if(data.Instances == null) data.Instances = new List<DesktopInstance>();
            if(data.Instances.Any(i=>i==null || (!i.IsLocal && !ValidId(i.Id))) || data.Instances.GroupBy(i=>i.Id).Any(g=>g.Count()>1))
                throw new InvalidDataException("Instances invalides dans le coffre.");
            if(!data.Instances.Any(i=>i.IsLocal)) data.Instances.Insert(0,new DesktopInstance {Id="local",Name="Session habituelle"});
            foreach(var instance in data.Instances) {
                if(String.IsNullOrWhiteSpace(instance.Name)) instance.Name = instance.IsLocal ? "Session habituelle" : "Instance Codex";
                if(instance.IsLocal) instance.Archived = false;
                if(String.IsNullOrEmpty(instance.HeadlessSandbox))instance.HeadlessSandbox="workspace-write";
                if(String.IsNullOrEmpty(instance.HeadlessApprovalPolicy))instance.HeadlessApprovalPolicy="on-request";
                if(!new[]{"read-only","workspace-write","danger-full-access"}.Contains(instance.HeadlessSandbox)||!new[]{"on-request","never"}.Contains(instance.HeadlessApprovalPolicy))
                    throw new InvalidDataException("Permissions du moteur sans fenêtre invalides.");
            }
            foreach(var profile in data.Profiles) {
                if(data.Version == 1) profile.AllInstances = true;
                if(profile.InstanceIds == null) profile.InstanceIds = new List<string>();
                profile.InstanceIds = profile.InstanceIds.Distinct().Where(id=>data.Instances.Any(i=>i.Id==id)).ToList();
                if(String.IsNullOrWhiteSpace(profile.Label)) profile.Label = String.IsNullOrWhiteSpace(profile.Email)?"Compte ChatGPT":profile.Email;
            }
            data.Version = 2;
        }
        public static IEnumerable<Profile> Available(VaultData data, DesktopInstance instance)
        { return data.Profiles.Where(p=>p.Allows(instance.Id)&&(!instance.AccountLocked||instance.AccountKey==p.Key)); }
        public static Profile Best(VaultData data, DesktopInstance instance)
        { return Available(data,instance).Where(p=>p.Score.HasValue && p.Score>0).OrderByDescending(p=>p.Score).FirstOrDefault(); }
        public static void RequireAvailable(Profile profile, DesktopInstance instance)
        {
            if(instance.Archived) throw new InvalidOperationException("Restaurez d'abord cette instance archivée.");
            if(instance.AccountLocked&&instance.AccountKey!=profile.Key) throw new InvalidOperationException("« "+instance.Name+" » est liée définitivement à un autre compte. Créez une autre instance pour ce compte.");
            if(!profile.Allows(instance.Id)) throw new InvalidOperationException("Ce compte n'est pas associé à cette instance. Modifiez ses associations dans Comptes.");
        }
    }

    public sealed class InstanceState
    {
        public string LaunchId { get; set; }
        public int HostPid { get; set; }
        public long HostStartTicks { get; set; }
        public int DesktopPid { get; set; }
        public long DesktopStartTicks { get; set; }
        public string Phase { get; set; }
        public string Message { get; set; }
        public bool WindowReady { get; set; }
        public bool NetworkWarning { get; set; }
        public bool Running { get; set; }
        public string AppToolsPipe { get; set; }
        public string Caption { get { return Phase=="unknown"?"État à vérifier":Phase=="stopping"?"Fermeture en cours":Phase=="crashed"?"Arrêt inattendu":Phase=="error"?"Échec du lancement":!Running?"Fermée":WindowReady?"Ouverte":Phase=="starting"?"Démarrage en cours":"En arrière-plan"; } }
    }
    public sealed class DesktopPackage
    {
        public string Family { get; set; }
        public string AppId { get; set; }
        public string Executable { get; set; }
    }
    public sealed class InstanceLaunch
    {
        public string Root { get; set; }
        public string InstanceId { get; set; }
        public string LaunchId { get; set; }
        public string DesktopExecutable { get; set; }
        public string AccountKey { get; set; }
        public string NativeCodexExecutable { get; set; }
        public string MetadataBridgeExecutable { get; set; }
        public string Name { get; set; }
    }
    internal static class InstancePaths
    {
        public static string Folder(string root,string id)
        {
            if(!InstanceRules.ValidId(id)) throw new InvalidOperationException("Identifiant d'instance non valide.");
            string path=Path.Combine(Path.GetFullPath(root),"instances",id);
            SafeFiles.RejectLinks(path); return path;
        }
        public static string Home(string root,string id) { return Path.Combine(Folder(root,id),"codex-home"); }
        public static string UserData(string root,string id) { return Path.Combine(Folder(root,id),"electron-profile"); }
        public static string LockName(string directory)
        {
            using(var sha=SHA256.Create()) return "Local\\Creezio.CodexInstance."+BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(directory).ToUpperInvariant()))).Replace("-","");
        }
    }
    internal sealed class InstanceBusyException : InvalidOperationException
    {
        internal InstanceBusyException():base("Cette instance est déjà verrouillée par une opération ou par son hôte. Actualisez son état ; utilisez Redémarrer si son processus répond encore."){}
    }
    internal sealed class InstanceLease : IDisposable
    {
        private readonly Mutex mutex;
        public InstanceLease(string directory)
        {
            mutex=new Mutex(false,InstancePaths.LockName(directory));
            bool acquired;
            try { acquired=mutex.WaitOne(0); } catch(AbandonedMutexException) { acquired=true; }
            if(!acquired) {mutex.Dispose();throw new InstanceBusyException();}
        }
        public void Dispose() {mutex.ReleaseMutex();mutex.Dispose();}
        public static bool Busy(string directory)
        {
            try {using(var lease=new InstanceLease(directory)) return false;} catch(InvalidOperationException) {return true;}
        }
    }
    internal interface IInstanceRuntime
    {
        InstanceState Probe(DesktopInstance instance);
        Task Start(DesktopInstance instance,CancellationToken token);
        Task Stop(DesktopInstance instance,CancellationToken token);
    }

    internal sealed class DesktopRuntime : IInstanceRuntime
    {
        private readonly string root;
        public DesktopRuntime(string vaultRoot) {root=Path.GetFullPath(vaultRoot);}
        internal static string PowerShell { get {return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"WindowsPowerShell","v1.0","powershell.exe");} }
        internal static string QuotePS(string value) {return "'"+value.Replace("'","''")+"'";}
        internal static string EncodePS(string value) {return Convert.ToBase64String(Encoding.Unicode.GetBytes(value));}
        internal static async Task<string> RunPowerShell(string command,CancellationToken token)
        {
            string guarded="$ErrorActionPreference='Stop'; try { "+command+" } catch { $launchFault=$_.Exception.GetBaseException(); $nativeCode=$null; if($launchFault -is [ComponentModel.Win32Exception]){$nativeCode=$launchFault.NativeErrorCode}; [Console]::Error.WriteLine(('CREEZIO_LAUNCH_ERROR='+(@{Type=$launchFault.GetType().Name;HResult=$launchFault.HResult;Native=$nativeCode}|ConvertTo-Json -Compress)));exit 1 }";
            var start=new ProcessStartInfo(PowerShell,"-NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand "+EncodePS(guarded)) {
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8
            };
            using(var process=Process.Start(start)) {
                var output=process.StandardOutput.ReadToEndAsync(); var error=process.StandardError.ReadToEndAsync();
                var deadline=DateTime.UtcNow.AddSeconds(25);
                while(!process.HasExited) {
                    if(token.IsCancellationRequested || DateTime.UtcNow>deadline) {try{process.Kill();}catch{} token.ThrowIfCancellationRequested();throw new InvalidOperationException("Le lanceur Windows n'a pas répondu. Réessayez.");}
                    await Task.Delay(100,token);
                }
                string result=await output,details=await error;
                if(process.ExitCode!=0) {
                    var failure=InstanceStartup.LauncherExit(process.ExitCode);
                    foreach(string line in details.Split('\n'))if(line.StartsWith("CREEZIO_LAUNCH_ERROR=",StringComparison.Ordinal)) {
                        try{var info=Json.Read<Dictionary<string,object>>(line.Substring("CREEZIO_LAUNCH_ERROR=".Length));string type=Json.Str(Json.Get(info,"Type"));var hr=Json.Number(Json.Get(info,"HResult"));var native=Json.Number(Json.Get(info,"Native"));if(System.Text.RegularExpressions.Regex.IsMatch(type,"^[A-Za-z0-9_]{1,80}$")&&hr.HasValue)failure=InstanceStartup.FailureCode(null,"windows-launcher",type,(int)hr.Value,native.HasValue?(int?)native.Value:null,process.ExitCode);}catch{}
                    }
                    throw new InstanceStartupException(failure);
                }
                return result.Trim();
            }
        }
        internal static async Task<DesktopPackage> FindPackage(CancellationToken token)
        {
            string command="$ErrorActionPreference='Stop'; [Console]::OutputEncoding=[Text.Encoding]::UTF8; "+
                "$p=Get-AppxPackage -Name OpenAI.Codex | Sort-Object Version -Descending | Select-Object -First 1; if(-not $p){throw 'missing'}; "+
                "$m=Get-AppxPackageManifest -Package $p.PackageFullName; $a=$m.Package.Applications.Application | Where-Object {$_.Executable -match '(?i)(ChatGPT|Codex)\\.exe$'} | Select-Object -First 1; if(-not $a){throw 'missing'}; "+
                "@{Family=$p.PackageFamilyName;AppId=$a.Id;Executable=(Join-Path $p.InstallLocation $a.Executable)} | ConvertTo-Json -Compress";
            var package=Json.Read<DesktopPackage>(await RunPowerShell(command,token));
            if(package==null || String.IsNullOrWhiteSpace(package.Family) || String.IsNullOrWhiteSpace(package.AppId) || !File.Exists(package.Executable))
                throw new InvalidOperationException("L'installation de bureau Codex n'est pas reconnue.");
            return package;
        }
        internal static bool SameProcess(int id,long ticks)
        {
            return ProcessIdentity.Matches(id,ticks);
        }
        public InstanceState Probe(DesktopInstance instance)
        {
            if(instance.IsLocal) return DesktopWindows.LocalState(root);
            string folder=InstancePaths.Folder(root,instance.Id), path=Path.Combine(folder,"state.json");
            try {
                bool held=InstanceLease.Busy(folder);
                InstanceState state;
                try{state=File.Exists(path)?Json.Read<InstanceState>(SafeFiles.ReadText(path)):new InstanceState {Phase="stopped"};if(state==null)throw new InvalidDataException();}
                catch{
                    // Only a matching failure before child creation proves a corrupt status has no live desktop.
                    var request=Json.Read<InstanceLaunch>(SafeFiles.ReadText(Path.Combine(folder,"launch.json")));
                    var failed=InstanceStartup.Read(folder,request.LaunchId);
                    if(!held&&failed!=null&&new[]{"prepare-profile","recover-temporaries","write-state","start-desktop","windows-launcher"}.Contains(failed.Stage))
                        return new InstanceState{LaunchId=request.LaunchId,Phase="error",Message=failed.Message};
                    throw;
                }
                bool desktop=SameProcess(state.DesktopPid,state.DesktopStartTicks);
                bool window=false;
                if(desktop)using(var process=Process.GetProcessById(state.DesktopPid))window=process.MainWindowHandle!=IntPtr.Zero;
                Reconcile(state,held,desktop,window);
                if(!state.Running) {
                    string launch=state.LaunchId;
                    try{string requestPath=Path.Combine(folder,"launch.json");if(File.Exists(requestPath))launch=Json.Read<InstanceLaunch>(SafeFiles.ReadText(requestPath)).LaunchId;}catch{}
                    var failure=InstanceStartup.Read(folder,launch);
                    if(failure!=null){state.LaunchId=launch;state.Phase=failure.ErrorType=="CodexUnexpectedExit"?"crashed":"error";state.Message=failure.Message;}
                    else if(state.LaunchId!=launch){state.Phase="stopped";state.Message=null;}
                }
                return state;
            } catch {return new InstanceState {Running=true,Phase="unknown",Message="État indéterminé : aucune modification de cette instance n'est autorisée."};}
        }
        internal static void Reconcile(InstanceState state,bool held,bool desktop,bool window)
        {
            bool interrupted=state.Running&&state.DesktopPid>0&&state.DesktopStartTicks>0&&new[]{"running","background","starting"}.Contains(state.Phase);
            state.Running=held||desktop;state.WindowReady=desktop&&window;
            if(!state.Running){
                if(interrupted){state.Phase="crashed";state.Message=InstanceStartup.InterruptedMessage;}
                else if(state.Phase!="error"&&state.Phase!="crashed")state.Phase="stopped";
                state.AppToolsPipe=null;return;
            }
            if(state.Phase=="stopping"||state.Phase=="error"||state.Phase=="unknown")return;
            // Old hosts report "starting" forever after the user closes the last window.
            bool started=state.DesktopStartTicks>0&&DateTime.UtcNow.Ticks-state.DesktopStartTicks>TimeSpan.FromSeconds(45).Ticks;
            state.Phase=window?"running":desktop&&(started||state.Phase=="running"||state.Phase=="background")?"background":"starting";
        }
        internal static string HostExecutable()
        {
            string host=System.Reflection.Assembly.GetExecutingAssembly().Location;
#if NETCOREAPP
            host=Path.ChangeExtension(host,".exe");
#endif
            return host;
        }
        internal static Task ActivatePackage(DesktopPackage package,string command,string args,CancellationToken token)
        {
            return RunPowerShell("$ErrorActionPreference='Stop'; Invoke-CommandInDesktopPackage -PackageFamilyName "+QuotePS(package.Family)+" -AppId "+QuotePS(package.AppId)+" -Command "+QuotePS(command)+" -Args "+QuotePS(args)+" -PreventBreakaway",token);
        }
        internal async Task Reopen(DesktopInstance instance,CancellationToken token)
        {
            var state=Probe(instance);
            if(instance.IsLocal||!state.Running||state.Phase=="unknown"||state.Phase=="stopping"||!SameProcess(state.HostPid,state.HostStartTicks))
                throw new InvalidOperationException("L’instance ne peut pas être réactivée dans cet état. Actualisez son état avant de réessayer.");
            var package=await FindPackage(token);
            string path=Path.Combine(InstancePaths.Folder(root,instance.Id),"launch.json");
            await ActivatePackage(package,HostExecutable(),"--instance-show \""+path+"\" "+state.LaunchId,token);
        }
        public async Task Start(DesktopInstance instance,CancellationToken token)
        {
            if(instance.IsLocal) throw new InvalidOperationException("Ouvrez votre session habituelle avec son raccourci Codex.");
            if(instance.Archived) throw new InvalidOperationException("Restaurez l'instance avant de l'ouvrir.");
            if(Probe(instance).Running) throw new InvalidOperationException("Cette instance est déjà ouverte.");
            var package=await FindPackage(token);
            string folder=InstancePaths.Folder(root,instance.Id);
            var accounts=new AccountService(root);var selected=NamedInstances.Resolve(accounts,instance.Id);NamedInstances.VerifyAccount(accounts,selected);
            if(selected.AccountKey!=instance.AccountKey)throw new InvalidOperationException("Le compte de cette instance a change avant son lancement.");
            string native=accounts.Settings.CodexExecutable,bridge=Path.Combine(Path.GetDirectoryName(HostExecutable()),"SwitcherCodexBridge.exe");
            if(String.IsNullOrWhiteSpace(native)||!File.Exists(native)||!File.Exists(bridge))throw new InvalidOperationException("Le moteur Codex ou la passerelle locale de cette version de Switcher est indisponible.");
            var request=new InstanceLaunch {Root=root,InstanceId=instance.Id,LaunchId=Guid.NewGuid().ToString("N"),DesktopExecutable=package.Executable,Name=instance.Name,AccountKey=instance.AccountKey,NativeCodexExecutable=Path.GetFullPath(native),MetadataBridgeExecutable=Path.GetFullPath(bridge)};
            string preparation="acquire-instance";
            try{using(var lease=new InstanceLease(folder)) {
                preparation="recover-temporaries";AtomicFiles.RecoverLegacyInstance(folder);
                preparation="write-request";SafeFiles.AtomicWrite(Path.Combine(folder,"launch.json"),Encoding.UTF8.GetBytes(Json.Write(request)));
            }}catch(Exception error){var failure=InstanceStartup.Failure(request.LaunchId,preparation,error);throw new InvalidOperationException(failure.Message,error);}
            string host=HostExecutable();
            string hostArgs="--instance-host \""+Path.Combine(folder,"launch.json")+"\"";
            string command="$ErrorActionPreference='Stop'; Invoke-CommandInDesktopPackage -PackageFamilyName "+QuotePS(package.Family)+" -AppId "+QuotePS(package.AppId)+" -Command "+QuotePS(host)+" -Args "+QuotePS(hostArgs)+" -PreventBreakaway";
            try {
                await RunPowerShell(command,token);
                var deadline=DateTime.UtcNow.AddSeconds(45);
                while(DateTime.UtcNow<deadline) {
                    token.ThrowIfCancellationRequested();
                    var failure=InstanceStartup.Read(folder,request.LaunchId);
                    if(failure!=null)throw new InvalidOperationException(failure.Message);
                    var state=Probe(instance);
                    if(state.LaunchId==request.LaunchId) {
                        if(state.Phase=="error" || (!state.Running && state.Phase=="stopped")) throw new InvalidOperationException(state.Message ?? "L'instance s'est arrêtée pendant le lancement.");
                        if(state.WindowReady && state.Running) return;
                    }
                    await Task.Delay(250,token);
                }
                throw new InvalidOperationException(InstanceStartup.Timeout(Probe(instance),request.LaunchId));
            } catch(OperationCanceledException) {
                SafeFiles.AtomicWrite(Path.Combine(folder,"stop.json"),Encoding.UTF8.GetBytes(Json.Write(new {LaunchId=request.LaunchId})));
                throw;
            } catch(InstanceStartupException error) {
                error.Result.LaunchId=request.LaunchId;
                try{InstanceStartup.Save(folder,error.Result);}catch{}
                throw;
            }
        }
        public async Task Stop(DesktopInstance instance,CancellationToken token)
        {
            if(instance.IsLocal){await DesktopWindows.StopLocal(root,token);return;}
            var state=Probe(instance);
            if(!state.Running) return;
            if(String.IsNullOrEmpty(state.LaunchId) || !SameProcess(state.HostPid,state.HostStartTicks))
                throw new InvalidOperationException("Cette fenêtre n'est pas contrôlée par le switcher. Fermez-la directement dans Codex.");
            SafeFiles.AtomicWrite(Path.Combine(InstancePaths.Folder(root,instance.Id),"stop.json"),Encoding.UTF8.GetBytes(Json.Write(new {LaunchId=state.LaunchId})));
            var deadline=DateTime.UtcNow.AddSeconds(20);
            while(DateTime.UtcNow<deadline && Probe(instance).Running) await Task.Delay(250,token);
            if(Probe(instance).Running) throw new InvalidOperationException("La fermeture n'est pas encore terminée. Le compte de l'instance reste inchangé.");
        }
    }
}
