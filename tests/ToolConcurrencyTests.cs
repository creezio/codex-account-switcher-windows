using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Creezio.Switcher;

internal static class ToolConcurrencyTests
{
    private const string GrantId="0123456789abcdef0123456789abcdef";
    private static void Assert(bool condition,string message){if(!condition)throw new Exception(message);}
    private static Exception Reject(Action action){try{action();}catch(Exception error){return error;}throw new Exception("Expected rejection");}
    private static string Folder(string root,string suffix){string path=Path.Combine(root,"tool-concurrency-"+suffix+"-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(path);return path;}

    // Replies to native tool calls are deliberately held. The test must observe
    // every request at the wire before it releases even the first response.
    private sealed class Wire:IHeadlessWire
    {
        private readonly object sync=new object();
        private readonly List<object> sent=new List<object>();
        internal bool Disposed;
        public event Action<string> Message;
        public event Action Closed;
        public void Send(string frame)
        {
            var request=Json.Read<object>(frame);string method=Json.Str(Json.Get(request,"method"));
            lock(sync){Assert(!Disposed,"Disposed fixture received a request");sent.Add(request);Monitor.PulseAll(sync);}
            if(method=="initialized")return;
            if(method=="mcpServer/tool/call")return;
            Reply(Json.Get(request,"id"),method=="account/read"?(object)new{account=new{type="chatgpt",email="concurrent@example.test",id="concurrent-account"}}:new{ok=true});
        }
        private void Reply(object id,object result){var handler=Message;if(handler!=null)handler(Json.Write(new{id=id,result=result}));}
        internal object[] Requests(string method){lock(sync)return sent.Where(r=>Json.Str(Json.Get(r,"method"))==method).ToArray();}
        internal bool WaitFor(int count)
        {
            var watch=Stopwatch.StartNew();lock(sync){while(sent.Count(r=>Json.Str(Json.Get(r,"method"))=="mcpServer/tool/call")<count){int remaining=5000-(int)watch.ElapsedMilliseconds;if(remaining<=0)return false;Monitor.Wait(sync,remaining);}return true;}
        }
        internal void Complete(object request)
        {Reply(Json.Get(request,"id"),new{ordinal=Json.Get(Json.Get(request,"params"),"ordinal")});}
        public void Dispose(){lock(sync){Disposed=true;Monitor.PulseAll(sync);}var handler=Closed;if(handler!=null)handler();}
    }
    private static HeadlessRpc Rpc(Wire wire)
    {
        var identity=new AuthIdentity{Key="concurrent-key",AccountId="concurrent-account",UserId="concurrent-user",Email="concurrent@example.test",AccessToken="fictional-never-sent"};
        return new HeadlessRpc(wire,()=>identity,identity.Key){ConcurrentToolCalls=true};
    }
    private sealed class Lease:IDisposable
    {internal Action Release;public void Dispose(){if(Release!=null)Release();}}
    private sealed class RefreshRpc:IHeadlessRpc
    {
        internal Action Renew;internal bool Disposed;internal int Calls;
        public Func<string,object,CancellationToken,Task<object>> RequestHandler{get;set;}
        public int ProcessId{get{return 0;}}
        public long ProcessStartedTicks{get{return 0;}}
        public event Action<string,object> Notification{add{}remove{}}
        public event Action<HeadlessInteractionException> InteractionRequired{add{}remove{}}
        public Task<object> Call(string method,object arguments,CancellationToken token)
        {token.ThrowIfCancellationRequested();Calls++;Assert(method=="account/read"&&Object.Equals(Json.Get(Json.Read<object>(Json.Write(arguments)),"refreshToken"),true),"Unexpected refresh operation");Renew();return Task.FromResult<object>(new{});}
        public void Dispose(){Disposed=true;}
    }
    private static AuthIdentity RefreshIdentity(int expires,string revision)
    {
        string claims=Json.Write(new Dictionary<string,object>{{"exp",DateTimeOffset.UtcNow.ToUnixTimeSeconds()+expires},{"revision",revision},{"https://api.openai.com/auth",new{chatgpt_account_id="refresh-account",chatgpt_user_id="refresh-user"}}});
        string encoded=Convert.ToBase64String(Encoding.UTF8.GetBytes(claims)).TrimEnd('=').Replace('+','-').Replace('/','_');
        return new AuthIdentity{Key="refresh-key",AccountId="refresh-account",UserId="refresh-user",Email="refresh@example.test",AccessToken="e30."+encoded+".fictional"};
    }
    private sealed class ContextRpc:IHeadlessRpc
    {
        internal readonly TaskCompletionSource<object> Started=new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Starts,Inventories;
        public Func<string,object,CancellationToken,Task<object>> RequestHandler{get;set;}
        public int ProcessId{get{return 0;}}
        public long ProcessStartedTicks{get{return 0;}}
        public event Action<string,object> Notification{add{}remove{}}
        public event Action<HeadlessInteractionException> InteractionRequired{add{}remove{}}
        public Task<object> Call(string method,object arguments,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(method=="thread/start"){Interlocked.Increment(ref Starts);Assert(Object.Equals(Json.Get(Json.Read<object>(Json.Write(arguments)),"ephemeral"),true),"Shared context was not ephemeral");return Started.Task;}
            if(method=="app/installed")return Task.FromResult(Json.Read<object>("{\"apps\":[]}"));
            if(method=="mcpServerStatus/list"){Interlocked.Increment(ref Inventories);return Task.FromResult(Json.Read<object>("{\"data\":[],\"nextCursor\":null}"));}
            throw new InvalidOperationException("Unexpected context fixture method");
        }
        public void Dispose(){}
    }

    private sealed class Connection:IToolTunnelConnection
    {
        private readonly Fixture fixture;
        internal Connection(Fixture value){fixture=value;}
        public Task<TunnelTool[]> Inventory(CancellationToken token){token.ThrowIfCancellationRequested();return Task.FromResult(new[]{fixture.Tool});}
        public Task<object> Invoke(string server,string tool,object arguments,CancellationToken token)
        {
            using(var counter=new Mutex(false,"Local\\Creezio.ToolConcurrencyFixture."+ToolTunnel.Hash(fixture.Root).Substring(0,32))){
                Assert(counter.WaitOne(5000),"Fictional provider ledger was locked");
                try{using(var stream=new FileStream(Path.Combine(fixture.Root,"provider-calls.txt"),FileMode.Append,FileAccess.Write,FileShare.ReadWrite))using(var writer=new StreamWriter(stream,new UTF8Encoding(false)))writer.WriteLine("mutation");}
                finally{counter.ReleaseMutex();}
            }
            Console.WriteLine("entered");Console.Out.Flush();
            if(fixture.Mode=="crash")Environment.Exit(23);
            if(fixture.Mode=="hold"){
                using(var input=new StreamReader(Console.OpenStandardInput(),Encoding.UTF8,true))
                    Assert(input.Read()=='R',"Child fixture release was not received");
            }
            if(fixture.Mode=="uncertain")throw new IOException("Fictional response lost after mutation");
            return Task.FromResult<object>(new{isError=false,structuredContent=new{receipt="receipt-once",content=Json.Get(arguments,"content")}});
        }
        public void Dispose(){}
    }
    private sealed class Fixture
    {
        internal readonly string Root;
        internal readonly string Mode;
        internal readonly RelayStore Store;
        internal readonly TunnelTool Tool;
        internal readonly ToolTunnel Tunnel;
        internal readonly RelaySession Session;
        internal Fixture(string root,string mode,bool initialize)
        {
            Root=Path.GetFullPath(root);Mode=mode;Store=new RelayStore(Root);
            Tool=new TunnelTool{Server="codex_apps",Name="chatgpt_space.edit_page",Group="Pages",ConnectorId="fictional-provider",Description="Fixture mutation",ReadOnly=false,Schema=Json.Read<object>("{\"type\":\"object\",\"properties\":{\"page_id\":{\"type\":\"string\"},\"content\":{\"type\":\"string\"}}}")};
            var owner=new TunnelOwner{Id="owner",Name="Fixture owner",Home=Path.Combine(Root,"owner"),Account="fixture-owner"};
            Session=new RelaySession{Home=Path.Combine(Root,"source"),Account="fixture-source",Thread="same-originating-chat",Channel="fixture"};
            Tunnel=new ToolTunnel(Store,id=>owner,value=>new Connection(this),session=>{});
            if(initialize)Tunnel.SaveGrant(new TunnelGrant{Id=GrantId,Instance=owner.Id,Name="Fixture write",Enabled=true,ResourceField="page_id",ResourceValue="page-1",Tools=new List<TunnelTool>{Tool},Sources=new Dictionary<string,string>{{Session.Home,Session.Account}}});
        }
        internal Task<TunnelCall> Call(string id,string content,CancellationToken token)
        {return Tunnel.Invoke(Session,id,GrantId,Tool.Server,Tool.Name,new Dictionary<string,object>{{"page_id","page-1"},{"content",content}},token);}
        internal int ProviderCalls{get{return File.Exists(Path.Combine(Root,"provider-calls.txt"))?File.ReadAllLines(Path.Combine(Root,"provider-calls.txt")).Length:0;}}
    }

    // Child mode is dispatched before TestRunner opens or cleans its sandbox.
    // Every path and identity belongs to the parent's fictitious test directory.
    internal static int Child(string root,string id,string mode,string content)
    {
        try{
            var fixture=new Fixture(root,mode,false);Console.WriteLine("requesting");Console.Out.Flush();
            var call=fixture.Call(id,content,CancellationToken.None).GetAwaiter().GetResult();
            Console.WriteLine("result:"+call.State+":"+call.Id);Console.Out.Flush();return 0;
        }catch(InvalidOperationException){Console.WriteLine("rejected");Console.Out.Flush();return 24;}
        catch(Exception error){Console.WriteLine("fixture-error:"+error.GetType().Name);Console.Out.Flush();return 25;}
    }
    private sealed class ChildProcess:IDisposable
    {
        internal readonly Process Process;
        internal ChildProcess(string root,string id,string mode,string content)
        {
            string assembly=System.Reflection.Assembly.GetExecutingAssembly().Location;
            string arguments="--tool-concurrency-child "+DesktopGoalProxy.QuoteArgument(root)+" "+DesktopGoalProxy.QuoteArgument(id)+" "+DesktopGoalProxy.QuoteArgument(mode)+" "+DesktopGoalProxy.QuoteArgument(content);
#if NETCOREAPP
            string runtime=Directory.GetParent(Directory.GetParent(Directory.GetParent(Path.GetDirectoryName(typeof(object).Assembly.Location)).FullName).FullName).FullName;
            var start=new ProcessStartInfo(Path.Combine(runtime,"dotnet.exe"),DesktopGoalProxy.QuoteArgument(assembly)+" "+arguments);
#else
            var start=new ProcessStartInfo(assembly,arguments);
#endif
            start.UseShellExecute=false;start.CreateNoWindow=true;start.WindowStyle=ProcessWindowStyle.Hidden;start.RedirectStandardInput=true;start.RedirectStandardOutput=true;start.RedirectStandardError=true;
            Process=System.Diagnostics.Process.Start(start);
        }
        internal string Line(){var read=Process.StandardOutput.ReadLineAsync();Assert(read.Wait(8000),"Child fixture output timed out");return read.Result;}
        internal void Release()
        {
            // A raw signal avoids the BOM from Framework's redirected UTF-8 input.
            var input=Process.StandardInput.BaseStream;
            input.WriteByte((byte)'R');
            input.Flush();
        }
        internal string Result(){string line=Line();Assert(line!=null&&line.StartsWith("result:",StringComparison.Ordinal),"Child returned no verified call receipt: "+line);Assert(Process.WaitForExit(5000)&&Process.ExitCode==0,"Child fixture did not exit successfully");return line;}
        public void Dispose()
        {try{Process.StandardInput.Close();if(!Process.WaitForExit(1000)){Process.Kill();Process.WaitForExit(3000);}}finally{Process.Dispose();}}
    }

    internal static void RunAll(Action<string,Action> check,string root)
    {
        check("native shared tools accept sixteen in-flight calls and correlate out-of-order replies",()=>{
            var wire=new Wire();using(var rpc=Rpc(wire)){
                var tasks=Enumerable.Range(0,16).Select(n=>rpc.Call("mcpServer/tool/call",new{ordinal=n},CancellationToken.None)).ToArray();
                Assert(wire.WaitFor(16),"An earlier response was required before all sixteen native calls could be sent");
                Assert(tasks.All(t=>!t.IsCompleted)&&wire.Requests("initialize").Length==1&&wire.Requests("initialized").Length==1,"Calls completed before fixture responses or initialization was duplicated");
                var requests=wire.Requests("mcpServer/tool/call");Assert(requests.Select(r=>Convert.ToInt32(Json.Get(r,"id"))).Distinct().Count()==16,"Concurrent requests reused a native request id");
                foreach(var request in requests.Reverse())wire.Complete(request);
                Assert(Task.WaitAll(tasks,5000),"Out-of-order responses did not complete all native calls");
                for(int n=0;n<tasks.Length;n++)Assert(Convert.ToInt32(Json.Get(tasks[n].Result,"ordinal"))==n,"A native response was delivered to the wrong caller");
                Assert(!rpc.HasPendingToolCalls,"Completed native calls remained registered as unfinished");
            }
        });
        check("cancelling one dispatched native write preserves uncertainty and other in-flight calls",()=>{
            var wire=new Wire();using(var rpc=Rpc(wire))using(var cancel=new CancellationTokenSource()){
                var cancelled=rpc.Call("mcpServer/tool/call",new{ordinal=0},cancel.Token);var first=rpc.Call("mcpServer/tool/call",new{ordinal=1},CancellationToken.None);var second=rpc.Call("mcpServer/tool/call",new{ordinal=2},CancellationToken.None);
                Assert(wire.WaitFor(3),"Parallel native calls did not reach the fixture");cancel.Cancel();
                var error=Reject(()=>cancelled.GetAwaiter().GetResult()) as HeadlessRpcException;
                Assert(error!=null&&error.Code=="uncertain"&&error.RequestMayHaveBeenSent&&!wire.Disposed,"One cancelled write disposed the shared transport or lost its uncertain outcome");
                var requests=wire.Requests("mcpServer/tool/call");
                foreach(var request in requests.Where(r=>Convert.ToInt32(Json.Get(Json.Get(r,"params"),"ordinal"))!=0).Reverse())wire.Complete(request);
                Assert(Task.WaitAll(new[]{first,second},5000)&&Convert.ToInt32(Json.Get(first.Result,"ordinal"))==1&&Convert.ToInt32(Json.Get(second.Result,"ordinal"))==2,"Another caller failed or received the cancelled response");
                Assert(rpc.HasPendingToolCalls,"Cancelled native work was forgotten before its provider response arrived");
                wire.Complete(requests.Single(r=>Convert.ToInt32(Json.Get(Json.Get(r,"params"),"ordinal"))==0));
                Assert(!rpc.HasPendingToolCalls,"Late native response did not release pending work tracking");
                var later=rpc.Call("mcpServer/tool/call",new{ordinal=3},CancellationToken.None);Assert(wire.WaitFor(4),"Shared transport could not accept a later request");wire.Complete(wire.Requests("mcpServer/tool/call").Last());
                Assert(later.Wait(5000)&&Convert.ToInt32(Json.Get(later.Result,"ordinal"))==3,"Late cancelled response poisoned the surviving transport");
            }
        });
        check("concurrent tools transport refuses model turns and persistent conversation operations",()=>{
            var wire=new Wire();using(var rpc=Rpc(wire)){
                foreach(string method in new[]{"turn/start","thread/resume","thread/name/set"}){
                    var error=Reject(()=>rpc.Call(method,new{},CancellationToken.None).GetAwaiter().GetResult()) as HeadlessRpcException;
                    Assert(error!=null&&error.Code=="tools-only"&&!error.RequestMayHaveBeenSent&&wire.Requests(method).Length==0,"Tools transport dispatched a persistent conversation or model operation");
                }
                foreach(object args in new object[]{new{},new{ephemeral=false}}){
                    var error=Reject(()=>rpc.Call("thread/start",args,CancellationToken.None).GetAwaiter().GetResult()) as HeadlessRpcException;
                    Assert(error!=null&&error.Code=="tools-only"&&!error.RequestMayHaveBeenSent,"Tools transport created a non-ephemeral context");
                }
                Assert(wire.Requests("initialize").Length==0&&wire.Requests("thread/start").Length==0,"Rejected operations reached the native process");
                rpc.Call("thread/start",new{ephemeral=true},CancellationToken.None).GetAwaiter().GetResult();Assert(wire.Requests("thread/start").Length==1,"Tools transport refused its allowed ephemeral context");
            }
        });
        check("parallel tunnel inventories initialize exactly one shared ephemeral context",()=>{
            var native=new ContextRpc();using(var tunnel=new ToolTunnelRpc(native,root)){
                var first=tunnel.Inventory(CancellationToken.None);var second=tunnel.Inventory(CancellationToken.None);
                try{Assert(native.Starts==1&&!first.IsCompleted&&!second.IsCompleted,"Parallel Ready calls started duplicate contexts or bypassed initialization");}
                finally{native.Started.TrySetResult(Json.Read<object>("{\"thread\":{\"id\":\"shared-fixture-context\"}}"));}
                Assert(Task.WaitAll(new[]{first,second},5000)&&native.Starts==1&&native.Inventories==2,"Inventories did not share the verified context");
            }
        });
        check("account refresh holds and releases tools admission on success and exception",()=>{
            foreach(bool fail in new[]{false,true}){
                string path=Path.Combine(Folder(root,"refresh-release"),"auth.lock");var identity=RefreshIdentity(-1,"old");bool profileHeld=false,toolsHeld=false;var order=new List<string>();
                var native=new RefreshRpc{Renew=()=>{Assert(profileHeld&&toolsHeld,"Refresh escaped its profile or tools lease");order.Add("refresh");if(fail)throw new IOException("Fictional refresh failure");identity=RefreshIdentity(3600,"new");}};
                Func<AuthIdentity> refresh=()=>HeadlessAccounts.ReadCore(path,identity.Key,()=>identity,()=>false,()=>{profileHeld=true;order.Add("profile-acquire");return new Lease{Release=()=>{Assert(!toolsHeld&&native.Disposed,"Profile released before native helper and tools admission");profileHeld=false;order.Add("profile-release");}};},()=>{Assert(toolsHeld,"Refresh connected before acquiring tools admission");order.Add("connect");return native;},false,CancellationToken.None,()=>{Assert(profileHeld,"Tools admission acquired before profile ownership");toolsHeld=true;order.Add("tools-acquire");return new Lease{Release=()=>{Assert(native.Disposed,"Tools admission released before refresh helper disposal");toolsHeld=false;order.Add("tools-release");}};});
                if(fail)Assert(Reject(()=>refresh()) is CloudBackendException,"Refresh exception did not preserve its classified error");else Assert(refresh().AccessToken==identity.AccessToken&&HeadlessAccounts.Remaining(identity)>0,"Refresh returned stale identity");
                Assert(!profileHeld&&!toolsHeld&&native.Disposed&&native.Calls==1&&order.SequenceEqual(new[]{"profile-acquire","tools-acquire","connect","refresh","tools-release","profile-release"}),"Refresh leaked or prematurely released its ownership on return or exception");
            }
        });
        check("account refresh never connects until tools admission is acquired",()=>{
            string path=Path.Combine(Folder(root,"refresh-wait"),"auth.lock");var identity=RefreshIdentity(-1,"old");int connects=0;bool profileReleased=false,toolsReleased=false;var native=new RefreshRpc{Renew=()=>identity=RefreshIdentity(3600,"new")};
            using(var entered=new ManualResetEventSlim())using(var release=new ManualResetEventSlim()){
                var refreshing=Task.Run(()=>HeadlessAccounts.ReadCore(path,identity.Key,()=>identity,()=>false,()=>new Lease{Release=()=>profileReleased=true},()=>{Interlocked.Increment(ref connects);return native;},false,CancellationToken.None,()=>{entered.Set();Assert(release.Wait(5000),"Tools admission fixture was not released");return new Lease{Release=()=>toolsReleased=true};}));
                try{Assert(entered.Wait(3000)&&connects==0&&native.Calls==0&&!refreshing.IsCompleted,"Refresh connected while tools admission remained unavailable");}
                finally{release.Set();}
                Assert(refreshing.Wait(5000)&&connects==1&&native.Calls==1&&profileReleased&&toolsReleased&&native.Disposed,"Acquired tools admission did not permit a single completed refresh");
            }
        });
        check("failed tools admission acquisition releases profile without starting refresh",()=>{
            string path=Path.Combine(Folder(root,"refresh-refused"),"auth.lock");var identity=RefreshIdentity(-1,"old");int connects=0;bool released=false;
            Assert(Reject(()=>HeadlessAccounts.ReadCore(path,identity.Key,()=>identity,()=>false,()=>new Lease{Release=()=>released=true},()=>{connects++;return new RefreshRpc();},false,CancellationToken.None,()=>{throw new IOException("Fictional admission refusal");})) is IOException&&released&&connects==0,"Failed tools admission leaked profile ownership or started an uncoordinated refresh");
        });
        check("independent writes from separate relay processes reach one owner concurrently",()=>{
            var fixture=new Fixture(Folder(root,"independent"),"normal",true);
            using(var first=new ChildProcess(fixture.Root,Guid.NewGuid().ToString("N"),"hold","a"))using(var second=new ChildProcess(fixture.Root,Guid.NewGuid().ToString("N"),"hold","b")){
                Assert(first.Line()=="requesting"&&first.Line()=="entered","First native fixture did not enter");Assert(second.Line()=="requesting"&&second.Line()=="entered","Owner-wide serialization blocked an independent call");
                first.Release();second.Release();
                string firstResult=first.Result(),secondResult=second.Result();
                int calls=fixture.ProviderCalls;
                Assert(firstResult.StartsWith("result:completed:",StringComparison.Ordinal)&&secondResult.StartsWith("result:completed:",StringComparison.Ordinal)&&calls==2,
                    "Independent writes were lost or duplicated: "+firstResult+", "+secondResult+", provider calls: "+calls);
            }
        });
        check("same write id across relay processes waits and returns one persisted receipt",()=>{
            var fixture=new Fixture(Folder(root,"same-id"),"normal",true);string id=Guid.NewGuid().ToString("N");
            using(var first=new ChildProcess(fixture.Root,id,"hold","a")){
                Assert(first.Line()=="requesting"&&first.Line()=="entered","First native fixture did not enter");
                using(var second=new ChildProcess(fixture.Root,id,"normal","a")){
                    Assert(second.Line()=="requesting"&&!second.Process.WaitForExit(100),"Duplicate request failed instead of waiting for the in-flight receipt");first.Release();
                    Assert(first.Result()==second.Result()&&fixture.ProviderCalls==1,"The same cross-process id caused a duplicate mutation or different receipt");
                }
            }
        });
        check("waiting for the same cross-process write id observes cancellation without dispatch",()=>{
            var fixture=new Fixture(Folder(root,"cancel-wait"),"normal",true);string id=Guid.NewGuid().ToString("N");
            using(var first=new ChildProcess(fixture.Root,id,"hold","a"))using(var cancel=new CancellationTokenSource()){
                Assert(first.Line()=="requesting"&&first.Line()=="entered","First native fixture did not enter");cancel.CancelAfter(80);
                Assert(Reject(()=>fixture.Call(id,"a",cancel.Token).GetAwaiter().GetResult()) is OperationCanceledException&&fixture.ProviderCalls==1,"Cancellation while awaiting another process dispatched or rewrote the call");
                first.Release();Assert(first.Result().StartsWith("result:completed:")&&fixture.ProviderCalls==1,"Cancelled waiter altered the original write");
            }
        });
        check("same write id with changed payload is rejected in another relay process",()=>{
            var fixture=new Fixture(Folder(root,"payload"),"normal",true);string id=Guid.NewGuid().ToString("N");
            using(var first=new ChildProcess(fixture.Root,id,"normal","a")){Assert(first.Line()=="requesting"&&first.Line()=="entered","First fixture did not mutate");Assert(first.Result().StartsWith("result:completed:"),"First call failed");}
            using(var second=new ChildProcess(fixture.Root,id,"normal","different")){Assert(second.Line()=="requesting"&&second.Line()=="rejected"&&second.Process.WaitForExit(5000)&&second.Process.ExitCode==24&&fixture.ProviderCalls==1,"Changed payload reused an accepted id or mutated again");}
        });
        check("uncertain and crashed writes remain durable without cross-process replay",()=>{
            foreach(string mode in new[]{"uncertain","crash"}){
                var fixture=new Fixture(Folder(root,mode),"normal",true);string id=Guid.NewGuid().ToString("N");string state=mode=="crash"?"executing":"uncertain";
                using(var first=new ChildProcess(fixture.Root,id,mode,"a")){
                    Assert(first.Line()=="requesting"&&first.Line()=="entered","First fixture never reached mutation");
                    if(mode=="crash")Assert(first.Process.WaitForExit(5000)&&first.Process.ExitCode==23,"Crash fixture did not terminate at the send boundary");else Assert(first.Result().StartsWith("result:uncertain:"),"Lost response did not persist uncertainty");
                }
                using(var second=new ChildProcess(fixture.Root,id,"normal","a")){Assert(second.Line()=="requesting"&&second.Result()=="result:"+state+":"+id&&fixture.ProviderCalls==1,"A fresh process replayed an uncertain or executing mutation");}
            }
        });
    }
}
