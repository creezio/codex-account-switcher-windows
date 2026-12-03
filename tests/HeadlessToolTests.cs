using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Creezio.Switcher;

internal static class HeadlessToolTests
{
    private static void Assert(bool value,string reason){if(!value)throw new Exception(reason);}
    private static void Reject(Action action){try{action();}catch(InvalidOperationException){return;}catch(InvalidDataException){return;}throw new Exception("Expected rejection");}
    private sealed class Fake:IHeadlessRpc
    {
        internal readonly List<string> Methods=new List<string>();
        internal readonly List<object> Arguments=new List<object>();
        internal bool Disposed,Interact,Repeated,ReloadFail;
        internal bool ExtraTool=false;
        public int ProcessId {get{return 0;}}
        public long ProcessStartedTicks {get{return 0;}}
        public Func<string,object,CancellationToken,Task<object>> RequestHandler {get;set;}
        public event Action<string,object> Notification {add{}remove{}}
        public event Action<HeadlessInteractionException> InteractionRequired {add{}remove{}}
        public Task<object> Call(string method,object args,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();Methods.Add(method);
            args=Json.Read<object>(Json.Write(args));
            Arguments.Add(args);
            if(method=="thread/start")return Task.FromResult<object>(new Dictionary<string,object>{{"thread",new Dictionary<string,object>{{"id","owned-ephemeral"}}}});
            if(method=="config/mcpServer/reload"){
                Assert(args==null,"native reload requires null params");
                if(ReloadFail)throw new IOException("Fixture reload refused");
                return Task.FromResult<object>(new{});
            }
            if(method=="app/installed")return Task.FromResult(Json.Read<object>("{\"apps\":[{\"id\":\"connected\",\"enabled\":true,\"callable\":true},{\"id\":\"disabled\",\"enabled\":false,\"callable\":true}]}"));
            if(method=="mcpServerStatus/list")return Task.FromResult(Json.Read<object>("{\"data\":[{\"name\":\"codex_apps\",\"tools\":{\"one\":{\"name\":\"pages.read\",\"inputSchema\":{},\"annotations\":{\"readOnlyHint\":true},\"_meta\":{\"connector_id\":\"connected\"}},"+(ExtraTool?"\"three\":{\"name\":\"pages.new_read\",\"inputSchema\":{},\"_meta\":{\"connector_id\":\"connected\"}},":"")+"\"two\":{\"name\":\"disabled.read\",\"inputSchema\":{},\"_meta\":{\"connector_id\":\"disabled\"}}}},{\"name\":\"codex_app\",\"tools\":{\"control\":{\"name\":\"send_message\"}}}],\"nextCursor\":"+(Repeated?"\"again\"":"null")+"}"));
            if(method=="mcpServer/tool/call"){
                Assert(Json.Str(Json.Get(args,"threadId"))=="owned-ephemeral","wrong context");
                if(Interact)throw new HeadlessInteractionException("request","tool/requestUserInput","owned-ephemeral");
                return Task.FromResult(Json.Read<object>("{\"content\":[{\"type\":\"text\",\"text\":\"fixture-only\"}]}"));
            }
            throw new Exception("Unexpected method "+method);
        }
        public void Dispose(){Disposed=true;}
    }
    internal static void RunAll(Action<string,Action> check,string root)
    {
        check("headless tools use one ephemeral context and no model turns",delegate{
            var fake=new Fake();using(var tools=new ToolTunnelRpc(fake,root)){
                Assert(tools.Inventory(CancellationToken.None).GetAwaiter().GetResult().Single().Name=="pages.read","uncallable or control tool exported");
                tools.Invoke("codex_apps","pages.read",new{},CancellationToken.None).GetAwaiter().GetResult();
            }
            Assert(fake.Disposed&&fake.Methods.Count(m=>m=="thread/start")==1&&!fake.Methods.Contains("turn/start")&&!fake.Methods.Contains("thread/resume"),"model, context or lifetime regression");
            Assert(!fake.Methods.Contains("config/mcpServer/reload"),"ordinary discovery reloaded native configuration");
        });
        check("headless tool interaction stays explicit instead of auto approval",delegate{
            var fake=new Fake{Interact=true};using(var tools=new ToolTunnelRpc(fake,root)){
                bool refused=false;try{tools.Invoke("codex_apps","pages.read",new{},CancellationToken.None).GetAwaiter().GetResult();}catch(TunnelInteractionException){refused=true;}
                Assert(refused&&fake.RequestHandler==null,"background interaction approved");
            }
        });
        check("headless tool discovery refreshes metadata on the same client and context",delegate{
            var fake=new Fake();using(var tools=new ToolTunnelRpc(fake,root)){
                tools.Inventory(CancellationToken.None).GetAwaiter().GetResult();
                tools.Inventory(CancellationToken.None).GetAwaiter().GetResult();
                tools.Invoke("codex_apps","pages.read",new{},CancellationToken.None).GetAwaiter().GetResult();
            }
            var refreshes=Enumerable.Range(0,fake.Methods.Count).Where(i=>fake.Methods[i]=="app/installed").ToArray();
            Assert(refreshes.Length==2&&fake.Methods.Count(m=>m=="thread/start")==1,"refresh created another context or skipped native metadata");
            foreach(int i in refreshes){
                Assert(Object.Equals(Json.Get(fake.Arguments[i],"forceRefresh"),true),"native inventory cache was not refreshed");
                Assert(Json.Str(Json.Get(fake.Arguments[i],"threadId"))=="owned-ephemeral","refresh changed the owner context");
                Assert(i+1<fake.Methods.Count&&fake.Methods[i+1]=="mcpServerStatus/list"&&Json.Str(Json.Get(fake.Arguments[i+1],"threadId"))=="owned-ephemeral","tool inventory was not read on the same refreshed context");
            }
            Assert(fake.Disposed&&!fake.Methods.Contains("turn/start")&&!fake.Methods.Contains("thread/resume")&&fake.RequestHandler==null,"refresh started a model turn or installed an approval handler");
        });
        check("headless tool inventory rejects repeated cursors",delegate{var fake=new Fake{Repeated=true};using(var tools=new ToolTunnelRpc(fake,root)){bool refused=false;try{tools.Inventory(CancellationToken.None).GetAwaiter().GetResult();}catch(IOException){refused=true;}Assert(refused,"pagination loop");}});
        check("headless explicit refresh reloads exactly once before inventory on the same connection",delegate{
            var fake=new Fake();using(var tools=new ToolTunnelRpc(fake,root)){
                tools.Inventory(CancellationToken.None).GetAwaiter().GetResult();
                tools.RefreshInventory(CancellationToken.None).GetAwaiter().GetResult();
                tools.Invoke("codex_apps","pages.read",new{},CancellationToken.None).GetAwaiter().GetResult();
            }
            Assert(fake.Methods.Count(m=>m=="thread/start")==1&&fake.Methods.Count(m=>m=="config/mcpServer/reload")==1,"reload used another context or repeated itself");
            int at=fake.Methods.IndexOf("config/mcpServer/reload");
            Assert(fake.Arguments[at]==null&&fake.Methods[at+1]=="app/installed"&&fake.Methods[at+2]=="mcpServerStatus/list","native refresh order or parameters changed");
            Assert(Json.Str(Json.Get(fake.Arguments[at+1],"threadId"))=="owned-ephemeral"&&Json.Str(Json.Get(fake.Arguments[at+2],"threadId"))=="owned-ephemeral","refreshed inventory changed context");
            Assert(fake.Methods.Count(m=>m=="mcpServer/tool/call")==1&&!fake.Methods.Contains("turn/start")&&!fake.Methods.Contains("thread/resume")&&fake.RequestHandler==null,"refresh created a model turn or permission handler");
        });
        check("headless explicit refresh failure stops without another reload inventory or context",delegate{
            var fake=new Fake{ReloadFail=true};using(var tools=new ToolTunnelRpc(fake,root)){
                bool failed=false;try{tools.RefreshInventory(CancellationToken.None).GetAwaiter().GetResult();}catch(IOException){failed=true;}
                Assert(failed&&fake.Methods.SequenceEqual(new[]{"thread/start","config/mcpServer/reload"}),"reload failure triggered a fallback or retry");
            }
        });
        check("bounded native wait observes delayed metadata on exactly one client and context",delegate{
            var fake=new Fake();long elapsed=0;int bindings=0;
            using(var tools=new ToolTunnelRpc(fake,root)){
                tools.MetadataClock=()=>elapsed;
                tools.MetadataDelay=(ms,token)=>{token.ThrowIfCancellationRequested();Assert(ms>0&&ms<=2000,"unbounded polling interval");elapsed+=ms;if(elapsed>=4000)fake.ExtraTool=true;return Task.FromResult(0);};
                var result=tools.RefreshInventory(CancellationToken.None,6000,()=>bindings++).GetAwaiter().GetResult();
                Assert(result.Length==2&&elapsed==6000&&bindings>=6,"late tools or binding checks missing");
                var diagnostic=Json.Read<object>(Json.Write(tools.RefreshDiagnostics));
                Assert(Json.Number(Json.Get(Json.Get(diagnostic,"before"),"rawMcpToolCount"))==3&&Json.Number(Json.Get(Json.Get(diagnostic,"after"),"rawMcpToolCount"))==4,"raw status counts missing");
                Assert(Json.Number(Json.Get(Json.Get(diagnostic,"after"),"exportedToolCount"))==2,"filtered count missing");
                var disabled=RelayEngine.Rows(Json.Get(Json.Get(diagnostic,"after"),"connectors")).Single(c=>Json.Str(Json.Get(c,"connectorId"))=="disabled");
                Assert(Json.Number(Json.Get(disabled,"rawCount"))==1&&Json.Number(Json.Get(disabled,"filteredCount"))==0&&Object.Equals(Json.Get(disabled,"enabled"),false),"connector filtering not diagnosed");
                Assert(Object.Equals(Json.Get(diagnostic,"completionEventClaimed"),false)&&Json.Number(Json.Get(diagnostic,"reloads"))==1,"completion or repeated reload invented");
                Assert(!Json.Write(diagnostic).Contains("inputSchema")&&!Json.Write(diagnostic).Contains("fixture-only"),"raw provider material leaked into diagnostic");
            }
            Assert(fake.Methods.Count(m=>m=="thread/start")==1&&fake.Methods.Count(m=>m=="config/mcpServer/reload")==1&&fake.Methods.Count(m=>m=="mcpServerStatus/list")==4,"wait recreated context, repeated reload or unexpected polling");
            Assert(!fake.Methods.Contains("turn/start")&&!fake.Methods.Contains("thread/resume")&&!fake.Methods.Contains("mcpServer/tool/call")&&fake.RequestHandler==null,"wait executed work or granted an interaction");
        });
        check("bounded native wait validates bounds before a native context and does not infer refresh success",delegate{
            var fake=new Fake();using(var tools=new ToolTunnelRpc(fake,root)){
                Reject(()=>tools.RefreshInventory(CancellationToken.None,-1,()=>{}).GetAwaiter().GetResult());Reject(()=>tools.RefreshInventory(CancellationToken.None,60001,()=>{}).GetAwaiter().GetResult());Assert(fake.Methods.Count==0,"invalid wait started native state");
                long elapsed=0;tools.MetadataClock=()=>elapsed;tools.MetadataDelay=(ms,token)=>{elapsed+=ms;return Task.FromResult(0);};
                Assert(tools.RefreshInventory(CancellationToken.None,60000,()=>{}).GetAwaiter().GetResult().Length==1&&elapsed==60000,"unchanged native inventory must remain unchanged");
                Assert(Json.Number(Json.Get(Json.Read<object>(Json.Write(tools.RefreshDiagnostics)),"polls"))==30,"polling not bounded to30 metadata reads");
                Assert(Object.Equals(Json.Get(Json.Read<object>(Json.Write(tools.RefreshDiagnostics)),"boundedDeadlineReached"),true),"normal wait limit was not reported");
            }
        });
        check("bounded native wait stops polling on cancellation or revoked binding without another context",delegate{
            var fake=new Fake();using(var tools=new ToolTunnelRpc(fake,root))using(var cancellation=new CancellationTokenSource()){
                long elapsed=0;tools.MetadataClock=()=>elapsed;tools.MetadataDelay=(ms,token)=>{elapsed+=ms;cancellation.Cancel();token.ThrowIfCancellationRequested();return Task.FromResult(0);};
                bool stopped=false;try{tools.RefreshInventory(cancellation.Token,10000,()=>{}).GetAwaiter().GetResult();}catch(OperationCanceledException){stopped=true;}Assert(stopped&&fake.Methods.Count(m=>m=="config/mcpServer/reload")==1&&fake.Methods.Count(m=>m=="mcpServerStatus/list")==2,"cancellation retried native discovery");
            }
            fake=new Fake();using(var tools=new ToolTunnelRpc(fake,root)){
                long elapsed=0;tools.MetadataClock=()=>elapsed;tools.MetadataDelay=(ms,token)=>{elapsed+=ms;return Task.FromResult(0);};
                Reject(()=>tools.RefreshInventory(CancellationToken.None,10000,()=>{if(elapsed>0)throw new InvalidOperationException("revoked fixture");}).GetAwaiter().GetResult());
                Assert(fake.Methods.Count(m=>m=="mcpServerStatus/list")==2&&!fake.Methods.Contains("mcpServer/tool/call"),"revoked binding performed another metadata read or tool call");
            }
        });
        check("older instance records receive bounded headless permission defaults",delegate{
            var instance=Json.Read<DesktopInstance>("{\"Id\":\"local\",\"Name\":\"Original\",\"AccountKey\":\"owner\"}");
            Assert(instance.HeadlessEnabled&&instance.HeadlessSandbox=="workspace-write"&&instance.HeadlessApprovalPolicy=="on-request"&&instance.AccountKey=="owner","migration elevated or changed account");
            instance.HeadlessEnabled=false;var restored=Json.Read<DesktopInstance>(Json.Write(instance));Assert(!restored.HeadlessEnabled,"explicit opt out lost");
        });
        check("invalid background permission settings cannot enter the vault",delegate{
            var data=new VaultData();data.Instances.Add(new DesktopInstance{Id="local",Name="Original",HeadlessSandbox="unrestricted-unknown"});Reject(()=>InstanceRules.Normalize(data));
            data.Instances[0].HeadlessSandbox="workspace-write";data.Instances[0].HeadlessApprovalPolicy="auto-accept";Reject(()=>InstanceRules.Normalize(data));
        });
        check("headless metrics prune only exact dead helper records and retain live ownership",delegate{
            var store=new RelayStore(Path.Combine(root,"headless-metrics"));
            using(var process=System.Diagnostics.Process.GetCurrentProcess()){
                var live=new HeadlessProcessRecord{AccountKey="fixture",Home=root,Pid=process.Id,Started=process.StartTime.ToUniversalTime().Ticks};
                string name="headless-tools-"+live.Pid+"-"+live.Started+".dpapi";
                store.WriteRecord(name,live);
                store.WriteRecord("headless-tools-2147483647-1.dpapi",new HeadlessProcessRecord{AccountKey="fixture",Home=root,Pid=Int32.MaxValue,Started=1});
                store.WriteRecord("headless-tools-unrelated.dpapi",new HeadlessProcessRecord{AccountKey="fixture",Home=root,Pid=Int32.MaxValue,Started=1});
                Assert(HeadlessProcesses.Roots(store,root,"fixture").Single().Pid==process.Id,"live owned helper missing");
                Assert(!File.Exists(Path.Combine(store.Root,"headless-tools-2147483647-1.dpapi"))&&File.Exists(Path.Combine(store.Root,name))&&File.Exists(Path.Combine(store.Root,"headless-tools-unrelated.dpapi")),"cleanup exceeded known exact record or removed live helper");
                Assert(HeadlessProcesses.Roots(store,root,"other").Length==0,"other account acquired helper");
            }
        });
    }
}
