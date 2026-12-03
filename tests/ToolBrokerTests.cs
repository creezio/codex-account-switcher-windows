using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Creezio.Switcher;
using Microsoft.Win32.SafeHandles;

// Real Windows IPC and independent client processes; all native responses and
// account bindings below are fictional. No user account or Codex process is used.
internal static class ToolBrokerTests
{
    [DllImport("kernel32.dll",SetLastError=true)]private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out uint id);
    private static void Assert(bool value,string reason){if(!value)throw new Exception(reason);}
    private static string Folder(string root,string label){string path=Path.Combine(root,"broker-"+label+"-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(path);return path;}
    private static void WaitForSignal(char expected)
    {
        // Framework may write a UTF-8 preamble when it opens redirected stdin.
        using(var reader=new StreamReader(Console.OpenStandardInput(),Encoding.UTF8,true))
            Assert(reader.Read()==expected,"Broker client did not receive the expected fixture signal");
    }
    private static async Task Exact(Stream stream,byte[] bytes,CancellationToken token){int offset=0;while(offset<bytes.Length){int count=await stream.ReadAsync(bytes,offset,bytes.Length-offset,token).ConfigureAwait(false);if(count==0)throw new EndOfStreamException();offset+=count;}}
    private static async Task<object> Request(ToolBrokerState state,string session,string operation,object arguments,string generation=null)
    {
        using(var pipe=new NamedPipeClientStream(".",state.Pipe,PipeDirection.InOut,PipeOptions.Asynchronous))using(var stop=new CancellationTokenSource(20000))using(stop.Token.Register(()=>pipe.Dispose())){
            await pipe.ConnectAsync(5000,stop.Token).ConfigureAwait(false);byte[] body=Encoding.UTF8.GetBytes(Json.Write(new{generation=generation??state.Generation,session=session,operation=operation,arguments=arguments})),header=BitConverter.GetBytes(body.Length);
            await pipe.WriteAsync(header,0,header.Length,stop.Token).ConfigureAwait(false);await pipe.WriteAsync(body,0,body.Length,stop.Token).ConfigureAwait(false);await pipe.FlushAsync(stop.Token).ConfigureAwait(false);
            await Exact(pipe,header,stop.Token).ConfigureAwait(false);int length=BitConverter.ToInt32(header,0);Assert(length>0&&length<4000000,"Invalid broker response frame");body=new byte[length];await Exact(pipe,body,stop.Token).ConfigureAwait(false);
            var result=Json.Read<object>(Encoding.UTF8.GetString(body));if(!Object.Equals(Json.Get(result,"ok"),true))throw new InvalidOperationException(Json.Str(Json.Get(result,"error")));return Json.Get(result,"result");
        }
    }
    internal static int Child(string[] args)
    {
        try{var state=Json.Read<ToolBrokerState>(File.ReadAllText(args[1]));string mode=args[2];
            if(mode=="invalid-generation"){bool refused=false;try{Request(state,null,"open",new{},"00000000000000000000000000000000").GetAwaiter().GetResult();}catch(InvalidOperationException){refused=true;}return refused?0:31;}
            if(mode=="steal"){bool refused=false;try{Request(state,args[3],"inventory",new{}).GetAwaiter().GetResult();}catch(InvalidOperationException){refused=true;}return refused?0:32;}
            if(mode=="retain"){string held=Json.Str(Request(state,null,"open",new{}).GetAwaiter().GetResult());Console.WriteLine(held);Console.Out.Flush();WaitForSignal('R');Request(state,held,"close",new{}).GetAwaiter().GetResult();return 0;}
            if(mode=="gated"){Console.WriteLine("ready");Console.Out.Flush();WaitForSignal('S');}
            int count=Int32.Parse(args[3]);var tasks=Enumerable.Range(0,count).Select(async ordinal=>{
                string session=Json.Str(await Request(state,null,"open",new{}).ConfigureAwait(false));Exception failure=null;try{
                    var tools=await Request(state,session,"inventory",new{}).ConfigureAwait(false);Assert(RelayEngine.Rows(tools).Count()==1,"Broker inventory lost its one allowed tool");
                    var result=await Request(state,session,"invoke",new{server="fixture",tool="fixture.read",arguments=new{ordinal=ordinal}}).ConfigureAwait(false);Assert(Convert.ToInt32(Json.Get(result,"ordinal"))==ordinal,"Broker cross-correlated native responses");
                }catch(Exception error){failure=error;}await Request(state,session,"close",new{}).ConfigureAwait(false);if(failure!=null)throw failure;
            }).ToArray();Task.WhenAll(tasks).GetAwaiter().GetResult();return 0;
        }catch(Exception error){Console.Error.WriteLine(error.ToString());return 33;}
    }
    private sealed class Client:IDisposable
    {
        internal readonly Process Process;
        internal Client(string descriptor,string mode,string value="1")
        {
            string assembly=System.Reflection.Assembly.GetExecutingAssembly().Location,arguments="--tool-broker-fixture "+DesktopGoalProxy.QuoteArgument(descriptor)+" "+DesktopGoalProxy.QuoteArgument(mode)+" "+DesktopGoalProxy.QuoteArgument(value);
#if NETCOREAPP
            string executable=Environment.ProcessPath;
            if(String.Equals(Path.GetFileName(executable),"dotnet.exe",StringComparison.OrdinalIgnoreCase))
                arguments=DesktopGoalProxy.QuoteArgument(assembly)+" "+arguments;
            var start=new ProcessStartInfo(executable,arguments);
#else
            var start=new ProcessStartInfo(assembly,arguments);
#endif
            start.UseShellExecute=false;start.CreateNoWindow=true;start.WindowStyle=ProcessWindowStyle.Hidden;start.RedirectStandardInput=true;start.RedirectStandardOutput=true;start.RedirectStandardError=true;Process=System.Diagnostics.Process.Start(start);
        }
        internal void Signal(byte signal)
        {
            var input=Process.StandardInput.BaseStream;input.WriteByte(signal);input.Flush();
        }
        internal void Completed(){Assert(Process.WaitForExit(25000),"Broker client did not finish");string error=Process.StandardError.ReadToEnd();Assert(Process.ExitCode==0,"Broker client failed: "+error);}
        public void Dispose(){try{Process.StandardInput.Close();if(!Process.WaitForExit(1000)){Process.Kill();Process.WaitForExit(3000);}}finally{Process.Dispose();}}
    }
    private sealed class Native:IHeadlessRpc
    {
        private readonly IDisposable lease;private readonly int expected;private int sequence,active;
        internal int Calls,Maximum,Contexts;internal bool Disposed,Manual;
        internal readonly TaskCompletionSource<object> Release=new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly ManualResetEventSlim Entered=new ManualResetEventSlim();
        private readonly ConcurrentDictionary<string,bool> contexts=new ConcurrentDictionary<string,bool>();
        internal Native(string home,int expected){this.expected=expected;lease=HeadlessProcessWire.AcquireProfileLease(home,CancellationToken.None,true);}
        public int ProcessId{get{return 0;}}public long ProcessStartedTicks{get{return 0;}}
        public Func<string,object,CancellationToken,Task<object>> RequestHandler{get;set;}
        public event Action<string,object> Notification{add{}remove{}}public event Action<HeadlessInteractionException> InteractionRequired{add{}remove{}}
        public async Task<object> Call(string method,object arguments,CancellationToken token)
        {
            arguments=Json.Read<object>(Json.Write(arguments));
            if(method=="thread/start"){Assert(Object.Equals(Json.Get(arguments,"ephemeral"),true),"Broker created a persistent conversation");string id="fixture-"+Interlocked.Increment(ref sequence);contexts[id]=true;Interlocked.Increment(ref Contexts);return Json.Read<object>(Json.Write(new{thread=new{id=id}}));}
            Assert(contexts.ContainsKey(Json.Str(Json.Get(arguments,"threadId"))),"Broker used another logical caller's context");
            if(method=="app/installed")return new{apps=new object[0]};
            if(method=="mcpServerStatus/list")return Json.Read<object>("{\"data\":[{\"name\":\"fixture\",\"tools\":{\"read\":{\"name\":\"fixture.read\",\"inputSchema\":{},\"annotations\":{\"readOnlyHint\":true}}}}],\"nextCursor\":null}");
            Assert(method=="mcpServer/tool/call"&&Json.Str(Json.Get(arguments,"tool"))=="fixture.read","Broker dispatched an unexpected native method");
            int now=Interlocked.Increment(ref active);int prior;do{prior=Maximum;if(now<=prior)break;}while(Interlocked.CompareExchange(ref Maximum,now,prior)!=prior);
            int calls=Interlocked.Increment(ref Calls);Entered.Set();if(calls==expected&&!Manual)Release.TrySetResult(new{});
            try{using(var bounded=CancellationTokenSource.CreateLinkedTokenSource(token)){bounded.CancelAfter(15000);using(bounded.Token.Register(()=>Release.TrySetCanceled()))await Release.Task.ConfigureAwait(false);}await Task.Delay(30,token).ConfigureAwait(false);return new{ordinal=Json.Get(Json.Get(arguments,"arguments"),"ordinal")};}
            finally{Interlocked.Decrement(ref active);}
        }
        public void Dispose(){Disposed=true;lease.Dispose();}
    }
    private sealed class Fixture:IDisposable
    {
        internal readonly string Home,Descriptor;internal readonly Native Native;private readonly ToolTunnelBroker.Host host;private readonly Task running;
        internal Fixture(string root,int expected,bool manual=false)
        {
            Home=Path.Combine(root,"profile");Directory.CreateDirectory(Home);var store=new RelayStore(Path.Combine(root,"relay"));Native=new Native(Home,expected){Manual=manual};
            ToolBrokerState state;using(var process=Process.GetCurrentProcess())state=new ToolBrokerState{Root=store.Root,Home=Home,Account="fixture-account",Executable=process.MainModule.FileName,NativeExecutable="fictional-native",Version=RelayWorker.Version,Pid=process.Id,Started=process.StartTime.ToUniversalTime().Ticks,Pipe="creezio-tools-"+Guid.NewGuid().ToString("N"),Generation=Guid.NewGuid().ToString("N")};
            host=new ToolTunnelBroker.Host(store,new TunnelOwner{Id="fixture-owner",Home=Home,Account="fixture-account",Executable="fictional-native"},Native,()=>false,()=>{},pipe=>{uint pid;Assert(GetNamedPipeClientProcessId(pipe.SafePipeHandle,out pid),"Cannot bind fixture peer process");using(var process=Process.GetProcessById((int)pid))Assert(String.Equals(process.MainModule.FileName,state.Executable,StringComparison.OrdinalIgnoreCase),"Untrusted fixture peer");return (int)pid;},state){IdleTimeoutMilliseconds=10000};
            running=Task.Run(async()=>{try{await host.Run().ConfigureAwait(false);}finally{host.Dispose();}});Descriptor=Path.Combine(root,"fictional-broker.json");File.WriteAllText(Descriptor,Json.Write(state));
        }
        internal void Stopped(){Assert(running.Wait(8000)&&Native.Disposed,"Broker did not drain and close its own native helper");}
        public void Dispose(){Native.Release.TrySetResult(new{});host.Dispose();try{running.Wait(5000);}catch{}Native.Entered.Dispose();}
    }
    internal static void RunAll(Action<string,Action> check,string root)
    {
        check("the tools broker exposes native refresh without opening a session",()=>{
            var owner=new TunnelOwner{Id="fixture-owner",Name="Fixture",Home=root,Account="fixture-account",Executable="fictional-native"};
            using(var connection=ToolTunnelBroker.Connect(null,owner)){
                Assert(connection is IToolTunnelRefreshConnection,"The broker cannot pass the native refresh capability check");
                Assert(connection is IToolTunnelWaitRefreshConnection,"The broker cannot provide bounded refresh diagnostics");
            }
        });
        check("tools broker cold startup is delegated outside native jobs and coalesced per owner",()=>{
            Assert(ToolTunnelBroker.CanSpawnCore(false,false,false)&&!ToolTunnelBroker.CanSpawnCore(true,false,false)&&!ToolTunnelBroker.CanSpawnCore(false,true,false)&&!ToolTunnelBroker.CanSpawnCore(false,false,true),"A native or MCP child could create a shared broker owner");
            string directory=Folder(root,"startup");var store=new RelayStore(Path.Combine(directory,"relay"));DateTime now=DateTime.UtcNow;
            var owner=new TunnelOwner{Id="fictional-owner",Home=Path.Combine(directory,"profile"),Account="fixture-account",Executable=Path.Combine(directory,"native.exe")};Directory.CreateDirectory(owner.Home);string relay=Path.Combine(directory,"CreezioRelay.exe");
            var first=new ToolBrokerRequester{Pid=101,Started=1001,CreatedUtc=now.ToString("o")};var second=new ToolBrokerRequester{Pid=102,Started=1002,CreatedUtc=now.ToString("o")};Func<int,long,bool> alive=(pid,started)=>true;
            var request=ToolTunnelBroker.MergeStartRequest(null,owner,relay,first,now,alive);request=ToolTunnelBroker.MergeStartRequest(request,owner,relay,second,now,alive);
            Assert(request.Requesters.Length==2,"Independent startup waiters overwrote each other");string record="tools-start-"+RelayIntegration.HomeKey(owner.Home)+".dpapi";store.WriteRecord(record,request);int starts=0;
            Action<ToolBrokerStartRequest> start=value=>{ToolTunnelBroker.ValidateStartBinding(value,owner,relay);starts++;};
            ToolTunnelBroker.PumpStartsCore(store,now,alive,start);ToolTunnelBroker.PumpStartsCore(store,now,alive,start);
            Assert(starts==1&&store.ReadRecord<ToolBrokerStartRequest>(record).State=="started","Coalesced startup started duplicate brokers");
        });
        check("tools broker permits an external GUI in a generic Windows job but rejects managed desktop native descendants",()=>{
            // Generic Windows job membership is deliberately not an admission
            // input: Explorer and the standalone GUI can legitimately have it.
            Assert(ToolTunnelBroker.CanSpawnCore(false,false,false),"External GUI was refused without a managed native ancestor");
            var state=new DesktopGoalProxyState{SchemaVersion=1,InstanceId=Guid.NewGuid().ToString("N"),LaunchId=Guid.NewGuid().ToString("N"),AccountKey="fixture-account",Home=Path.GetFullPath(root),Running=true,Ready=true,NativePid=10,NativeStartedTicks=100,ProxyPid=11,ProxyStartedTicks=101,DesktopPid=12,DesktopStartedTicks=102,HostPid=13,HostStartedTicks=103};
            bool managed=ToolTunnelBroker.ManagedDesktopAncestor(new[]{state},(pid,started)=>true,value=>true);
            Assert(managed&&!ToolTunnelBroker.CanSpawnCore(false,false,managed),"A managed desktop native descendant could start a shared broker");
            Assert(!ToolTunnelBroker.ManagedDesktopAncestor(new[]{state},(pid,started)=>true,value=>false)&&!ToolTunnelBroker.ManagedDesktopAncestor(new[]{state},(pid,started)=>pid!=10,value=>true),"Unrelated process or stale native PID was treated as a managed ancestor");
            state.Ready=false;Assert(!ToolTunnelBroker.ManagedDesktopAncestor(new[]{state},(pid,started)=>true,value=>true),"Unverified desktop launch was treated as a managed ancestor");
        });
        check("tools broker startup rejects expired dead and changed profile or binary requests",()=>{
            string directory=Folder(root,"startup-binding");var store=new RelayStore(Path.Combine(directory,"relay"));DateTime now=DateTime.UtcNow;int starts=0;
            var owner=new TunnelOwner{Id="fictional-owner",Home=Path.Combine(directory,"profile"),Account="fixture-account",Executable=Path.Combine(directory,"native.exe")};Directory.CreateDirectory(owner.Home);string relay=Path.Combine(directory,"CreezioRelay.exe"),record="tools-start-"+RelayIntegration.HomeKey(owner.Home)+".dpapi";
            foreach(string mode in new[]{"expired","future","dead","account","native","relay","version"}){
                var requester=new ToolBrokerRequester{Pid=101,Started=1001,CreatedUtc=(mode=="expired"?now.AddSeconds(-31):mode=="future"?now.AddSeconds(6):now).ToString("o")};var request=ToolTunnelBroker.MergeStartRequest(null,owner,relay,requester,now,(pid,started)=>true);
                if(mode=="account")request.Account="changed";if(mode=="native")request.NativeExecutable=Path.Combine(directory,"other-native.exe");if(mode=="relay")request.RelayExecutable=Path.Combine(directory,"other-relay.exe");if(mode=="version")request.Version="0.1.0";
                store.WriteRecord(record,request);ToolTunnelBroker.PumpStartsCore(store,now,(pid,started)=>mode!="dead",value=>{ToolTunnelBroker.ValidateStartBinding(value,owner,relay);starts++;});
                string state=store.ReadRecord<ToolBrokerStartRequest>(record).State;Assert(state=="expired"||state=="rejected","Invalid startup request was admitted: "+mode);
            }Assert(starts==0,"Invalid startup request created a broker");
        });
        check("tools broker remains available after an earlier requester native job closes",()=>{
            using(var fixture=new Fixture(Folder(root,"requester-job"),1)){
                using(var first=new Client(fixture.Descriptor,"gated")){
                    var ready=first.Process.StandardOutput.ReadLineAsync();Assert(ready.Wait(5000)&&ready.Result=="ready","Fixture requester did not reach its job gate");
                    using(var job=new ProcessJob(first.Process)){first.Signal((byte)'S');first.Completed();}
                }
                Assert(!fixture.Native.Disposed,"Closing a requester job stopped the independent broker");using(var second=new Client(fixture.Descriptor,"parallel"))second.Completed();
                Assert(fixture.Native.Calls==2&&!fixture.Native.Disposed,"Another caller lost its broker when an earlier caller ended");
            }
        });
        check("tools broker admits forty correlated native calls from independent client processes",()=>{
            using(var fixture=new Fixture(Folder(root,"parallel"),40))using(var first=new Client(fixture.Descriptor,"parallel","20"))using(var second=new Client(fixture.Descriptor,"parallel","20")){
                first.Completed();second.Completed();Assert(fixture.Native.Calls==40&&fixture.Native.Contexts==40&&fixture.Native.Maximum==40&&!fixture.Native.Disposed,"Broker serialized, duplicated, lost or prematurely closed native work");
            }
        });
        check("tools broker rejects another generation and a session borrowed by another process",()=>{
            using(var fixture=new Fixture(Folder(root,"binding"),1)){
                using(var invalid=new Client(fixture.Descriptor,"invalid-generation"))invalid.Completed();
                using(var owner=new Client(fixture.Descriptor,"retain")){
                    var line=owner.Process.StandardOutput.ReadLineAsync();Assert(line.Wait(5000)&&!String.IsNullOrEmpty(line.Result),"Fixture owner could not open a session");
                    using(var thief=new Client(fixture.Descriptor,"steal",line.Result))thief.Completed();owner.Signal((byte)'R');owner.Completed();
                }
                Assert(fixture.Native.Calls==0&&fixture.Native.Contexts==0,"Rejected caller reached native work");
            }
        });
        check("tools broker drains active work before account refresh and holds admission until refresh ends",()=>{
            using(var fixture=new Fixture(Folder(root,"drain"),1,true))using(var client=new Client(fixture.Descriptor,"parallel")){
                Assert(fixture.Native.Entered.Wait(8000),"Fixture native request did not start");var draining=Task.Run(()=>ToolTunnelBroker.DrainForAccountRefresh(fixture.Home,CancellationToken.None));
                Assert(!draining.Wait(150)&&!fixture.Native.Disposed,"Account refresh interrupted active native work");fixture.Native.Release.TrySetResult(new{});client.Completed();
                Assert(draining.Wait(8000),"Account refresh did not acquire drained tools admission");using(draining.Result){fixture.Stopped();bool held=false;try{using(new FileStream(Path.Combine(fixture.Home,".creezio-headless-tools-admission.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){} }catch(IOException){held=true;}Assert(held,"New tools could race account refresh after draining");}
                Assert(!File.Exists(Path.Combine(fixture.Home,".creezio-headless-tools-drain.json")),"Refresh left its draining marker behind");
            }
        });
    }
}
