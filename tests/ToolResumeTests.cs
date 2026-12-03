using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Creezio.Switcher;

internal static class ToolResumeTests
{
    private static void Assert(bool condition,string message){if(!condition)throw new Exception(message);}
    private static void Refused(Action action)
    {try{action();}catch(InvalidOperationException){return;}throw new Exception("Expected an explicit resume refusal");}

    private sealed class ErrorWire:IHeadlessWire
    {
        internal object Error;internal int BusinessCalls;
        public event Action<string> Message;public event Action Closed;
        public void Send(string frame)
        {
            var request=Json.Read<object>(frame);string method=Json.Str(Json.Get(request,"method"));if(method=="initialized")return;
            if(method=="mcpServer/tool/call")Interlocked.Increment(ref BusinessCalls);
            object response;
            if(method=="mcpServerStatus/list")response=new{id=Json.Get(request,"id"),error=Error};
            else response=new{id=Json.Get(request,"id"),result=method=="account/read"?(object)new{account=new{type="chatgpt",email="resume-wire@example.test",id="resume-wire-account"}}:new{ok=true}};
            var receive=Message;if(receive!=null)receive(Json.Write(response));
        }
        public void Dispose(){var closed=Closed;if(closed!=null)closed();}
    }
    private static HeadlessRpcException NativeFailure(object error)
    {
        var wire=new ErrorWire{Error=error};var identity=new AuthIdentity{Key="fictional-resume-key",AccountId="resume-wire-account",UserId="resume-wire-user",Email="resume-wire@example.test",AccessToken="fictional-never-transmitted"};
        using(var rpc=new HeadlessRpc(wire,()=>identity,identity.Key){ConcurrentToolCalls=true}){
            try{rpc.Call("mcpServerStatus/list",new{},CancellationToken.None).GetAwaiter().GetResult();}
            catch(HeadlessRpcException failure){Assert(wire.BusinessCalls==0,"Error classification dispatched a business tool");return failure;}
        }
        throw new Exception("Fictional native error was not reported");
    }
    private sealed class BrokerNative:IHeadlessRpc
    {
        internal Exception Failure;internal int BusinessCalls;
        public Func<string,object,CancellationToken,Task<object>> RequestHandler{get;set;}
        public int ProcessId{get{return 0;}}public long ProcessStartedTicks{get{return 0;}}
        public event Action<string,object> Notification{add{}remove{}}public event Action<HeadlessInteractionException> InteractionRequired{add{}remove{}}
        public Task<object> Call(string method,object arguments,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(method=="thread/start")return Task.FromResult(Json.Read<object>("{\"thread\":{\"id\":\"fictional-error-context\"}}"));
            if(method=="app/installed")return Task.FromResult(Json.Read<object>("{\"apps\":[]}"));
            if(method=="mcpServerStatus/list")throw Failure;
            Interlocked.Increment(ref BusinessCalls);throw new Exception("Fictional broker reached an unexpected business method");
        }
        public void Dispose(){}
    }
    private sealed class ErrorBroker:IDisposable
    {
        internal readonly BrokerNative Native;
        private readonly ToolTunnelBroker.Host host;private readonly Task running;private readonly ToolBrokerState state;
        internal ErrorBroker(string root,Exception failure)
        {
            string folder=Path.Combine(root,"resume-error-broker-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);string home=Path.Combine(folder,"profile");Directory.CreateDirectory(home);var store=new RelayStore(Path.Combine(folder,"relay"));Native=new BrokerNative{Failure=failure};
            using(var process=Process.GetCurrentProcess())state=new ToolBrokerState{Root=store.Root,Home=home,Account="fictional-broker-account",Executable=process.MainModule.FileName,NativeExecutable="fictional-native",Version=RelayWorker.Version,Pid=process.Id,Started=process.StartTime.ToUniversalTime().Ticks,Pipe="creezio-tools-"+Guid.NewGuid().ToString("N"),Generation=Guid.NewGuid().ToString("N")};
            host=new ToolTunnelBroker.Host(store,new TunnelOwner{Id="fictional-error-owner",Home=home,Account=state.Account,Executable=state.NativeExecutable},Native,()=>false,()=>{},pipe=>state.Pid,state){IdleTimeoutMilliseconds=10000};
            running=Task.Run(()=>host.Run());
        }
        private static async Task Exact(Stream stream,byte[] bytes,CancellationToken token)
        {int offset=0;while(offset<bytes.Length){int count=await stream.ReadAsync(bytes,offset,bytes.Length-offset,token).ConfigureAwait(false);if(count==0)throw new EndOfStreamException();offset+=count;}}
        internal async Task<object> Request(string operation,string session=null)
        {
            using(var pipe=new NamedPipeClientStream(".",state.Pipe,PipeDirection.InOut,PipeOptions.Asynchronous))using(var bounded=new CancellationTokenSource(5000))using(bounded.Token.Register(()=>pipe.Dispose())){
                await pipe.ConnectAsync(5000,bounded.Token).ConfigureAwait(false);byte[] bytes=Encoding.UTF8.GetBytes(Json.Write(new{generation=state.Generation,session=session,operation=operation,arguments=new{}})),header=BitConverter.GetBytes(bytes.Length);
                await pipe.WriteAsync(header,0,header.Length,bounded.Token).ConfigureAwait(false);await pipe.WriteAsync(bytes,0,bytes.Length,bounded.Token).ConfigureAwait(false);await pipe.FlushAsync(bounded.Token).ConfigureAwait(false);
                await Exact(pipe,header,bounded.Token).ConfigureAwait(false);int length=BitConverter.ToInt32(header,0);Assert(length>0&&length<16000,"Fictional broker returned an invalid error envelope");bytes=new byte[length];await Exact(pipe,bytes,bounded.Token).ConfigureAwait(false);return Json.Read<object>(Encoding.UTF8.GetString(bytes));
            }
        }
        public void Dispose(){host.Dispose();Assert(running.Wait(5000),"Fictional broker did not stop");}
    }

    // Every identity, record and encrypted value belongs to the test sandbox.
    // No production account, provider, credential store or native client is used.
    private sealed class Provider:IToolTunnelConnection
    {
        internal readonly TunnelTool Tool=new TunnelTool{Server="codex_apps",Name="fictional_provider.edit_item",Group="Fixture",ConnectorId="fictional-resume-provider",Description="Fictional mutation",ReadOnly=false,Schema=Json.Read<object>("{\"type\":\"object\",\"properties\":{\"item_id\":{\"type\":\"string\"},\"content\":{\"type\":\"string\"}}}")};
        internal int Inventories,Calls;
        internal Exception InventoryError,InvokeError;
        internal Func<CancellationToken,Task<TunnelTool[]>> InventoryHandler;
        internal Func<CancellationToken,Task<object>> InvokeHandler;
        internal Action BeforeInvoke;
        internal object Result=new{isError=false,structuredContent=new{receipt="fictional-resume-receipt"}};
        public Task<TunnelTool[]> Inventory(CancellationToken token)
        {
            Interlocked.Increment(ref Inventories);token.ThrowIfCancellationRequested();
            if(InventoryHandler!=null)return InventoryHandler(token);
            if(InventoryError!=null)throw InventoryError;
            return Task.FromResult(new[]{Tool});
        }
        public Task<object> Invoke(string server,string name,object arguments,CancellationToken token)
        {
            Interlocked.Increment(ref Calls);if(BeforeInvoke!=null)BeforeInvoke();
            if(InvokeError!=null)throw InvokeError;
            return InvokeHandler==null?Task.FromResult(Result):InvokeHandler(token);
        }
        public void Dispose(){}
    }
    private sealed class Fixture
    {
        internal readonly RelayStore Store;
        internal readonly Provider Native=new Provider();
        internal readonly TunnelOwner Owner;
        internal readonly RelaySession Session;
        internal readonly TunnelGrant Grant;
        internal readonly ToolTunnel Tunnel;
        internal bool SourceValid=true;
        internal Fixture(string root,bool global=false)
        {
            string folder=Path.Combine(root,"tool-resume-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            Store=new RelayStore(folder);Owner=new TunnelOwner{Id="fictional-owner",Name="Fictional owner",Home=Path.Combine(folder,"owner"),Account="fictional-owner-account"};
            Session=new RelaySession{Home=Path.Combine(folder,"source"),Account="fictional-source-account",Thread="fictional-source-chat",Channel="fictional-source-channel"};
            Tunnel=new ToolTunnel(Store,id=>Owner,owner=>Native,session=>{if(!SourceValid)throw new InvalidOperationException("Fictional source identity changed");},()=>new[]{Owner});
            Grant=new TunnelGrant{Id=Guid.NewGuid().ToString("N"),Instance=Owner.Id,Name="Fictional same-ID resume",Enabled=true,ResourceField="item_id",ResourceValue="item-1",Tools=new List<TunnelTool>{Native.Tool},Sources=new Dictionary<string,string>{{Session.Home,Session.Account}}};
            Tunnel.SaveGrant(Grant);
            if(global){ToolAccessPolicy.Save(Store,true,ToolAccessPolicy.Read(Store).Revision);string share=Json.Str(Json.Get(RelayEngine.Rows(Json.Read<object>(Json.Write(Tunnel.List(Session)))).Single(),"id"));Grant=Tunnel.Authorize(Session,share);}
        }
        internal object Arguments(string content="fictional content")
        {return new Dictionary<string,object>{{"item_id","item-1"},{"content",content}};}
        internal Task<TunnelCall> Invoke(string id,object arguments=null,CancellationToken token=default(CancellationToken))
        {return Tunnel.Invoke(Session,id,Grant.Id,Native.Tool.Server,Native.Tool.Name,arguments??Arguments(),token);}
        internal Task<TunnelCall> Resume(string id,string expectedUpdated,object arguments=null,CancellationToken token=default(CancellationToken))
        {return Tunnel.Resume(Session,id,Grant.Id,Native.Tool.Server,Native.Tool.Name,arguments??Arguments(),expectedUpdated,token);}
        internal TunnelCall Stored(string id){return Store.ReadRecord<TunnelCall>("tool-call-"+id+".dpapi");}
        internal void Save(TunnelCall call){Store.WriteRecord("tool-call-"+call.Id+".dpapi",call);}
        internal TunnelCall Legacy(string code="rpc--32603",bool brokerWrapper=false)
        {
            string id=Guid.NewGuid().ToString("N"),error=new HeadlessRpcException(code,null,false).Message;
            var call=new TunnelCall{Id=id,Grant=Grant.Id,GrantName=Grant.Name,Instance=Owner.Id,Revision=Grant.Revision,SourceHome=Session.Home,SourceAccount=Session.Account,SourceThread=Session.Thread,Tool=Native.Tool.Server+"/"+Native.Tool.Name,Fingerprint=ToolTunnel.Hash(ToolPayloadLimits.ReadRequest<object>(ToolPayloadLimits.WriteRequest(new{grantId=Grant.Id,server=Native.Tool.Server,name=Native.Tool.Name,args=Arguments()}))),State="blocked",Error=brokerWrapper?"Le moteur d'outils a refusé l'opération : "+error:error,Created="2026-01-02T03:04:05.0000000Z",Updated="2026-01-02T03:04:06.0000000Z"};
            Save(call);return call;
        }
    }
    private static HeadlessRpcException InventoryFailure(string code="rpc--32603")
    {return new HeadlessRpcException(code,"mcpServerStatus/list",true,"fictional-inventory-timeout");}
    private static void SameReceipt(TunnelCall before,TunnelCall after)
    {Assert(after.Id==before.Id&&after.Created==before.Created&&after.Fingerprint==before.Fingerprint,"Resume replaced the operation identity or original creation time");}
    private static void WriteAhead(Fixture fixture,string id,int count)
    {
        var stored=fixture.Stored(id);
        Assert(stored.State=="executing"&&stored.Phase=="provider"&&stored.BusinessRequestMayHaveBeenSent==true,"Business dispatch began before its durable write-ahead marker");
        Assert(stored.NativeRequestMayHaveBeenSent==null,"A native sent flag was invented before native evidence existed");
        Assert(stored.AttemptCount==count&&stored.AttemptedUtc!=null&&stored.AttemptedUtc.Length>0&&stored.AttemptedUtc.Length<=8,"Attempt metadata was not durable before provider dispatch");
        Assert(stored.Result==null&&!stored.HasResult,"Write-ahead record contained a result before the provider returned");
    }
    internal static void RunAll(Action<string,Action> check,string root)
    {
        check("MCP resume requires boolean authorization before resolving any private session",()=>{
            var f=new Fixture(root);int resolutions=0;
            var mcp=new RelayMcp(f.Store,f.Session.Home,null,key=>{Interlocked.Increment(ref resolutions);throw new InvalidOperationException("Fictional resolver positive control");});
            var initialized=mcp.Handle(Json.Read<object>(Json.Write(new{jsonrpc="2.0",id=1,method="initialize",@params=new{protocolVersion="2025-11-25",capabilities=new{},clientInfo=new{name="fictional-resume-test",version="1"}}})),CancellationToken.None).GetAwaiter().GetResult();
            initialized=Json.Read<object>(Json.Write(initialized));Assert(Json.Get(initialized,"result")!=null,"Fictional MCP initialization failed");int sequence=1;
            foreach(string flag in new[]{"missing","false","string-true","true"}){
                var arguments=new Dictionary<string,object>{{"session","fictional-private-session"},{"id",new string('a',32)},{"share",f.Grant.Id},{"server",f.Native.Tool.Server},{"tool",f.Native.Tool.Name},{"arguments",f.Arguments()},{"expectedUpdated","2026-01-02T03:04:06.0000000Z"}};
                if(flag!="missing")arguments["explicitResume"]=flag=="string-true"?(object)"true":flag=="true";
                var response=mcp.Handle(Json.Read<object>(Json.Write(new{jsonrpc="2.0",id=++sequence,method="tools/call",@params=new{name="resume_shared_tool",arguments=arguments}})),CancellationToken.None).GetAwaiter().GetResult();
                response=Json.Read<object>(Json.Write(response));Assert(Object.Equals(Json.Get(Json.Get(response,"result"),"isError"),true),"Unapproved resume was not returned as a tool error");
                Assert(resolutions==(flag=="true"?1:0)&&f.Native.Calls==0,"Resume resolved a private session before boolean authorization or reached a provider");
            }
        });
        check("native structured error categories preserve preflight provenance without exporting raw errors",()=>{
            const string secret="fictional-raw-native-error-never-export";
            var categories=new Dictionary<string,string[]>{{"approval",new[]{"approval","approval_required","interaction_required","user_input_required"}},{"authentication",new[]{"authentication","authentication_required","authentication_error","authentication_failed","unauthorized","unauthenticated","invalid_api_key","invalid_token","token_expired","expired_token","login_required"}},{"permission",new[]{"permission","permission_denied","permission_error","forbidden","insufficient_permissions","access_denied"}}};
            foreach(var category in categories)foreach(string marker in category.Value){
                var error=NativeFailure(new{code=-32603,message=secret,data=new{code=marker,private_result=secret}});
                Assert(error.Code=="rpc--32603"&&error.Method=="mcpServerStatus/list"&&error.RequestMayHaveBeenSent&&error.Category==category.Key,"A structured native denial lost its code method or exact category: "+marker);
                Assert(!(error.Message+(error.Diagnostic??"")+error.Category).Contains(secret),"Native error message or data was exported");
            }
            foreach(string field in new[]{"code","type","kind","category","reason"}){
                var data=new Dictionary<string,object>{{field,"approval_required"},{"private_result",secret}};Assert(NativeFailure(new{code=-32603,message=secret,data=data}).Category=="approval","A supported structured category field was ignored: "+field);
            }
            foreach(string field in new[]{"code","type","category"}){
                var nested=new Dictionary<string,object>{{field,"permission_denied"},{"private_result",secret}};Assert(NativeFailure(new{code=-32603,message=secret,data=new{error=nested}}).Category=="permission","A supported nested native category field was ignored: "+field);
            }
            Assert(NativeFailure(new{code="approval_required",message=secret}).Category=="approval","A structured string error code lost its category");
        });
        check("generic RPC internal errors remain unknown despite message words or approximate markers",()=>{
            const string message="approval_required authentication_required permission_denied fictional-private-error";
            foreach(object data in new object[]{null,new{code="AUTHENTICATION_REQUIRED"},new{type="approval_required_suffix"},new{private_text="permission_denied"},new{error=new{message="approval_required"}}}){
                var error=NativeFailure(new{code=-32603,message=message,data=data});
                Assert(error.Code=="rpc--32603"&&error.Method=="mcpServerStatus/list"&&error.Category=="unknown"&&!error.Message.Contains("fictional-private-error"),"Generic internal error was guessed from a message or untrusted field");
            }
        });
        check("only exact known native approval messages are classified without exporting their text",()=>{
            foreach(string message in new[]{"MCP tool call requires approval, but approval policy is never","User interaction is required. No approval or credentials were supplied by the background client.","The explicit user response was not available. No approval was supplied."}){
                var exact=NativeFailure(new{code=-32603,message=message});Assert(exact.Category=="approval"&&!exact.Message.Contains(message),"An exact native approval denial was lost or its text was exported");
                foreach(string altered in new[]{"prefix "+message,message+" fictional-private-suffix"})Assert(NativeFailure(new{code=-32603,message=altered}).Category=="unknown","Approximate approval message matching exposed or misclassified extra private text");
            }
        });
        check("broker IPC preserves typed inventory failures and exports no interaction identifiers",()=>{
            const string secret="fictional-private-interaction-id";
            foreach(string category in new[]{"unknown","approval","authentication","permission","interaction"}){
                Exception failure=category=="interaction"?(Exception)new HeadlessInteractionException(secret,"item/tool/requestUserInput",secret):new HeadlessRpcException("rpc--32603","mcpServerStatus/list",true,"fixture-inventory",category);
                using(var broker=new ErrorBroker(root,failure)){
                    var opened=broker.Request("open").GetAwaiter().GetResult();string session=Json.Str(Json.Get(opened,"result"));Assert(Object.Equals(Json.Get(opened,"ok"),true)&&session.Length==32,"Fictional broker did not open its local session");
                    var response=broker.Request("inventory",session).GetAwaiter().GetResult();var typed=ToolTunnelBroker.Failure(response) as HeadlessRpcException;
                    Assert(!Object.Equals(Json.Get(response,"ok"),true)&&typed!=null&&typed.RequestMayHaveBeenSent&&typed.Category==(category=="interaction"?"approval":category),"Broker discarded typed sent evidence or denial category");
                    if(category!="interaction")Assert(typed.Code=="rpc--32603"&&typed.Method=="mcpServerStatus/list"&&typed.Diagnostic=="fixture-inventory","Broker discarded the native preflight method code or safe diagnostic");
                    else Assert(typed.Code=="interaction-required","Broker changed a native interaction refusal into an unknown technical failure");
                    Assert(!Json.Write(response).Contains(secret)&&!(typed.Message+(typed.Diagnostic??"")).Contains(secret)&&broker.Native.BusinessCalls==0,"Broker exported a private interaction identifier or dispatched a business method");
                    broker.Request("close",session).GetAwaiter().GetResult();
                }
            }
        });
        check("broker error decoding is conservative and ignores untrusted metadata",()=>{
            var absent=ToolTunnelBroker.Failure(Json.Read<object>("{\"ok\":false,\"errorCode\":\"rpc--32603\",\"errorMethod\":\"mcpServerStatus/list\",\"errorCategory\":\"unknown\"}")) as HeadlessRpcException;
            Assert(absent!=null&&absent.RequestMayHaveBeenSent&&absent.Method=="mcpServerStatus/list"&&absent.Category=="unknown","Missing native sent evidence was treated as not sent");
            const string secret="fictional-private-raw-error";var response=new{ok=false,error=secret,errorCode="rpc--32603",errorSent=false,errorMethod="private/unrecognized-method",errorDiagnostic="private\n"+secret,errorCategory=secret};
            var sanitized=ToolTunnelBroker.Failure(Json.Read<object>(Json.Write(response))) as HeadlessRpcException;
            Assert(sanitized!=null&&!sanitized.RequestMayHaveBeenSent&&sanitized.Method==null&&sanitized.Diagnostic==null&&sanitized.Category=="unknown"&&!sanitized.Message.Contains(secret),"Broker trusted arbitrary method category diagnostic or raw native error text");
        });
        check("same-ID resume recognizes only the four exact legacy inventory failures",()=>{
            foreach(string code in new[]{"rpc--32603","timeout"})foreach(bool wrapper in new[]{false,true}){
                var f=new Fixture(root);var old=f.Legacy(code,wrapper);f.Native.BeforeInvoke=()=>WriteAhead(f,old.Id,2);
                var call=f.Resume(old.Id,old.Updated).GetAwaiter().GetResult();SameReceipt(old,call);
                Assert(call.State=="completed"&&f.Native.Calls==1&&call.AttemptCount==2,"An exact legacy preflight receipt did not resume once under the same ID");
            }
        });
        check("ordinary replay leaves a legacy blocked receipt untouched until explicit resume",()=>{
            var f=new Fixture(root);var old=f.Legacy();var replay=f.Invoke(old.Id).GetAwaiter().GetResult();
            Assert(replay.State=="blocked"&&replay.Updated==old.Updated&&f.Native.Inventories==0&&f.Native.Calls==0,"A blocked legacy operation was retried without explicit resume");
        });
        check("new inventory failures record business not sent and preserve safe native evidence",()=>{
            foreach(string code in new[]{"rpc--32603","timeout"}){
                var f=new Fixture(root);f.Native.InventoryError=InventoryFailure(code);string id=Guid.NewGuid().ToString("N");var blocked=f.Invoke(id).GetAwaiter().GetResult();
                Assert(blocked.State=="blocked"&&blocked.Phase=="inventory"&&blocked.BusinessRequestMayHaveBeenSent==false&&blocked.NativeRequestMayHaveBeenSent==true&&blocked.FailureCode==code&&blocked.FailureMethod=="mcpServerStatus/list"&&blocked.AttemptCount==1&&f.Native.Calls==0,"Inventory failure lost its preflight provenance or became an uncertain business write");
                f.Native.InventoryError=null;f.Native.BeforeInvoke=()=>WriteAhead(f,id,2);var done=f.Resume(id,blocked.Updated).GetAwaiter().GetResult();SameReceipt(blocked,done);
                Assert(done.State=="completed"&&f.Native.Calls==1,"Typed preflight failure could not resume under its original ID");
            }
        });
        check("failed explicit preflight remains blocked and can be explicitly resumed again",()=>{
            var f=new Fixture(root);var old=f.Legacy();f.Native.InventoryError=InventoryFailure("timeout");
            var blocked=f.Resume(old.Id,old.Updated).GetAwaiter().GetResult();SameReceipt(old,blocked);
            Assert(blocked.State=="blocked"&&blocked.BusinessRequestMayHaveBeenSent==false&&blocked.AttemptCount==2&&f.Native.Calls==0,"A failed resume preflight became uncertain or dispatched a business request");
            f.Native.InventoryError=null;var done=f.Resume(old.Id,blocked.Updated).GetAwaiter().GetResult();SameReceipt(old,done);
            Assert(done.State=="completed"&&done.AttemptCount==3&&f.Native.Calls==1,"The next explicit resume was lost or counted as another operation");
        });
        check("concurrent explicit resumes admit one business dispatch for one durable ID",()=>{
            var f=new Fixture(root);var old=f.Legacy();var entered=new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);var release=new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Native.InvokeHandler=token=>{WriteAhead(f,old.Id,2);entered.TrySetResult(null);return release.Task;};
            using(var start=new ManualResetEventSlim()){
                var attempts=Enumerable.Range(0,16).Select(n=>Task.Run(async()=>{start.Wait();try{return (await f.Resume(old.Id,old.Updated).ConfigureAwait(false)).State;}catch(InvalidOperationException){return "refused";}})).ToArray();
                try{start.Set();Assert(entered.Task.Wait(5000)&&f.Native.Calls==1,"No resume reached the provider or multiple resumes entered it");}
                finally{release.TrySetResult(new{isError=false,structuredContent=new{receipt="fictional-once"}});}
                Assert(Task.WaitAll(attempts,10000)&&attempts.Any(t=>t.Result=="completed")&&attempts.All(t=>t.Result=="completed"||t.Result=="refused")&&f.Native.Calls==1,"Concurrent resume duplicated or lost the admitted operation");
            }
            Assert(f.Stored(old.Id).AttemptCount==2,"Losing concurrent resumes created extra provider attempts");
        });
        check("resume and ordinary admission retry share the operation lease",()=>{
            var f=new Fixture(root);f.Native.InventoryError=new HeadlessRpcException("engine-busy",null,false);string id=Guid.NewGuid().ToString("N");var blocked=f.Invoke(id).GetAwaiter().GetResult();
            Assert(blocked.State=="blocked"&&blocked.AdmissionRetryable&&f.Native.Calls==0,"Fixture did not produce a not-sent admission");
            var entered=new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);var release=new TaskCompletionSource<TunnelTool[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Native.InventoryError=null;f.Native.InventoryHandler=token=>{entered.TrySetResult(null);return release.Task;};var invoke=f.Invoke(id);Assert(entered.Task.Wait(5000),"Ordinary retry did not hold its inventory lease");
            var resume=Task.Run(()=>{try{f.Resume(id,blocked.Updated).GetAwaiter().GetResult();return false;}catch(InvalidOperationException){return true;}});
            try{Assert(!resume.Wait(150),"Resume bypassed the lease held by ordinary invocation");}
            finally{release.TrySetResult(new[]{f.Native.Tool});}
            Assert(invoke.Wait(5000)&&invoke.Result.State=="completed"&&resume.Wait(5000)&&resume.Result&&f.Native.Calls==1,"Invoke and resume did not serialize one operation");
        });
        check("resume requires an exact updated fence before creating a new attempt",()=>{
            foreach(string fence in new[]{null,"","2026-01-02T03:04:06Z","2026-01-02T03:04:07.0000000Z"}){
                var f=new Fixture(root);var old=f.Legacy();Refused(()=>f.Resume(old.Id,fence).GetAwaiter().GetResult());
                Assert(f.Stored(old.Id).Updated==old.Updated&&f.Native.Inventories==0&&f.Native.Calls==0,"An invalid or normalized fence changed the operation");
            }
        });
        check("resume never creates a missing operation and accepts canonical argument ordering",()=>{
            var f=new Fixture(root);string missing=Guid.NewGuid().ToString("N");Refused(()=>f.Resume(missing,"2026-01-02T03:04:06.0000000Z").GetAwaiter().GetResult());
            Assert(f.Stored(missing).Id==null&&f.Native.Calls==0,"Resume created an operation that had never existed");
            var old=f.Legacy();var reordered=new Dictionary<string,object>{{"content","fictional content"},{"item_id","item-1"}};var done=f.Resume(old.Id,old.Updated,reordered).GetAwaiter().GetResult();SameReceipt(old,done);
            Assert(done.State=="completed"&&f.Native.Calls==1,"Equivalent JSON object ordering changed the original operation identity");
        });
        check("resume refuses changed arguments grant revisions tools and source identities",()=>{
            foreach(string change in new[]{"arguments","revision","grant","server","tool","source-home","source-account","source-chat","source-verifier"}){
                var f=new Fixture(root);var old=f.Legacy();object args=f.Arguments();string grant=f.Grant.Id,server=f.Native.Tool.Server,name=f.Native.Tool.Name;
                if(change=="arguments")args=f.Arguments("different payload");
                if(change=="revision")f.Tunnel.SaveGrant(f.Grant);
                if(change=="grant"){var next=new TunnelGrant{Id=Guid.NewGuid().ToString("N"),Instance=f.Owner.Id,Name="Another fictional grant",Enabled=true,ResourceField="item_id",ResourceValue="item-1",Tools=new List<TunnelTool>{f.Native.Tool},Sources=new Dictionary<string,string>{{f.Session.Home,f.Session.Account}}};f.Tunnel.SaveGrant(next);grant=next.Id;}
                if(change=="server")server="another-provider";if(change=="tool")name="fictional_provider.other_action";
                if(change=="source-home")f.Session.Home=Path.Combine(f.Store.Root,"other-source");if(change=="source-account")f.Session.Account="other-source-account";if(change=="source-chat")f.Session.Thread="other-source-chat";if(change=="source-verifier")f.SourceValid=false;
                Refused(()=>f.Tunnel.Resume(f.Session,old.Id,grant,server,name,args,old.Updated,CancellationToken.None).GetAwaiter().GetResult());
                Assert(f.Native.Calls==0,"Changed identity or arguments reached the provider: "+change);
            }
        });
        check("resume revalidates owner account home and instance before business dispatch",()=>{
            foreach(string change in new[]{"account","home","instance"}){
                var f=new Fixture(root);var old=f.Legacy();if(change=="account")f.Owner.Account="changed-owner-account";if(change=="home")f.Owner.Home=Path.Combine(f.Store.Root,"other-owner");if(change=="instance")f.Owner.Id="other-owner";
                try{var call=f.Resume(old.Id,old.Updated).GetAwaiter().GetResult();Assert(call.State=="blocked","Owner drift was accepted");}catch(InvalidOperationException){}
                Assert(f.Native.Calls==0,"Owner drift reached the provider: "+change);
            }
        });
        check("global same-ID resume preserves the original grant and fences policy and owner changes",()=>{
            var current=new Fixture(root,true);var old=current.Legacy();var done=current.Resume(old.Id,old.Updated).GetAwaiter().GetResult();SameReceipt(old,done);
            Assert(done.State=="completed"&&done.Grant==old.Grant&&current.Native.Calls==1,"Global resume changed the original owner grant or operation ID");
            foreach(string change in new[]{"revision","owner-account","owner-home","owner-instance"}){
                var f=new Fixture(root,true);var blocked=f.Legacy();
                if(change=="revision"){var disabled=ToolAccessPolicy.Save(f.Store,false,ToolAccessPolicy.Read(f.Store).Revision);ToolAccessPolicy.Save(f.Store,true,disabled.Revision);}
                if(change=="owner-account")f.Owner.Account="different-global-owner";if(change=="owner-home")f.Owner.Home=Path.Combine(f.Store.Root,"other-global-owner");if(change=="owner-instance")f.Owner.Id="other-global-instance";
                Refused(()=>f.Resume(blocked.Id,blocked.Updated).GetAwaiter().GetResult());Assert(f.Native.Calls==0,"Global authorization drift reached a business provider: "+change);
            }
        });
        check("terminal receipts reject resume while ordinary completed replay stays idempotent",()=>{
            foreach(string state in new[]{"executing","uncertain","completed","tool_error"}){
                var f=new Fixture(root);var old=f.Legacy();old.State=state;f.Save(old);Refused(()=>f.Resume(old.Id,old.Updated).GetAwaiter().GetResult());
                Assert(f.Stored(old.Id).State==state&&f.Native.Inventories==0&&f.Native.Calls==0,"Terminal receipt resumed or changed: "+state);
                if(state=="completed")Assert(f.Invoke(old.Id).GetAwaiter().GetResult().State=="completed"&&f.Native.Calls==0,"Ordinary completed replay invoked a provider");
            }
        });
        check("resume never accepts approval interaction auth permission identity or contract denials",()=>{
            foreach(string category in new[]{"approval","interaction","authentication","permission","identity","contract"}){
                var f=new Fixture(root);var old=f.Legacy();old.BusinessRequestMayHaveBeenSent=false;old.Phase="inventory";old.FailureKind="native";old.FailureCode="rpc--32603";old.FailureMethod="mcpServerStatus/list";old.FailureCategory=category;f.Save(old);
                Refused(()=>f.Resume(old.Id,old.Updated).GetAwaiter().GetResult());Assert(f.Native.Inventories==0&&f.Native.Calls==0,"A known denial was upgraded to a retryable technical failure: "+category);
            }
            foreach(Exception error in new Exception[]{new TunnelInteractionException(),new RelayPermissionException("Fictional permission denial"),new HeadlessInteractionException("fictional-request","item/approval","fictional-chat"),new HeadlessRpcException("identity",null,false),new HeadlessRpcException("server-identity","account/read",false),new HeadlessRpcException("authentication-required",null,false),new HeadlessRpcException("permission-denied",null,false),new HeadlessRpcException("approval-required",null,false)}){
                var f=new Fixture(root);f.Native.InventoryError=error;var blocked=f.Invoke(Guid.NewGuid().ToString("N")).GetAwaiter().GetResult();Refused(()=>f.Resume(blocked.Id,blocked.Updated).GetAwaiter().GetResult());Assert(f.Native.Calls==0,"A fresh native denial was resumed");
            }
            foreach(var category in new Dictionary<string,string>{{"approval","approval_required"},{"authentication","authentication_required"},{"permission","permission_denied"}}){
                var f=new Fixture(root);f.Native.InventoryError=NativeFailure(new{code=-32603,message="fictional-private-denial",data=new{code=category.Value}});var blocked=f.Invoke(Guid.NewGuid().ToString("N")).GetAwaiter().GetResult();
                Assert(blocked.FailureCode=="rpc--32603"&&blocked.FailureCategory==category.Key&&blocked.BusinessRequestMayHaveBeenSent==false,"A structured native denial lost its category before durable admission");
                Refused(()=>f.Resume(blocked.Id,blocked.Updated).GetAwaiter().GetResult());Assert(f.Native.Calls==0,"A structured native denial was reclassified as a technical preflight");
            }
        });
        check("legacy recognition refuses approximate errors prior results and contract evidence",()=>{
            foreach(string change in new[]{"suffix","prefix","other-code","contract","result-flag","business-sent","validation-phase"}){
                var f=new Fixture(root);var old=f.Legacy();if(change=="suffix")old.Error+=" extra details";if(change=="prefix")old.Error="Something failed: "+old.Error;if(change=="other-code")old.Error=new HeadlessRpcException("rpc--32000",null,false).Message;if(change=="contract")old.ContractStatus="breaking";if(change=="result-flag")old.HasResult=true;if(change=="business-sent")old.BusinessRequestMayHaveBeenSent=true;if(change=="validation-phase")old.Phase="validation";f.Save(old);
                Refused(()=>f.Resume(old.Id,old.Updated).GetAwaiter().GetResult());Assert(f.Native.Inventories==0&&f.Native.Calls==0,"Unsafe legacy receipt was treated as known preflight: "+change);
            }
        });
        check("a live contract denial after resume remains blocked and cannot resume again",()=>{
            var f=new Fixture(root);var old=f.Legacy();f.Native.Tool.ConnectorId="different-fictional-provider";
            var blocked=f.Resume(old.Id,old.Updated).GetAwaiter().GetResult();Assert(blocked.State=="blocked"&&blocked.ContractStatus=="breaking"&&blocked.BusinessRequestMayHaveBeenSent==false&&f.Native.Calls==0,"A changed native contract reached the provider");
            Refused(()=>f.Resume(old.Id,blocked.Updated).GetAwaiter().GetResult());Assert(f.Native.Calls==0,"A contract denial was retried as a technical inventory failure");
        });
        check("provider exceptions after write-ahead stay uncertain and can never resume",()=>{
            foreach(Exception error in new Exception[]{new IOException("Fictional response lost after mutation"),new HeadlessRpcException("timeout","mcpServer/tool/call",true),new TunnelInteractionException()}){
                var f=new Fixture(root);var old=f.Legacy();f.Native.BeforeInvoke=()=>WriteAhead(f,old.Id,2);f.Native.InvokeError=error;
                var uncertain=f.Resume(old.Id,old.Updated).GetAwaiter().GetResult();Assert(uncertain.State=="uncertain"&&uncertain.BusinessRequestMayHaveBeenSent==true&&f.Native.Calls==1,"A dispatched provider write was mislabeled as a safe preflight failure");
                f.Native.InvokeError=null;Refused(()=>f.Resume(old.Id,uncertain.Updated).GetAwaiter().GetResult());Assert(f.Invoke(old.Id).GetAwaiter().GetResult().State=="uncertain"&&f.Native.Calls==1,"An uncertain provider write was dispatched again");
            }
        });
        check("resume attempt audit is bounded contains timestamps only and preserves creation",()=>{
            var f=new Fixture(root);var old=f.Legacy();var current=old;f.Native.InventoryError=InventoryFailure("timeout");
            for(int n=0;n<10;n++){current=f.Resume(old.Id,current.Updated).GetAwaiter().GetResult();SameReceipt(old,current);Assert(current.State=="blocked"&&current.AttemptCount==n+2&&current.AttemptedUtc.Length<=8,"Attempt history grew without bounds or lost its total count");}
            Assert(current.AttemptedUtc.Length==8&&current.AttemptedUtc.All(t=>{DateTime value;return DateTime.TryParse(t,out value);})&&f.Native.Calls==0,"Attempt history retained arguments or non-timestamp values");
            current.AttemptCount=1000;f.Save(current);Refused(()=>f.Resume(current.Id,current.Updated).GetAwaiter().GetResult());Assert(f.Native.Calls==0,"Attempt cap permitted another business dispatch");
        });
        check("resumed sensitive results are ephemeral once and redacted from durable replay",()=>{
            const string secret="fictional-resume-secret-never-sent";var f=new Fixture(root);var old=f.Legacy();f.Native.Result=Json.Read<object>("{\"isError\":false,\"structuredContent\":{\"token\":\""+secret+"\",\"id\":\"fictional-item\"},\"content\":[{\"type\":\"text\",\"text\":\"{\\\"token\\\":\\\""+secret+"\\\"}\"}]}");
            var done=f.Resume(old.Id,old.Updated).GetAwaiter().GetResult();Assert(done.State=="completed"&&done.SensitiveResult&&Json.Write(ToolTunnel.Reply(done)).Contains(secret),"The first resumed response lost its ephemeral value");
            Assert(!Json.Write(f.Tunnel.Read(f.Session,done.Id)).Contains(secret)&&!Json.Write(ToolTunnel.Reply(f.Invoke(done.Id).GetAwaiter().GetResult())).Contains(secret),"A secret was available from durable read or replay");
            foreach(string path in Directory.EnumerateFiles(f.Store.Root,"tool-*.dpapi"))Assert(!Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains(secret),"A resumed secret was written as plaintext");
            Refused(()=>f.Resume(done.Id,done.Updated).GetAwaiter().GetResult());Assert(f.Native.Calls==1,"A consumed sensitive operation was dispatched again");
        });
    }
}
