using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Creezio.Switcher;

internal static class WorkReadContextTests
{
    private static object Obj(object value){return Json.Read<object>(Json.Write(value));}
    private static string Text(object value,string field){return Json.Str(Json.Get(value,field));}
    private static void Assert(bool value,string message){if(!value)throw new Exception(message);}
    private static void Refused(Action action){try{action();}catch(InvalidOperationException){return;}catch(IOException){return;}throw new Exception("Expected context refusal");}

    private sealed class Invocation
    {
        internal string Method,Account,Home;
        internal object Arguments;
    }

    private sealed class Fixture
    {
        internal readonly RelayStore Store;
        internal readonly WorkConversationOwner Owner;
        internal readonly WorkReadContexts Service;
        internal readonly List<Invocation> Calls=new List<Invocation>();
        internal readonly List<Fake> Connections=new List<Fake>();
        internal readonly string ThreadId=Guid.NewGuid().ToString();
        internal readonly string HooksText="{\"hooks\":{\"session-start\":[\"PRIVATE-FIXTURE-HOOK\"]}}";
        internal readonly string ConfigText="model = 'fixture-model'\n[hooks]\nfixture = true\n";
        internal bool Authorized=true,EmitStarted=true,ThrowStart,ThrowArchive,ArchiveAppliedBeforeFailure,NativeArchived,HasTurns,HasGoal,WrongThread,MissingTurns,MissingGoal,ExposeArchivedFlag=true;
        internal string Sandbox="readOnly",Approval="never",NativeCwd,EventThreadId,NativeStatus="idle",NativePath;
        internal Action<Invocation> DuringCall=null;

        internal Fixture(string root)
        {
            Store=new RelayStore(Path.Combine(root,"wrc-"+Guid.NewGuid().ToString("N").Substring(0,12)));
            Owner=new WorkConversationOwner{Id="owner",Name="Syntonomy",Account="owner-account",Home=Path.Combine(Store.Root,"owner-home"),DesktopPid=101,DesktopStarted=1001,AnchorThreadId=null};
            Directory.CreateDirectory(Owner.Home);File.WriteAllText(Path.Combine(Owner.Home,"hooks.json"),HooksText);File.WriteAllText(Path.Combine(Owner.Home,"config.toml"),ConfigText);
            Service=new WorkReadContexts(Store,new WorkReadContextDependencies{Connect=(owner,token)=>{token.ThrowIfCancellationRequested();var fake=new Fake(this,owner);Connections.Add(fake);return fake;}});
        }
        internal void Verify(){if(!Authorized)throw new InvalidOperationException("Source, policy or owner authorization changed");}
        internal string Ensure(CancellationToken token=default(CancellationToken)){return Service.Ensure(Owner,Verify,token).GetAwaiter().GetResult();}
        internal string Adopt(string thread=null){return Service.AdoptVerifiedContext(Owner,thread??ThreadId,Verify,CancellationToken.None).GetAwaiter().GetResult();}
        internal WorkReadContextRecord Record(){return Store.ReadRecord<WorkReadContextRecord>(WorkReadContexts.RecordName(Owner));}
        internal void Save(WorkReadContextRecord record){Store.WriteRecord(WorkReadContexts.RecordName(Owner),record);}
        internal int Count(string method){return Calls.Count(c=>c.Method==method);}
        internal void NoModelOrConfigurationMutation()
        {
            Assert(Calls.All(c=>new[]{"thread/start","thread/read","thread/goal/get","thread/archive"}.Contains(c.Method)),"An unsupported native operation or model turn was sent");
            Assert(File.ReadAllText(Path.Combine(Owner.Home,"hooks.json"))==HooksText&&File.ReadAllText(Path.Combine(Owner.Home,"config.toml"))==ConfigText,"User hooks or profile configuration was changed");
            Assert(Connections.All(c=>c.Disposed&&c.RequestHandler==null),"A technical SDK connection was left running or native requests were auto-handled");
        }

        internal sealed class Fake:IHeadlessRpc
        {
            private readonly Fixture fixture;
            private readonly string account,home;
            private Action<string,object> notify;
            internal bool Disposed;
            internal Fake(Fixture value,WorkConversationOwner owner){fixture=value;account=owner.Account;home=owner.Home;}
            public Func<string,object,CancellationToken,Task<object>> RequestHandler{get;set;}
            public int ProcessId{get{return 0;}}
            public long ProcessStartedTicks{get{return 0;}}
            public event Action<string,object> Notification{add{notify+=value;}remove{notify-=value;}}
            public event Action<HeadlessInteractionException> InteractionRequired{add{}remove{}}
            public Task<object> Call(string method,object arguments,CancellationToken token)
            {
                if(Disposed)throw new ObjectDisposedException("fake-work-context");token.ThrowIfCancellationRequested();
                var call=new Invocation{Method=method,Account=account,Home=home,Arguments=Obj(arguments)};fixture.Calls.Add(call);
                if(!new[]{"thread/start","thread/read","thread/goal/get","thread/archive"}.Contains(method))throw new Exception("An unsupported native operation was attempted: "+method);
                if(fixture.DuringCall!=null)fixture.DuringCall(call);
                if(method=="thread/start"){
                    if(fixture.EmitStarted&&notify!=null)notify("thread/started",Obj(new{thread=new{id=fixture.EventThreadId??fixture.ThreadId,cwd=fixture.NativeCwd??home,turns=new object[0]}}));
                    if(fixture.ThrowStart)throw new IOException("Native start response lost");
                    return Task.FromResult(Obj(new{thread=new{id=fixture.ThreadId,cwd=fixture.NativeCwd??home,turns=new object[0]},cwd=fixture.NativeCwd??home,sandbox=new{type=fixture.Sandbox},approvalPolicy=fixture.Approval}));
                }
                if(method=="thread/read"){
                    var thread=new Dictionary<string,object>{{"id",fixture.WrongThread?Guid.NewGuid().ToString():fixture.ThreadId},{"cwd",fixture.NativeCwd??home},{"path",fixture.NativePath??Path.Combine(home,fixture.NativeArchived?"archived_sessions":"sessions","rollout-"+fixture.ThreadId+".jsonl")},{"status",new{type=fixture.NativeStatus}}};
                    if(fixture.ExposeArchivedFlag)thread["archived"]=fixture.NativeArchived;
                    if(!fixture.MissingTurns)thread["turns"]=fixture.HasTurns?new object[]{new{id="existing-turn",items=new object[0]}}:new object[0];
                    return Task.FromResult(Obj(new{thread=thread}));
                }
                if(method=="thread/goal/get")return Task.FromResult(fixture.MissingGoal?Obj(new{}):Obj(new{goal=fixture.HasGoal?(object)new{text="Existing user goal"}:null}));
                if(fixture.ThrowArchive){if(fixture.ArchiveAppliedBeforeFailure)fixture.NativeArchived=true;throw new IOException("Native archive response lost");}
                fixture.NativeArchived=true;return Task.FromResult(Obj(new{}));
            }
            public void Dispose(){Disposed=true;}
        }
    }

    internal static void RunAll(Action<string,Action> check,string root)
    {
        check("Work context creates one read-only zero-turn context, archives and disposes it before reuse",()=>{
            var f=new Fixture(root);bool pendingSeen=false;
            f.DuringCall=call=>{if(call.Method=="thread/start"){var record=f.Record();pendingSeen=record.State=="pending"&&!String.IsNullOrWhiteSpace(record.OperationId)&&String.IsNullOrEmpty(record.ThreadId)&&record.Account==f.Owner.Account&&RelayStore.SamePath(record.Home,f.Owner.Home);}};
            string first=f.Ensure();var saved=f.Record();Assert(first==f.ThreadId&&pendingSeen&&saved.State=="archived"&&saved.ThreadId==f.ThreadId&&saved.CreatedByHelper,"Pending admission or archived context was not confirmed");
            var start=f.Calls.Single(c=>c.Method=="thread/start").Arguments;
            Assert(Object.Equals(Json.Get(start,"ephemeral"),false)&&Text(start,"sandbox")=="read-only"&&Text(start,"approvalPolicy")=="never"&&!Json.Obj(start).ContainsKey("prompt")&&!Json.Obj(start).ContainsKey("input"),"Technical context can run a model turn or has broader permissions");
            Assert(f.Count("thread/start")==1&&f.Count("thread/read")>=1&&f.Count("thread/goal/get")>=1&&f.Count("thread/archive")==1&&f.Connections.Count==1,"Creation skipped zero-turn proof or cleanup");
            Assert(f.Service.Existing(f.Owner)==first&&f.Ensure()==first&&f.Count("thread/start")==1&&f.Connections.Count==1,"An archived context was recreated or restarted on reuse");
            Assert(!Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(f.Store.Root,WorkReadContexts.RecordName(f.Owner)))).Contains(f.ThreadId),"Context journal leaked its cleartext native ID");f.NoModelOrConfigurationMutation();
        });
        check("Work context cannot create or return a context after source or policy revocation",()=>{
            var f=new Fixture(root);f.Authorized=false;Refused(()=>f.Ensure());Assert(f.Calls.Count==0&&f.Connections.Count==0,"An unauthorized context was created");
            f.Authorized=true;f.Ensure();f.Authorized=false;Refused(()=>f.Ensure());Assert(f.Count("thread/start")==1,"Revoked reuse created another context");f.NoModelOrConfigurationMutation();
        });
        check("Work context persists uncertain start before failure and never infers or retries an unknown ID",()=>{
            var f=new Fixture(root);f.EmitStarted=false;f.ThrowStart=true;Refused(()=>f.Ensure());var record=f.Record();
            Assert(record.State=="uncertain"&&String.IsNullOrEmpty(record.ThreadId)&&f.Count("thread/start")==1,"Lost native start was not retained as an unknown outcome");
            f.ThrowStart=false;Refused(()=>f.Ensure());Assert(f.Count("thread/start")==1&&f.Count("thread/archive")==0&&f.Connections.Count==1,"Unknown start was retried, inferred or archived without proof");f.NoModelOrConfigurationMutation();
        });
        check("Work context captures a start notification and reconciles its exact ID without creating a duplicate",()=>{
            var f=new Fixture(root);f.ThrowStart=true;try{f.Ensure();}catch(InvalidOperationException){}catch(IOException){}
            Assert(f.Record().ThreadId==f.ThreadId&&f.Count("thread/start")==1,"The exact native creation notification was lost");
            f.ThrowStart=false;Assert(f.Ensure()==f.ThreadId&&f.Count("thread/start")==1&&f.Record().State=="archived","Known context was recreated instead of reconciled");f.NoModelOrConfigurationMutation();
        });
        check("Work context rejects conflicting native start identities without adopting a guessed context",()=>{
            var f=new Fixture(root);f.EventThreadId=Guid.NewGuid().ToString();Refused(()=>f.Ensure());int starts=f.Count("thread/start");Refused(()=>f.Ensure());
            Assert(starts==1&&f.Count("thread/start")==starts,"Conflicting start identities caused another context to be created");f.NoModelOrConfigurationMutation();
        });
        check("Work context never archives a context with turns, a goal or unverified identity",()=>{
            foreach(string invalid in new[]{"turns","goal","thread","missing-turns","missing-goal","active"}){
                var f=new Fixture(root);if(invalid=="turns")f.HasTurns=true;if(invalid=="goal")f.HasGoal=true;if(invalid=="thread")f.WrongThread=true;if(invalid=="missing-turns")f.MissingTurns=true;if(invalid=="missing-goal")f.MissingGoal=true;if(invalid=="active")f.NativeStatus="active";
                Refused(()=>f.Ensure());Assert(f.Count("thread/start")==1&&f.Count("thread/archive")==0,"An unverified or populated conversation was archived: "+invalid);f.NoModelOrConfigurationMutation();
            }
        });
        check("Work context invalid permissions or working directory cannot become a reusable anchor",()=>{
            foreach(string invalid in new[]{"sandbox","approval","cwd"}){
                var f=new Fixture(root);if(invalid=="sandbox")f.Sandbox="dangerFullAccess";if(invalid=="approval")f.Approval="on-request";if(invalid=="cwd")f.NativeCwd=Path.Combine(f.Store.Root,"wrong-workspace");
                Refused(()=>f.Ensure());Assert(f.Count("thread/start")==1,"Native start was retried after an invalid context");f.NoModelOrConfigurationMutation();
            }
        });
        check("Work context rechecks authorization before every native stage and rejects mid-call revocation",()=>{
            foreach(string stage in new[]{"thread/start","thread/read","thread/goal/get"}){
                var f=new Fixture(root);if(stage=="thread/start")f.EmitStarted=false;f.DuringCall=call=>{if(call.Method==stage)f.Authorized=false;};Refused(()=>f.Ensure());
                Assert(f.Calls.Last().Method==stage&&f.Count("thread/archive")==0,"A native stage was sent after authorization was revoked: "+stage);
                if(stage=="thread/start")Assert(f.Record().ThreadId==f.ThreadId,"Revocation after start lost the returned ID before it could be journaled");f.NoModelOrConfigurationMutation();
            }
        });
        check("Work context owner account or home changes cannot inherit an archived context record",()=>{
            foreach(string changed in new[]{"account","home"}){
                var f=new Fixture(root);f.Ensure();var other=new WorkConversationOwner{Id=f.Owner.Id,Name=f.Owner.Name,Account=changed=="account"?"another-account":f.Owner.Account,Home=changed=="home"?Path.Combine(f.Store.Root,"another-home"):f.Owner.Home,DesktopPid=f.Owner.DesktopPid,DesktopStarted=f.Owner.DesktopStarted,AnchorThreadId=null};
                string inherited=null;try{inherited=f.Service.Existing(other);}catch(InvalidOperationException){}
                Assert(inherited!=f.ThreadId,"A different owner identity inherited the old archived context");
                Assert(f.Calls.All(c=>c.Account==f.Owner.Account&&RelayStore.SamePath(c.Home,f.Owner.Home)),"A context was dispatched to another owner");f.NoModelOrConfigurationMutation();
            }
        });
        check("Work context archive response uncertainty reuses the known context without starting another",()=>{
            foreach(bool applied in new[]{false,true}){
                var f=new Fixture(root);f.ThrowArchive=true;f.ArchiveAppliedBeforeFailure=applied;Refused(()=>f.Ensure());Assert(f.Record().ThreadId==f.ThreadId&&f.Count("thread/start")==1,"Archive uncertainty lost the admitted context");
                f.ThrowArchive=false;Assert(f.Ensure()==f.ThreadId&&f.Count("thread/start")==1&&f.Record().State=="archived","Archive recovery started another native context");
                Assert(f.Count("thread/archive")== (applied?1:2)&&f.Count("thread/goal/get")== (applied?1:2),"An already archived context was queried for a goal or archived again");f.NoModelOrConfigurationMutation();
            }
        });
        check("Work context adoption verifies an already archived empty context without starting or rearchiving it",()=>{
            var f=new Fixture(root);f.NativeArchived=true;f.NativeStatus="notLoaded";f.HasGoal=true;Assert(f.Adopt()==f.ThreadId&&f.Service.Existing(f.Owner)==f.ThreadId&&!f.Record().CreatedByHelper,"Verified archived technical context was not adopted with its external origin retained");
            Assert(f.Count("thread/start")==0&&f.Count("thread/read")==1&&f.Count("thread/goal/get")==0&&f.Count("thread/archive")==0,"Adoption queried a goal, created a session or changed the archived context");
            Assert(f.Ensure()==f.ThreadId&&f.Count("thread/start")==0&&f.Connections.Count==1,"Adopted context was recreated on first reuse");f.NoModelOrConfigurationMutation();
        });
        check("Work context adoption refuses active, populated or wrong-profile native conversations",()=>{
            foreach(string invalid in new[]{"active","turns","missing-turns","cwd","id","wrong-archived-path"}){
                var f=new Fixture(root);f.NativeArchived=invalid!="active"&&invalid!="wrong-archived-path";if(invalid=="turns")f.HasTurns=true;if(invalid=="missing-turns")f.MissingTurns=true;if(invalid=="cwd")f.NativeCwd=Path.Combine(f.Store.Root,"another-profile");if(invalid=="id")f.WrongThread=true;if(invalid=="wrong-archived-path")f.NativePath=Path.Combine(f.Owner.Home,"archived_sessions","rollout-"+Guid.NewGuid().ToString()+".jsonl");
                Refused(()=>f.Adopt());Assert(f.Count("thread/start")==0&&f.Count("thread/archive")==0,"Invalid adoption created or archived another conversation: "+invalid);f.NoModelOrConfigurationMutation();
            }
        });
        check("Work context archived path metadata confirms only the exact native ID when no archive flag exists",()=>{
            var f=new Fixture(root);f.NativeArchived=true;f.ExposeArchivedFlag=false;f.NativeStatus="notLoaded";Assert(f.Adopt()==f.ThreadId&&f.Count("thread/goal/get")==0&&f.Count("thread/archive")==0,"Exact archived path metadata was not accepted without a goal query or mutation");f.NoModelOrConfigurationMutation();
        });
        check("Work context cancellation before admission sends no native request",()=>{
            var f=new Fixture(root);using(var stop=new CancellationTokenSource()){stop.Cancel();try{f.Ensure(stop.Token);throw new Exception("Expected cancellation");}catch(OperationCanceledException){}}
            Assert(f.Calls.Count==0&&f.Connections.Count==0,"Cancelled admission opened a native context");f.NoModelOrConfigurationMutation();
        });
        check("Work concurrent requests admit at most one native technical context",()=>{
            var f=new Fixture(root);using(var entered=new ManualResetEventSlim())using(var release=new ManualResetEventSlim()){
                f.DuringCall=call=>{if(call.Method=="thread/start"){entered.Set();if(!release.Wait(TimeSpan.FromSeconds(5)))throw new Exception("Creation test did not release the native start");}};
                var first=Task.Run(()=>f.Ensure());Task<string> second=null;bool reached=false;
                try{reached=entered.Wait(TimeSpan.FromSeconds(5));if(reached)second=Task.Run(()=>{try{return f.Ensure();}catch(InvalidOperationException){return null;}catch(IOException){return null;}});}
                finally{release.Set();}
                Assert(first.GetAwaiter().GetResult()==f.ThreadId&&reached,"The admitted native creation was not reached or failed");string another=second.GetAwaiter().GetResult();
                Assert((another==null||another==f.ThreadId)&&f.Count("thread/start")==1&&f.Connections.Count==1,"Concurrent reads created a second context");
            }f.NoModelOrConfigurationMutation();
        });
        check("Work context identity is stable across desktop restarts and runtime JSON escaping",()=>{
            var owner=new WorkConversationOwner{Id="owner",Name="Unicode owner",Account="compte-é<'&",Home=Path.Combine(root,"répertoire-é"),DesktopPid=101,DesktopStarted=1001};
            string home=Path.GetFullPath(owner.Home).TrimEnd('\\','/').ToUpperInvariant();
            string framed=String.Concat(new[]{owner.Id,owner.Account,home,"read-only-work-context-v1"}.Select(part=>part.Length.ToString(CultureInfo.InvariantCulture)+":"+part));
            string expected;using(var sha=SHA256.Create())expected="work-read-context-"+BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(framed))).Replace("-","").ToLowerInvariant()+".dpapi";
            Assert(WorkReadContexts.RecordName(owner)==expected,"Context identity depends on runtime-specific JSON escaping");owner.DesktopPid++;owner.DesktopStarted++;
            Assert(WorkReadContexts.RecordName(owner)==expected,"Restarting the same desktop created another context identity");
        });
        check("Work empty existing context journal fails closed without replacement or native start",()=>{
            var f=new Fixture(root);string name=WorkReadContexts.RecordName(f.Owner);f.Store.WriteRecord(name,new{});byte[] before=File.ReadAllBytes(Path.Combine(f.Store.Root,name));
            Refused(()=>f.Ensure());Assert(f.Calls.Count==0&&f.Connections.Count==0&&before.SequenceEqual(File.ReadAllBytes(Path.Combine(f.Store.Root,name))),"An empty existing journal was overwritten or admitted a new creation");f.NoModelOrConfigurationMutation();
        });
        check("Work archived context journal without a native ID cannot be reused or overwritten",()=>{
            var f=new Fixture(root);f.Ensure();var record=f.Record();record.ThreadId=null;f.Save(record);string path=Path.Combine(f.Store.Root,WorkReadContexts.RecordName(f.Owner));byte[] before=File.ReadAllBytes(path);int calls=f.Calls.Count;
            Refused(()=>f.Service.Existing(f.Owner));Refused(()=>f.Ensure());Assert(f.Calls.Count==calls&&before.SequenceEqual(File.ReadAllBytes(path)),"A malformed archived context was reused, replaced or recreated");f.NoModelOrConfigurationMutation();
        });
    }
}
