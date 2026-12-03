using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Creezio.Switcher;

internal static class WorkConversationTests
{
    private static object Obj(object value){return Json.Read<object>(Json.Write(value));}
    private static string Text(object value,string field){return Json.Str(Json.Get(Obj(value),field));}
    private static void Assert(bool value,string message){if(!value)throw new Exception(message);}
    private static void Refused(Action action){try{action();}catch(InvalidOperationException){return;}throw new Exception("Expected refusal");}
    private static void Cancelled(Action action){try{action();}catch(OperationCanceledException){return;}throw new Exception("Expected cancellation");}
    private static object Sidebar(params object[] rows){return Obj(new{threads=rows,pinnedThreads=new object[0]});}
    private static object Row(string id,string title,string kind="chatgpt"){return Obj(new{id,title,kind});}

    private sealed class NativeInvocation
    {
        internal string Instance,Account,Home,Tool;
        internal object Arguments;
    }

    private sealed class Fixture
    {
        internal readonly RelayStore Store;
        internal readonly RelaySession Session;
        internal readonly WorkConversations Service;
        internal readonly Dictionary<string,WorkConversationOwner> Owners=new Dictionary<string,WorkConversationOwner>();
        internal readonly Dictionary<string,object> Sidebars=new Dictionary<string,object>();
        internal readonly List<NativeInvocation> Calls=new List<NativeInvocation>();
        internal readonly string First="owner-a",Second="owner-b",Thread="same-chatgpt-id";
        internal bool Enabled=true,SourceValid=true,Online=true;
        internal string Revision="revision-one";
        internal object ReadReply=null;
        internal Action<NativeInvocation> DuringCall=null;
        internal Action<WorkConversationOwner> DuringContext=null;
        internal int ContextCalls;
        private readonly RelaySession bound;

        internal Fixture(string root)
        {
            Store=new RelayStore(Path.Combine(root,"work-conversations-"+Guid.NewGuid().ToString("N")));
            Session=new RelaySession{Token="fixture-work-session",Channel="caller",Thread="caller-chat",Home=Path.Combine(Store.Root,"caller"),Account="caller-account",RuntimeId="caller-runtime"};
            bound=Json.Read<RelaySession>(Json.Write(Session));
            Owners[First]=new WorkConversationOwner{Id=First,Name="First",Account="account-a",Home=Path.Combine(Store.Root,First),DesktopPid=101,DesktopStarted=1001,AnchorThreadId="anchor-a"};
            Owners[Second]=new WorkConversationOwner{Id=Second,Name="Syntonomy",Account="account-b",Home=Path.Combine(Store.Root,Second),DesktopPid=102,DesktopStarted=1002,AnchorThreadId="anchor-b"};
            Sidebars[First]=Sidebar(Row(Thread,"First account"));Sidebars[Second]=Sidebar(Row(Thread,"Syntonomy account"));
            Service=new WorkConversations(Store,new WorkConversationDependencies{
                Authorize=session=>{
                    if(!SourceValid||session.Token!=bound.Token||session.Channel!=bound.Channel||session.Thread!=bound.Thread||session.Account!=bound.Account||session.RuntimeId!=bound.RuntimeId||!RelayStore.SamePath(session.Home,bound.Home))throw new InvalidOperationException("Unverified calling chat");
                    return new ToolAccessPolicyState{Enabled=Enabled,Revision=Revision};
                },
                Pin=instance=>{
                    if(!Online)throw new InvalidOperationException("Owner closed or unavailable");
                    string id=instance=="Syntonomy"?Second:instance;WorkConversationOwner owner;
                    if(!Owners.TryGetValue(id,out owner))throw new InvalidOperationException("Unknown instance");
                    return new WorkConversationOwner{Id=owner.Id,Name=owner.Name,Account=owner.Account,Home=owner.Home,DesktopPid=owner.DesktopPid,DesktopStarted=owner.DesktopStarted,AnchorThreadId=owner.AnchorThreadId};
                },
                EnsureContext=(owner,verify,token)=>{
                    token.ThrowIfCancellationRequested();verify();ContextCalls++;
                    if(DuringContext!=null)DuringContext(owner);
                    string id=Guid.NewGuid().ToString();Owners[owner.Id].AnchorThreadId=id;verify();return Task.FromResult(id);
                },
                Call=(owner,tool,args,token)=>{
                    token.ThrowIfCancellationRequested();
                    var call=new NativeInvocation{Instance=owner.Id,Account=owner.Account,Home=owner.Home,Tool=tool,Arguments=Obj(args)};Calls.Add(call);
                    if(tool!="list_threads"&&tool!="read_thread")throw new Exception("A mutation or unsupported native tool was attempted: "+tool);
                    object result;
                    if(tool=="list_threads")result=Sidebars[owner.Id];
                    else result=ReadReply??Obj(new{thread=new{id=Json.Str(Json.Get(args,"threadId")),kind="chatgpt"},turns=new[]{new{id="turn-"+owner.Id,items=new[]{new{type="agentMessage",text="Content for "+owner.Account}}}},page=new{hasMore=false},nextCursor=(string)null});
                    if(DuringCall!=null)DuringCall(call);
                    return Task.FromResult(result);
                }
            });
        }

        internal object List(string instance=null,string query=null,int limit=50,CancellationToken token=default(CancellationToken))
        {return Service.List(Session,instance??Second,query,limit,token).GetAwaiter().GetResult();}
        internal object Read(string instance=null,string thread=null,string cursor=null,int turnLimit=8,int maxChars=20000,CancellationToken token=default(CancellationToken))
        {return Service.Read(Session,instance??Second,thread??Thread,cursor,turnLimit,maxChars,token).GetAwaiter().GetResult();}
        internal int Reads {get{return Calls.Count(c=>c.Tool=="read_thread");}}
        internal void NoWrites()
        {Assert(Calls.All(c=>c.Tool=="list_threads"||c.Tool=="read_thread"),"An unsupported native tool was sent");Assert(Directory.GetFiles(Store.Root,"*",SearchOption.AllDirectories).Length==0,"Reading created a persisted record, channel or policy");}
    }

    internal static void RunAll(Action<string,Action> check,string root)
    {
        check("Work list filters native backing, deduplicates pinned chats and projects metadata only",()=>{
            var f=new Fixture(root);f.Sidebars[f.Second]=Obj(new{
                pinnedThreads=new object[]{Row("work-pinned","Project ALPHA")},
                threads=new object[]{Row("codex-chat","Project alpha","codex"),new{id="missing-kind",title="Project alpha",source="chatgpt"},Row("work-pinned","Project ALPHA"),new{id="work-other",title="project alpha follow-up",kind="chatgpt",path="PRIVATE-LOCAL-PATH",account="PRIVATE-ACCOUNT"},Row("unrelated","Other")}
            });
            var result=Obj(f.List("Syntonomy","alpha",1));var rows=RelayEngine.Rows(Json.Get(result,"conversations")).ToArray();
            Assert(rows.Length==1&&Text(rows[0],"id")=="work-pinned"&&Text(rows[0],"kind")=="chatgpt","Backing filter, search, order or requested bound failed");
            Assert(Text(result,"instanceId")==f.Second&&Text(result,"coverage")=="recent_native_sidebar"&&Json.Get(result,"nextCursor")==null&&Object.Equals(Json.Get(result,"truncated"),true),"Recent non-exhaustive coverage is not explicit");
            Assert(!Json.Write(result).Contains("PRIVATE-")&&!Json.Write(result).Contains("missing-kind")&&!Json.Write(result).Contains("codex-chat"),"List leaked unrelated native metadata");
            Assert(f.Calls.Count==1&&Json.Number(Json.Get(f.Calls[0].Arguments,"limit"))==50,"List queried more than its one selected recent sidebar");f.NoWrites();
        });
        check("Work reads remain pinned to the chosen account when native chat IDs collide",()=>{
            var f=new Fixture(root);string a=Json.Write(f.Read(f.First));string b=Json.Write(f.Read("Syntonomy"));
            Assert(a.Contains("Content for account-a")&&!a.Contains("Content for account-b")&&b.Contains("Content for account-b")&&!b.Contains("Content for account-a"),"Conversation escaped the selected account");
            Assert(f.Calls.Count==4&&f.Calls.Take(2).All(c=>c.Instance==f.First&&c.Account=="account-a"&&RelayStore.SamePath(c.Home,f.Owners[f.First].Home))&&f.Calls.Skip(2).All(c=>c.Instance==f.Second&&c.Account=="account-b"&&RelayStore.SamePath(c.Home,f.Owners[f.Second].Home)),"Native routing or owner identity crossed accounts");f.NoWrites();
        });
        check("Work cross-instance access requires explicit global policy even for the same account",()=>{
            var f=new Fixture(root);f.Enabled=false;Refused(()=>f.List());Refused(()=>f.Read());
            f.Owners[f.Second].Account=f.Session.Account;Refused(()=>f.List());Assert(f.Calls.Count==0,"A disabled global policy reached another profile");f.NoWrites();
        });
        check("Work source account, profile and chat cannot borrow another verified session",()=>{
            foreach(string change in new[]{"account","home","thread","channel","runtime","token"}){
                var f=new Fixture(root);var other=Json.Read<RelaySession>(Json.Write(f.Session));
                if(change=="account")other.Account="other-account";if(change=="home")other.Home=Path.Combine(f.Store.Root,"other-home");if(change=="thread")other.Thread="other-chat";if(change=="channel")other.Channel="other-channel";if(change=="runtime")other.RuntimeId="other-runtime";if(change=="token")other.Token="other-token";
                Refused(()=>f.Service.List(other,f.Second,null,50,CancellationToken.None).GetAwaiter().GetResult());Assert(f.Calls.Count==0,"A foreign source reached the owner: "+change);f.NoWrites();
            }
        });
        check("Work revoked source, global access or policy generation rejects in-flight responses",()=>{
            foreach(string change in new[]{"source","disable","revision"})foreach(string stage in new[]{"list_threads","read_thread"}){
                var f=new Fixture(root);f.DuringCall=call=>{if(call.Tool!=stage)return;if(change=="source")f.SourceValid=false;if(change=="disable")f.Enabled=false;if(change=="revision")f.Revision="revision-two";};
                Refused(()=>f.Read());Assert(f.Reads==(stage=="read_thread"?1:0),"Revocation did not block the next native stage");f.NoWrites();
            }
        });
        check("Work account, home and desktop identity drift rejects in-flight responses",()=>{
            foreach(string change in new[]{"account","home","pid","started","anchor"})foreach(string stage in new[]{"list_threads","read_thread"}){
                var f=new Fixture(root);f.DuringCall=call=>{if(call.Tool!=stage)return;var owner=f.Owners[f.Second];if(change=="account")owner.Account="reassigned-account";if(change=="home")owner.Home=Path.Combine(f.Store.Root,"relocated-owner");if(change=="pid")owner.DesktopPid++;if(change=="started")owner.DesktopStarted++;if(change=="anchor")owner.AnchorThreadId="another-anchor";};
                Refused(()=>f.Read());Assert(f.Reads==(stage=="read_thread"?1:0),"Owner drift did not block the next native stage: "+change);f.NoWrites();
            }
        });
        check("Work unavailable or unverifiable owner never falls back to a different engine",()=>{
            foreach(string unavailable in new[]{"closed","no-process","no-start-time"}){
                var f=new Fixture(root);if(unavailable=="closed")f.Online=false;if(unavailable=="no-process")f.Owners[f.Second].DesktopPid=0;if(unavailable=="no-start-time")f.Owners[f.Second].DesktopStarted=0;
                Refused(()=>f.Read());Assert(f.Calls.Count==0,"Unverified owner reached a native engine: "+unavailable);f.NoWrites();
            }
        });
        check("Work missing caller anchor initializes one verified context and reuses it for native reads",()=>{
            var f=new Fixture(root);f.Owners[f.Second].AnchorThreadId=null;f.Read();f.Read();
            Assert(f.ContextCalls==1&&f.Reads==2&&f.Calls.Count==4,"A missing anchor was not initialized once or reused");f.NoWrites();
        });
        check("Work source, policy and owner are revalidated during read context initialization",()=>{
            foreach(string change in new[]{"source","policy","account","home","pid","started"}){
                var f=new Fixture(root);f.Owners[f.Second].AnchorThreadId=null;f.DuringContext=owner=>{if(change=="source")f.SourceValid=false;if(change=="policy")f.Enabled=false;if(change=="account")f.Owners[f.Second].Account="another-owner";if(change=="home")f.Owners[f.Second].Home=Path.Combine(f.Store.Root,"another-owner-home");if(change=="pid")f.Owners[f.Second].DesktopPid++;if(change=="started")f.Owners[f.Second].DesktopStarted++;};
                Refused(()=>f.Read());Assert(f.ContextCalls==1&&f.Calls.Count==0,"An invalidated context reached native conversation tools: "+change);f.NoWrites();
            }
        });
        check("Work read refuses absent, Codex or untyped IDs before reading any history",()=>{
            foreach(object row in new[]{Row("another-id","Another Work chat"),Row("same-chatgpt-id","Codex chat","codex"),Obj(new{id="same-chatgpt-id",title="Untyped",source="chatgpt"})}){
                var f=new Fixture(root);f.Sidebars[f.Second]=Sidebar(row);Refused(()=>f.Read());Assert(f.Calls.Count==1&&f.Reads==0,"An unconfirmed Work ID reached read_thread");f.NoWrites();
            }
        });
        check("Work list without a confirmed backing explains its limited coverage",()=>{
            var f=new Fixture(root);f.Sidebars[f.Second]=Sidebar(Obj(new{id=f.Thread,title="Untyped",source="chatgpt"}));var result=Obj(f.List());
            Assert(!RelayEngine.Rows(Json.Get(result,"conversations")).Any()&&Text(result,"diagnostic").Length>0&&Text(result,"coverage")=="recent_native_sidebar"&&Json.Get(result,"nextCursor")==null,"Missing backing was silently inferred or exhaustive coverage invented");f.NoWrites();
        });
        check("Work read reconfirms native backing on every page without caching a catalog",()=>{
            var f=new Fixture(root);f.Read();f.Sidebars[f.Second]=Sidebar(Row(f.Thread,"Now a Codex entry","codex"));Refused(()=>f.Read(cursor:"page-two"));
            Assert(f.Calls.Count(c=>c.Tool=="list_threads")==2&&f.Reads==1,"An old Work listing authorized a later history page");f.NoWrites();
        });
        check("Work pagination forwards only bounded native read arguments and preserves next cursor",()=>{
            var f=new Fixture(root);f.ReadReply=Obj(new{thread=new{id=f.Thread,kind="chatgpt"},turns=new object[0],page=new{hasMore=true},nextCursor="native-next"});var result=Obj(f.Read(cursor:"native-current",turnLimit:3,maxChars:1200));
            var args=f.Calls.Single(c=>c.Tool=="read_thread").Arguments;var keys=Json.Obj(args).Keys.OrderBy(k=>k,StringComparer.Ordinal).ToArray();
            Assert(keys.SequenceEqual(new[]{"cursor","includeOutputs","maxOutputCharsPerItem","threadId","turnLimit"}.OrderBy(k=>k,StringComparer.Ordinal))&&Text(args,"cursor")=="native-current"&&Text(args,"threadId")==f.Thread&&Json.Number(Json.Get(args,"turnLimit"))==3&&Json.Number(Json.Get(args,"maxOutputCharsPerItem"))==1200&&Object.Equals(Json.Get(args,"includeOutputs"),false),"Unsafe or unbounded native read arguments");
            Assert(Text(Json.Get(result,"conversation"),"nextCursor")=="native-next"&&Object.Equals(Json.Get(Json.Get(Json.Get(result,"conversation"),"page"),"hasMore"),true),"Native pagination was lost");f.NoWrites();
        });
        check("Work first read page omits an empty native cursor",()=>{
            foreach(string cursor in new string[]{null,""}){var f=new Fixture(root);f.Read(cursor:cursor);Assert(!Json.Obj(f.Calls.Single(c=>c.Tool=="read_thread").Arguments).ContainsKey("cursor"),"Empty cursor became a native page token");f.NoWrites();}
        });
        check("Work malformed requests are rejected before native access",()=>{
            var f=new Fixture(root);
            Refused(()=>f.List(limit:0));Refused(()=>f.List(limit:51));Refused(()=>f.List(query:new string('q',201)));Refused(()=>f.List(query:"bad\nquery"));
            Refused(()=>f.Read(thread:" "));Refused(()=>f.Read(thread:new string('t',201)));Refused(()=>f.Read(cursor:new string('c',4097)));Refused(()=>f.Read(cursor:"bad\ncursor"));
            Refused(()=>f.Read(turnLimit:0));Refused(()=>f.Read(turnLimit:9));Refused(()=>f.Read(maxChars:99));Refused(()=>f.Read(maxChars:20001));
            Assert(f.Calls.Count==0,"Invalid request reached native tools");f.NoWrites();
        });
        check("Work changed or partially unavailable native catalog cannot authorize history reads",()=>{
            foreach(object result in new[]{Obj(new{threads="invalid",pinnedThreads=new object[0]}),Obj(new{threads=new object[0]}),Obj(new{threads=new[]{Row("same-chatgpt-id","Work")},pinnedThreads=new object[0],unavailableSources=new[]{"chatgpt"}}),Obj(new{threads=new[]{Row("same-chatgpt-id","Work")},pinnedThreads=new object[0],unavailableHosts=new[]{"local"}}),Sidebar(Obj(new{id="same-chatgpt-id",threadId="other-id",title="Conflict",kind="chatgpt"})),Sidebar(Row("same-chatgpt-id","Work"),Row("same-chatgpt-id","Conflicting Codex chat","codex"))}){
                var f=new Fixture(root);f.Sidebars[f.Second]=result;Refused(()=>f.Read());Assert(f.Reads==0,"An invalid or partial catalog authorized history access");f.NoWrites();
            }
        });
        check("Work native response must confirm the exact requested ChatGPT conversation",()=>{
            foreach(object reply in new[]{Obj(new{thread=new{id="another-chat",kind="chatgpt"},turns=new object[0]}),Obj(new{thread=new{id="same-chatgpt-id",kind="codex"},turns=new object[0]}),Obj(new{thread=new{id="same-chatgpt-id"},turns=new object[0]}),Obj(new{turns=new object[0]})}){
                var f=new Fixture(root);f.ReadReply=reply;Refused(()=>f.Read());Assert(f.Reads==1,"Read confirmation did not occur after one native request");f.NoWrites();
            }
        });
        check("Work cancellation prevents the next native stage and discards an in-flight response",()=>{
            var before=new Fixture(root);using(var stop=new CancellationTokenSource()){stop.Cancel();Cancelled(()=>before.Read(token:stop.Token));Assert(before.Calls.Count==0,"Cancelled call reached native tools");}before.NoWrites();
            foreach(string stage in new[]{"list_threads","read_thread"}){var f=new Fixture(root);using(var stop=new CancellationTokenSource()){f.DuringCall=call=>{if(call.Tool==stage)stop.Cancel();};Cancelled(()=>f.Read(token:stop.Token));Assert(f.Reads==(stage=="read_thread"?1:0),"Cancellation did not stop the next native stage");}f.NoWrites();}
        });
        check("Work read-only access preserves generic Codex transport exclusions and sends no message",()=>{
            Assert(!ToolTunnel.AllowedServer("codex_app")&&!ToolTunnel.AllowedServer("creezio-relay"),"Work access widened the generic control transport");
            var f=new Fixture(root);f.Sidebars[f.Second]=Sidebar(Row(f.Thread,"Work"),Row("codex-only","Codex","codex"));f.Read();
            Assert(f.Calls.Select(c=>c.Tool).SequenceEqual(new[]{"list_threads","read_thread"}),"Read started a turn, resumed a chat or sent a message");f.NoWrites();
        });
    }
}
