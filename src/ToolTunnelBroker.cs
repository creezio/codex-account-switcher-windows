using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Creezio.Switcher
{
    internal sealed class ToolBrokerState
    {
        public string Root {get;set;} public string Home {get;set;} public string Account {get;set;}
        public string Executable {get;set;} public string NativeExecutable {get;set;} public string Version {get;set;}
        public string Pipe {get;set;} public string Generation {get;set;} public int Pid {get;set;} public long Started {get;set;}
    }
    internal sealed class ToolBrokerDrain
    {public string Id {get;set;} public int Pid {get;set;} public long Started {get;set;}}
    internal sealed class ToolBrokerRequester
    {public int Pid {get;set;} public long Started {get;set;} public string CreatedUtc {get;set;}}
    internal sealed class ToolBrokerStartRequest
    {
        public string Home {get;set;} public string Account {get;set;} public string NativeExecutable {get;set;} public string RelayExecutable {get;set;} public string Version {get;set;}
        public string State {get;set;} public string Error {get;set;} public ToolBrokerRequester[] Requesters {get;set;}
    }

    // A single tools-only native server per profile. Only trusted Switcher binaries
    // use this private local transport, after their normal sharing/access checks.
    // No arbitrary RPC, model turn, user conversation or approval handler is exposed.
    internal static class ToolTunnelBroker
    {
        private const int RequestLimit=ToolPayloadLimits.RequestFrameBytes,ResponseLimit=4000000,IdleMilliseconds=20000;
        [DllImport("kernel32.dll",SetLastError=true)]private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint id);
        [DllImport("kernel32.dll",SetLastError=true)]private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out uint id);
        private static string Record(string home){return "tools-broker-"+RelayIntegration.HomeKey(home)+".dpapi";}
        private static string StartRecord(string home){return "tools-start-"+RelayIntegration.HomeKey(home)+".dpapi";}
        private static string Admission(string home){return Path.Combine(home,".creezio-headless-tools-admission.lock");}
        private static string DrainPath(string home){return Path.Combine(home,".creezio-headless-tools-drain.json");}
        private static bool Sharing(IOException error){return (error.HResult&0xffff)==32||(error.HResult&0xffff)==33;}
        private static string RelayExecutable(){string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"CreezioRelay.exe");SafeFiles.RejectLinks(path);if(!File.Exists(path))throw new InvalidOperationException("CreezioRelay.exe doit accompagner le Switcher.");return path;}
        private static bool Same(string first,string second){return !String.IsNullOrEmpty(first)&&!String.IsNullOrEmpty(second)&&RelayStore.SamePath(first,second);}
        private static long Started(int pid){using(var process=Process.GetProcessById(pid))return process.StartTime.ToUniversalTime().Ticks;}
        private static bool Alive(int pid,long started){try{return DesktopRuntime.SameProcess(pid,started);}catch(ArgumentException){return false;}catch(InvalidOperationException){return false;}}
        private static bool Draining(string home)
        {
            string path=DrainPath(home);SafeFiles.RejectLinks(path);if(!File.Exists(path))return false;
            try{var value=Json.Read<ToolBrokerDrain>(SafeFiles.ReadText(path));return value!=null&&Alive(value.Pid,value.Started);}
            catch(IOException){return true;}catch(InvalidOperationException){return true;}catch(ArgumentException){return true;}
        }
        private static async Task<FileStream> Lease(string path,CancellationToken token,int milliseconds)
        {
            var watch=Stopwatch.StartNew();while(true){token.ThrowIfCancellationRequested();SafeFiles.RejectLinks(path);
                try{return new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
                catch(IOException error){if(!Sharing(error))throw;if(watch.ElapsedMilliseconds>=milliseconds)throw new HeadlessRpcException("tools-starting",null,false);}
                await Task.Delay(25,token).ConfigureAwait(false);
            }
        }
        private sealed class DrainLease:IDisposable
        {
            private FileStream lease;private readonly string path,id;
            internal DrainLease(FileStream lease,string path,string id){this.lease=lease;this.path=path;this.id=id;}
            public void Dispose(){var held=Interlocked.Exchange(ref lease,null);if(held==null)return;try{if(File.Exists(path)){var current=Json.Read<ToolBrokerDrain>(SafeFiles.ReadText(path));if(current!=null&&current.Id==id)File.Delete(path);}}finally{held.Dispose();}}
        }
        internal static IDisposable DrainForAccountRefresh(string home,CancellationToken token)
        {
            home=Path.GetFullPath(home);SafeFiles.RejectLinks(home);var admission=Lease(Admission(home),token,120000).GetAwaiter().GetResult();DrainLease result=null;
            try{using(var process=Process.GetCurrentProcess()){
                var signal=new ToolBrokerDrain{Id=Guid.NewGuid().ToString("N"),Pid=process.Id,Started=process.StartTime.ToUniversalTime().Ticks};
                SafeFiles.AtomicWrite(DrainPath(home),Encoding.UTF8.GetBytes(Json.Write(signal)));result=new DrainLease(admission,DrainPath(home),signal.Id);
            }
            var watch=Stopwatch.StartNew();while(true){token.ThrowIfCancellationRequested();
                try{using(HeadlessProcessWire.AcquireProfileLease(home,token,true)){}return result;}
                catch(HeadlessRpcException error){if(error.Code!="engine-busy")throw;if(watch.ElapsedMilliseconds>=120000)throw new HeadlessRpcException("tools-draining",null,false);}
                token.WaitHandle.WaitOne(25);
            }}catch{if(result!=null)result.Dispose();else admission.Dispose();throw;}
        }
        internal static IToolTunnelConnection Connect(RelayStore store,TunnelOwner owner)
        {return new Connection(store,owner);}
        private static TunnelOwner Owner(RelayStore store,string home,string account)
        {
            var accounts=new AccountService(Path.GetDirectoryName(store.Root));var found=accounts.Data.Instances.SingleOrDefault(i=>!i.Archived&&i.AccountKey==account&&Same(accounts.Instances.Home(i),home));
            if(found==null)throw new InvalidOperationException("Le profil du moteur d'outils a changé.");NamedInstances.VerifyAccount(accounts,found);
            return new TunnelOwner{Id=found.Id,Name=found.Name,Home=home,Account=account,Executable=accounts.Settings.CodexExecutable};
        }
        private static void CheckState(RelayStore store,TunnelOwner owner,ToolBrokerState state)
        {
            if(state==null||!Same(state.Root,store.Root)||!Same(state.Home,owner.Home)||state.Account!=owner.Account||!Same(state.NativeExecutable,owner.Executable)||!Same(state.Executable,RelayExecutable())||state.Version!=RelayWorker.Version||!System.Text.RegularExpressions.Regex.IsMatch(state.Pipe??"","^creezio-tools-[a-f0-9]{32}$")||!System.Text.RegularExpressions.Regex.IsMatch(state.Generation??"","^[a-f0-9]{32}$")||!Alive(state.Pid,state.Started))throw new HeadlessRpcException("tools-starting",null,false);
            using(var process=Process.GetProcessById(state.Pid))if(!Same(process.MainModule.FileName,state.Executable))throw new InvalidOperationException("Le propriétaire du moteur d'outils a changé.");
        }
        private static bool CanSpawn(RelayStore store)
        {
            if(RelayMcpBootstrap.ServerProcess||HeadlessSourceBroker.IsOwnedChild(store))return false;
            var desktops=new List<DesktopGoalProxyState>();
            foreach(string path in Directory.GetFiles(store.Root,"desktop-goal-proxy-*.dpapi",SearchOption.TopDirectoryOnly)){
                SafeFiles.RejectLinks(path);var state=store.ReadRecord<DesktopGoalProxyState>(Path.GetFileName(path));
                if(state!=null&&InstanceRules.ValidId(state.InstanceId)&&Path.GetFileName(path)==DesktopGoalProxy.RecordName(state.InstanceId))desktops.Add(state);
            }
            using(var process=Process.GetCurrentProcess())return CanSpawnCore(false,false,ManagedDesktopAncestor(desktops,Alive,state=>DesktopGoalProxy.Descends(process.Id,state.NativePid,state.NativeStartedTicks)));
        }
        internal static bool CanSpawnCore(bool mcp,bool ownedChild,bool managedNativeAncestor){return !mcp&&!ownedChild&&!managedNativeAncestor;}
        internal static bool ManagedDesktopAncestor(IEnumerable<DesktopGoalProxyState> states,Func<int,long,bool> alive,Func<DesktopGoalProxyState,bool> descends)
        {
            foreach(var state in states){
                if(state==null||state.SchemaVersion!=1||!state.Ready||!state.Running||!InstanceRules.ValidId(state.InstanceId)||String.IsNullOrWhiteSpace(state.LaunchId)||String.IsNullOrWhiteSpace(state.AccountKey)||String.IsNullOrWhiteSpace(state.Home)||!Path.IsPathRooted(state.Home)||state.NativePid<=0||state.NativeStartedTicks<=0||state.ProxyPid<=0||state.ProxyStartedTicks<=0||state.DesktopPid<=0||state.DesktopStartedTicks<=0||state.HostPid<=0||state.HostStartedTicks<=0)continue;
                if(alive(state.NativePid,state.NativeStartedTicks)&&alive(state.ProxyPid,state.ProxyStartedTicks)&&alive(state.DesktopPid,state.DesktopStartedTicks)&&alive(state.HostPid,state.HostStartedTicks)&&descends(state))return true;
            }return false;
        }
        internal static bool FreshRequester(ToolBrokerRequester value,DateTime now,Func<int,long,bool> alive)
        {
            DateTime created;return value!=null&&value.Pid>0&&value.Started>0&&DateTime.TryParse(value.CreatedUtc,out created)&&now-created.ToUniversalTime()<=TimeSpan.FromSeconds(30)&&created.ToUniversalTime()-now<=TimeSpan.FromSeconds(5)&&alive(value.Pid,value.Started);
        }
        internal static ToolBrokerStartRequest MergeStartRequest(ToolBrokerStartRequest previous,TunnelOwner owner,string relay,ToolBrokerRequester caller,DateTime now,Func<int,long,bool> alive)
        {
            var waiting=new List<ToolBrokerRequester>();
            if(previous!=null&&previous.State=="pending"&&Same(previous.Home,owner.Home)&&previous.Account==owner.Account&&Same(previous.NativeExecutable,owner.Executable)&&Same(previous.RelayExecutable,relay)&&previous.Version==RelayWorker.Version)waiting.AddRange((previous.Requesters??new ToolBrokerRequester[0]).Where(r=>FreshRequester(r,now,alive)));
            waiting.RemoveAll(r=>r.Pid==caller.Pid&&r.Started==caller.Started);waiting.Add(caller);
            return new ToolBrokerStartRequest{Home=owner.Home,Account=owner.Account,NativeExecutable=owner.Executable,RelayExecutable=relay,Version=RelayWorker.Version,State="pending",Requesters=waiting.ToArray()};
        }
        internal static void ValidateStartBinding(ToolBrokerStartRequest request,TunnelOwner owner,string relay)
        {if(!Same(request.Home,owner.Home)||request.Account!=owner.Account||!Same(owner.Executable,request.NativeExecutable)||!Same(request.RelayExecutable,relay)||request.Version!=RelayWorker.Version)throw new InvalidOperationException("Le profil ou la version demandée du moteur d'outils a changé.");}
        private static async Task QueueStart(RelayStore store,TunnelOwner owner,CancellationToken token)
        {
            using(await Lease(Path.Combine(store.Root,"tools-start-"+RelayIntegration.HomeKey(owner.Home)+".lock"),token,30000).ConfigureAwait(false)){
                var previous=store.ReadRecord<ToolBrokerStartRequest>(StartRecord(owner.Home));
                using(var process=Process.GetCurrentProcess()){
                    var caller=new ToolBrokerRequester{Pid=process.Id,Started=process.StartTime.ToUniversalTime().Ticks,CreatedUtc=DateTime.UtcNow.ToString("o")};
                    store.WriteRecord(StartRecord(owner.Home),MergeStartRequest(previous,owner,RelayExecutable(),caller,DateTime.UtcNow,Alive));
                }
            }
        }
        // Called only by the independent Switcher GUI or an outside relay worker.
        // An MCP/native-job child records demand but never starts a shared owner.
        internal static void PumpStarts(RelayStore store)
        {
            if(!CanSpawn(store))return;
            PumpStartsCore(store,DateTime.UtcNow,Alive,request=>{
                var owner=Owner(store,request.Home,request.Account);ValidateStartBinding(request,owner,RelayExecutable());
                Ensure(store,owner,CancellationToken.None).GetAwaiter().GetResult();
            });
        }
        internal static void PumpStartsCore(RelayStore store,DateTime now,Func<int,long,bool> alive,Action<ToolBrokerStartRequest> start)
        {
            foreach(string path in Directory.GetFiles(store.Root,"tools-start-*.dpapi",SearchOption.TopDirectoryOnly)){
                SafeFiles.RejectLinks(path);string name=Path.GetFileName(path);FileStream lease=null;
                try{lease=store.Lease(Path.GetFileNameWithoutExtension(name));}catch(IOException error){if(!Sharing(error))throw;continue;}
                using(lease){var request=store.ReadRecord<ToolBrokerStartRequest>(name);if(request.State!="pending")continue;
                    try{
                        if(String.IsNullOrWhiteSpace(request.Home)||!Path.IsPathRooted(request.Home)||name!=StartRecord(request.Home)||String.IsNullOrWhiteSpace(request.Account)||String.IsNullOrWhiteSpace(request.NativeExecutable)||!Path.IsPathRooted(request.NativeExecutable)||String.IsNullOrWhiteSpace(request.RelayExecutable)||!Path.IsPathRooted(request.RelayExecutable)||request.Version!=RelayWorker.Version)throw new InvalidOperationException("Demande de démarrage d'outils invalide.");
                        request.Requesters=(request.Requesters??new ToolBrokerRequester[0]).Where(r=>FreshRequester(r,now,alive)).ToArray();
                        if(request.Requesters.Length==0){request.State="expired";store.WriteRecord(name,request);continue;}
                        start(request);request.State="started";request.Error=null;
                    }catch(Exception error){request.State="rejected";request.Error=Program.SafeError(error);}
                    store.WriteRecord(name,request);
                }
            }
        }
        private static async Task<ToolBrokerState> Ensure(RelayStore store,TunnelOwner owner,CancellationToken token)
        {
            bool direct=CanSpawn(store);var waiting=Stopwatch.StartNew();long queued=-5000;
            while(true){using(await Lease(Admission(owner.Home),token,120000).ConfigureAwait(false)){
                if(Draining(owner.Home))throw new HeadlessRpcException("tools-draining",null,false);
                var state=store.ReadRecord<ToolBrokerState>(Record(owner.Home));
                if(state.Pid>0&&Alive(state.Pid,state.Started)){CheckState(store,owner,state);return state;}
                var actual=Owner(store,owner.Home,owner.Account);ToolTunnel.CheckOwner(owner,actual);if(!Same(actual.Executable,owner.Executable))throw new InvalidOperationException("L'exécutable natif du moteur d'outils a changé.");
                if(direct)return await Start(store,owner,token).ConfigureAwait(false);
            }
                // Release admission while an independent controller acquires it.
                if(waiting.ElapsedMilliseconds-queued>=5000){await QueueStart(store,owner,token).ConfigureAwait(false);queued=waiting.ElapsedMilliseconds;}
                if(waiting.ElapsedMilliseconds>=30000)throw new HeadlessRpcException("tools-starting",null,false);
                await Task.Delay(100,token).ConfigureAwait(false);
            }
        }
        private static async Task<ToolBrokerState> Start(RelayStore store,TunnelOwner owner,CancellationToken token)
        {
                var start=new ProcessStartInfo(RelayExecutable(),"--tools-broker "+RelayWorker.Quote(store.Root)+" "+RelayWorker.Quote(owner.Home)+" "+RelayWorker.Quote(owner.Account)){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory};
                foreach(string key in start.EnvironmentVariables.Keys.Cast<string>().ToArray())if(key.StartsWith("CODEX_",StringComparison.OrdinalIgnoreCase)||key.StartsWith("OPENAI_",StringComparison.OrdinalIgnoreCase)||key.StartsWith("CHATGPT_",StringComparison.OrdinalIgnoreCase))start.EnvironmentVariables.Remove(key);
                using(var child=Process.Start(start)){
                    long began=child.StartTime.ToUniversalTime().Ticks;var watch=Stopwatch.StartNew();
                    while(watch.ElapsedMilliseconds<15000){token.ThrowIfCancellationRequested();var state=store.ReadRecord<ToolBrokerState>(Record(owner.Home));
                        if(state.Pid==child.Id&&state.Started==began){CheckState(store,owner,state);return state;}
                        if(child.HasExited)throw new HeadlessRpcException("tools-starting",null,false);await Task.Delay(25,token).ConfigureAwait(false);
                    }
                    throw new HeadlessRpcException("tools-starting",null,false);
                }
        }
        private static async Task Exact(Stream stream,byte[] bytes,CancellationToken token)
        {int offset=0;while(offset<bytes.Length){int count=await stream.ReadAsync(bytes,offset,bytes.Length-offset,token).ConfigureAwait(false);if(count==0)throw new EndOfStreamException();offset+=count;}}
        private static async Task<object> Receive(Stream stream,int maximum,CancellationToken token)
        {var header=new byte[4];await Exact(stream,header,token).ConfigureAwait(false);int size=BitConverter.ToInt32(header,0);if(size<=0||size>maximum)throw new IOException("Trame du moteur d'outils invalide.");var bytes=new byte[size];await Exact(stream,bytes,token).ConfigureAwait(false);string json=new UTF8Encoding(false,true).GetString(bytes);return maximum==RequestLimit?ToolPayloadLimits.ReadRequest<object>(json):Json.Read<object>(json);}
        private static async Task Send(Stream stream,object value,int maximum,CancellationToken token)
        {byte[] bytes=Encoding.UTF8.GetBytes(maximum==RequestLimit?ToolPayloadLimits.WriteRequest(value):Json.Write(value));if(bytes.Length>maximum)throw new IOException("Trame du moteur d'outils trop volumineuse.");byte[] header=BitConverter.GetBytes(bytes.Length);await stream.WriteAsync(header,0,header.Length,token).ConfigureAwait(false);await stream.WriteAsync(bytes,0,bytes.Length,token).ConfigureAwait(false);await stream.FlushAsync(token).ConfigureAwait(false);}
        internal static Exception Failure(object response)
        {
            string code=Json.Str(Json.Get(response,"errorCode"));
            if(HeadlessRpcException.KnownCode(code)){
                // Missing send evidence remains conservative. The exception
                // validates every metadata field and never uses native text.
                object sent=Json.Get(response,"errorSent");
                return new HeadlessRpcException(code,Json.Str(Json.Get(response,"errorMethod")),!(sent is bool)||Object.Equals(sent,true),Json.Str(Json.Get(response,"errorDiagnostic")),Json.Str(Json.Get(response,"errorCategory")));
            }
            return new InvalidOperationException("Le moteur d'outils a refusé l'opération : "+Json.Str(Json.Get(response,"error")));
        }
        private static async Task<object> Exchange(RelayStore store,TunnelOwner owner,ToolBrokerState state,string session,string operation,object arguments,CancellationToken token)
        {
            CheckState(store,owner,state);using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(token))using(var pipe=new NamedPipeClientStream(".",state.Pipe,PipeDirection.InOut,PipeOptions.Asynchronous)){
                timeout.CancelAfter(TimeSpan.FromSeconds(65));using(timeout.Token.Register(()=>pipe.Dispose())){
                    await pipe.ConnectAsync(60000,timeout.Token).ConfigureAwait(false);uint pid;if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out pid)||pid!=(uint)state.Pid||Started((int)pid)!=state.Started)throw new InvalidOperationException("Le propriétaire du canal d'outils a changé.");
                    await Send(pipe,new{generation=state.Generation,session=session,operation=operation,arguments=arguments},RequestLimit,timeout.Token).ConfigureAwait(false);
                    var response=await Receive(pipe,ResponseLimit,timeout.Token).ConfigureAwait(false);CheckState(store,owner,state);
                    if(!Object.Equals(Json.Get(response,"ok"),true))throw Failure(response);
                    return Json.Get(response,"result");
                }
            }
        }
        private sealed class Connection:IToolTunnelConnection,IToolTunnelWaitRefreshConnection,IToolTunnelArchiveConnection
        {
            private readonly RelayStore store;private readonly TunnelOwner owner;private readonly SemaphoreSlim opening=new SemaphoreSlim(1,1);
            private ToolBrokerState state;private string session;private Timer heartbeat;private int disposed,pinging;
            internal Connection(RelayStore store,TunnelOwner owner){this.store=store;this.owner=new TunnelOwner{Id=owner.Id,Name=owner.Name,Home=owner.Home,Account=owner.Account,Executable=owner.Executable};}
            public object RefreshDiagnostics {get;private set;}
            private async Task Ready(CancellationToken token)
            {
                if(Volatile.Read(ref disposed)!=0)throw new ObjectDisposedException("Tools connection");if(session!=null)return;
                await opening.WaitAsync(token).ConfigureAwait(false);try{if(session!=null)return;if(Volatile.Read(ref disposed)!=0)throw new ObjectDisposedException("Tools connection");
                    state=await Ensure(store,owner,token).ConfigureAwait(false);session=Json.Str(await Exchange(store,owner,state,null,"open",new{},token).ConfigureAwait(false));
                    if(!System.Text.RegularExpressions.Regex.IsMatch(session,"^[a-f0-9]{32}$"))throw new IOException("Session du moteur d'outils absente.");
                    heartbeat=new Timer(o=>Ping(),null,5000,5000);
                }finally{opening.Release();}
            }
            private async void Ping(){if(Volatile.Read(ref disposed)!=0||Interlocked.Exchange(ref pinging,1)!=0)return;try{using(var stop=new CancellationTokenSource(5000))await Exchange(store,owner,state,session,"ping",new{},stop.Token).ConfigureAwait(false);}catch{}finally{Volatile.Write(ref pinging,0);}}
            private async Task<object> Call(string operation,object arguments,CancellationToken token){await Ready(token).ConfigureAwait(false);return await Exchange(store,owner,state,session,operation,arguments,token).ConfigureAwait(false);}
            public async Task<TunnelTool[]> Inventory(CancellationToken token){return Json.Read<TunnelTool[]>(Json.Write(await Call("inventory",new{},token).ConfigureAwait(false)));}
            public Task<object> Invoke(string server,string tool,object arguments,CancellationToken token){return Call("invoke",new{server=server,tool=tool,arguments=arguments},token);}
            public Task<TunnelTool[]> RefreshInventory(CancellationToken token){return RefreshInventory(token,0,()=>{});}
            public async Task<TunnelTool[]> RefreshInventory(CancellationToken token,int waitMs,Action verifyBinding)
            {
                verifyBinding();var result=await Call("refresh",new{waitMs=waitMs},token).ConfigureAwait(false);verifyBinding();RefreshDiagnostics=Json.Get(result,"diagnostics");return Json.Read<TunnelTool[]>(Json.Write(Json.Get(result,"tools")));
            }
            public async Task<object> InvokeArchive(string server,string tool,object arguments,Action validateBeforeSave,CancellationToken token)
            {
                if(server!="codex_apps"||(tool!="sites.save_site_version"&&tool!="sites.save_version_and_deploy_private"))throw new InvalidOperationException("Outil de transfert non pris en charge.");
                await Ready(token).ConfigureAwait(false);using(var upload=NativeFileUpload.Create(()=>HeadlessRpc.ReadProfile(owner.Home,owner.Account),owner.Account)){
                    var reference=await upload.Upload(Json.Str(Json.Get(arguments,"archive")),token).ConfigureAwait(false);var rewritten=new Dictionary<string,object>(Json.Obj(arguments));rewritten["archive"]=reference;validateBeforeSave();return await Invoke(server,tool,rewritten,token).ConfigureAwait(false);
                }
            }
            public void Dispose()
            {
                if(Interlocked.Exchange(ref disposed,1)!=0)return;var timer=Interlocked.Exchange(ref heartbeat,null);if(timer!=null)timer.Dispose();
                if(session!=null)try{using(var stop=new CancellationTokenSource(3000))Exchange(store,owner,state,session,"close",new{},stop.Token).GetAwaiter().GetResult();}catch{}
            }
        }
        private sealed class BorrowedRpc:IHeadlessRpc
        {
            private readonly IHeadlessRpc owner;internal BorrowedRpc(IHeadlessRpc owner){this.owner=owner;}
            public int ProcessId{get{return owner.ProcessId;}}public long ProcessStartedTicks{get{return owner.ProcessStartedTicks;}}
            public Func<string,object,CancellationToken,Task<object>> RequestHandler{get{return null;}set{if(value!=null)throw new InvalidOperationException("Le moteur d'outils n'accepte aucune approbation.");}}
            public event Action<string,object> Notification{add{}remove{}}public event Action<HeadlessInteractionException> InteractionRequired{add{}remove{}}
            public Task<object> Call(string method,object arguments,CancellationToken token){return owner.Call(method,arguments,token);}public void Dispose(){}
        }
        private sealed class ServerSession:IDisposable
        {
            internal ToolTunnelRpc Tools;internal int Pid,Active;internal long Started,Last;
            public void Dispose(){Tools.Dispose();}
        }
        internal sealed class Host:IDisposable
        {
            private readonly RelayStore store;private readonly TunnelOwner owner;private readonly ToolBrokerState state;private readonly IHeadlessRpc rpc;
            private readonly HeadlessProcesses tracking;
            private readonly Func<bool> pendingCalls;private readonly Action verifyBinding;private readonly Func<NamedPipeServerStream,int> verifyPeer;
            internal int IdleTimeoutMilliseconds=IdleMilliseconds;
            internal ToolBrokerState State{get{return state;}}
            private readonly ConcurrentDictionary<string,ServerSession> sessions=new ConcurrentDictionary<string,ServerSession>();
            private readonly ConcurrentDictionary<NamedPipeServerStream,byte> pipes=new ConcurrentDictionary<NamedPipeServerStream,byte>();
            private readonly CancellationTokenSource stop=new CancellationTokenSource();private readonly object admission=new object();private long last=DateTime.UtcNow.Ticks;private int active,disposed;
            internal Host(RelayStore store,TunnelOwner owner):this(store,owner,HeadlessRpc.CreateTools(owner.Executable,owner.Home,owner.Account,CancellationToken.None),null,null,null,null){}
            // Dependencies are internal so tests can exercise real Windows pipes
            // with a fictional native server. No test mode is exported by the CLI.
            internal Host(RelayStore store,TunnelOwner owner,IHeadlessRpc rpc,Func<bool> pendingCalls,Action verifyBinding,Func<NamedPipeServerStream,int> verifyPeer,ToolBrokerState pin)
            {
                this.store=store;this.owner=owner;this.rpc=rpc;this.pendingCalls=pendingCalls??(()=>((HeadlessRpc)rpc).HasPendingToolCalls);this.verifyBinding=verifyBinding;this.verifyPeer=verifyPeer;
                try{if(pin!=null)state=pin;else using(var process=Process.GetCurrentProcess())state=new ToolBrokerState{Root=store.Root,Home=owner.Home,Account=owner.Account,Executable=RelayExecutable(),NativeExecutable=owner.Executable,Version=RelayWorker.Version,Pipe="creezio-tools-"+Guid.NewGuid().ToString("N"),Generation=Guid.NewGuid().ToString("N"),Pid=process.Id,Started=process.StartTime.ToUniversalTime().Ticks};tracking=new HeadlessProcesses(store,rpc,owner.Home,owner.Account);}
                catch{rpc.Dispose();throw;}
            }
            private void Verify(){if(verifyBinding!=null){verifyBinding();return;}var current=Owner(store,owner.Home,owner.Account);ToolTunnel.CheckOwner(owner,current);if(!Same(owner.Executable,current.Executable))throw new InvalidOperationException("Le profil natif d'outils a changé.");HeadlessRpc.ReadProfile(owner.Home,owner.Account);}
            private NamedPipeServerStream Server()
            {
#if NETCOREAPP
                return new NamedPipeServerStream(state.Pipe,PipeDirection.InOut,NamedPipeServerStream.MaxAllowedServerInstances,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
#else
                var security=new PipeSecurity();security.SetAccessRuleProtection(true,false);using(var identity=WindowsIdentity.GetCurrent())security.AddAccessRule(new PipeAccessRule(identity.User,PipeAccessRights.FullControl,AccessControlType.Allow));
                return new NamedPipeServerStream(state.Pipe,PipeDirection.InOut,NamedPipeServerStream.MaxAllowedServerInstances,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,0,0,security);
#endif
            }
            private int Peer(NamedPipeServerStream pipe)
            {
                if(verifyPeer!=null)return verifyPeer(pipe);
                uint id;if(!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out id))throw new InvalidOperationException("Client du moteur d'outils non identifié.");
                using(var process=Process.GetProcessById((int)id)){
                    string path=process.MainModule.FileName,name=Path.GetFileName(path);SafeFiles.RejectLinks(path);
                    if(!new[]{"CreezioRelay.exe","CodexAccountSwitcher.exe"}.Contains(name,StringComparer.OrdinalIgnoreCase)||!Same(Path.GetDirectoryName(path),Path.GetDirectoryName(state.Executable))||RelayMcpBootstrap.CompareVersion(FileVersionInfo.GetVersionInfo(path).ProductVersion,RelayWorker.Version)!=0)throw new InvalidOperationException("Client du moteur d'outils non autorisé.");
                }return (int)id;
            }
            internal async Task Run()
            {
                Verify();store.WriteRecord(Record(owner.Home),state);var monitor=Task.Run((Func<Task>)Monitor);
                try{while(!stop.IsCancellationRequested){NamedPipeServerStream pipe=null;bool handed=false,delay=false;try{
                    pipe=Server();pipes.TryAdd(pipe,0);await pipe.WaitForConnectionAsync(stop.Token).ConfigureAwait(false);handed=true;StartHandler(pipe);
                }catch(IOException){delay=!stop.IsCancellationRequested;}
                finally{if(!handed&&pipe!=null){byte ignored;pipes.TryRemove(pipe,out ignored);pipe.Dispose();}}
                if(delay)await Task.Delay(50,stop.Token).ConfigureAwait(false);}}
                catch(OperationCanceledException){}catch(ObjectDisposedException){}finally{stop.Cancel();}
                await monitor.ConfigureAwait(false);
            }
            private void StartHandler(NamedPipeServerStream pipe){Task.Run(()=>Handle(pipe));}
            private async Task Monitor()
            {
                try{while(!stop.IsCancellationRequested){await Task.Delay(500,stop.Token).ConfigureAwait(false);long now=DateTime.UtcNow.Ticks;
                    lock(admission){foreach(var pair in sessions.ToArray()){var value=pair.Value;if(Volatile.Read(ref value.Active)==0&&(now-Interlocked.Read(ref value.Last)>TimeSpan.FromSeconds(20).Ticks||!Alive(value.Pid,value.Started))){ServerSession removed;if(sessions.TryRemove(pair.Key,out removed))removed.Dispose();}}}
                    lock(admission){if(active==0&&sessions.IsEmpty&&!pendingCalls()&&(Draining(owner.Home)||now-Interlocked.Read(ref last)>TimeSpan.FromMilliseconds(IdleTimeoutMilliseconds).Ticks)){stop.Cancel();foreach(var pipe in pipes.Keys)try{pipe.Dispose();}catch(IOException){}return;}}
                }}catch(OperationCanceledException){}
            }
            private async Task Handle(NamedPipeServerStream pipe)
            {
                lock(admission){if(stop.IsCancellationRequested){byte ignored;pipes.TryRemove(pipe,out ignored);pipe.Dispose();return;}active++;}
                ServerSession selected=null;bool sessionEntered=false,errorSent=false;string failure=null,errorCode=null,errorMethod=null,errorDiagnostic=null,errorCategory=null;try{try{using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop.Token)){
                    timeout.CancelAfter(TimeSpan.FromSeconds(65));using(timeout.Token.Register(()=>pipe.Dispose())){
                        int peer=Peer(pipe);var input=await Receive(pipe,RequestLimit,timeout.Token).ConfigureAwait(false);Verify();
                        if(Json.Obj(input).Count!=4||Json.Obj(input).Keys.Except(new[]{"generation","session","operation","arguments"},StringComparer.Ordinal).Any()||Json.Str(Json.Get(input,"generation"))!=state.Generation)throw new InvalidOperationException("Association du moteur d'outils invalide.");
                        string operation=Json.Str(Json.Get(input,"operation")),id=Json.Str(Json.Get(input,"session"));object args=Json.Get(input,"arguments"),result;
                        if(operation=="open"){
                            if(Draining(owner.Home))throw new HeadlessRpcException("tools-draining",null,false);if(sessions.Count>=256)throw new InvalidOperationException("Trop de connexions d'outils actives.");
                            id=Guid.NewGuid().ToString("N");selected=new ServerSession{Tools=new ToolTunnelRpc(new BorrowedRpc(rpc),owner.Home,owner.Account),Pid=peer,Started=Started(peer),Last=DateTime.UtcNow.Ticks};sessions[id]=selected;result=id;
                        }else{
                            lock(admission){
                                if(!sessions.TryGetValue(id,out selected)||selected.Pid!=peer||selected.Started!=Started(peer))throw new InvalidOperationException("Session d'outils absente ou appartenant à un autre processus.");
                                Interlocked.Increment(ref selected.Active);sessionEntered=true;Interlocked.Exchange(ref selected.Last,DateTime.UtcNow.Ticks);
                            }
                            if(operation=="close"){ServerSession removed;if(sessions.TryRemove(id,out removed))removed.Dispose();result=new{closed=true};}
                            else if(operation=="ping")result=new{alive=true};
                            else if(operation=="inventory")result=await selected.Tools.Inventory(timeout.Token).ConfigureAwait(false);
                            else if(operation=="refresh"){
                                int wait=(int)(Json.Number(Json.Get(args,"waitMs"))??0);if(wait<0||wait>60000)throw new InvalidOperationException("Durée d'actualisation invalide.");
                                var tools=await selected.Tools.RefreshInventory(timeout.Token,wait,Verify).ConfigureAwait(false);result=new{tools=tools,diagnostics=selected.Tools.RefreshDiagnostics};
                            }else if(operation=="invoke"){
                                string server=Json.Str(Json.Get(args,"server")),tool=Json.Str(Json.Get(args,"tool"));if(!ToolTunnel.AllowedServer(server))throw new InvalidOperationException("Serveur d'outils non exportable.");
                                result=await selected.Tools.Invoke(server,tool,Json.Get(args,"arguments"),timeout.Token).ConfigureAwait(false);
                            }else throw new InvalidOperationException("Opération d'outils non prise en charge.");
                        }
                        Verify();await Send(pipe,new{ok=true,result=result},ResponseLimit,timeout.Token).ConfigureAwait(false);
                    }
                }}catch(Exception error){
                    var native=error as HeadlessRpcException;if(native==null&&error is TunnelInteractionException)native=new HeadlessRpcException("interaction-required",null,true,null,"approval");
                    failure=native==null?Program.SafeError(error):native.Message;
                    if(native!=null){errorCode=native.Code;errorSent=native.RequestMayHaveBeenSent;errorMethod=native.Method;errorDiagnostic=native.Diagnostic;errorCategory=native.Category;}
                }
                if(failure!=null)try{using(var bounded=new CancellationTokenSource(2000))await Send(pipe,new{ok=false,error=failure,errorCode=errorCode,errorSent=errorSent,errorMethod=errorMethod,errorDiagnostic=errorDiagnostic,errorCategory=errorCategory},ResponseLimit,bounded.Token).ConfigureAwait(false);}catch{}}
                finally{if(selected!=null){Interlocked.Exchange(ref selected.Last,DateTime.UtcNow.Ticks);if(sessionEntered)Interlocked.Decrement(ref selected.Active);}Interlocked.Exchange(ref last,DateTime.UtcNow.Ticks);lock(admission)active--;byte ignored;pipes.TryRemove(pipe,out ignored);pipe.Dispose();}
            }
            public void Dispose(){if(Interlocked.Exchange(ref disposed,1)!=0)return;stop.Cancel();foreach(var pipe in pipes.Keys)try{pipe.Dispose();}catch(IOException){}foreach(var session in sessions.Values)session.Dispose();try{rpc.Dispose();}finally{if(tracking!=null)tracking.Dispose();}}
        }
        internal static int Run(string root,string home,string account)
        {
            try{var store=new RelayStore(root);if(!CanSpawn(store))return 1;home=Path.GetFullPath(home);SafeFiles.RejectLinks(home);if(Draining(home))return 0;var owner=Owner(store,home,account);using(var host=new Host(store,owner))host.Run().GetAwaiter().GetResult();return 0;}catch{return 1;}
        }
    }
}
