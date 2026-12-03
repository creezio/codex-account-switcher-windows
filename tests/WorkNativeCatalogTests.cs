using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Creezio.Switcher;

internal static class WorkNativeCatalogTests
{
    private static object Obj(object value){return Json.Read<object>(Json.Write(value));}
    private static string Text(object value,string field){return Json.Str(Json.Get(value,field));}
    private static void Assert(bool condition,string message){if(!condition)throw new Exception(message);}
    private static void Refused(Action action){try{action();}catch(InvalidOperationException){return;}catch(System.Security.Cryptography.CryptographicException){return;}throw new Exception("Expected native catalog refusal");}
    private static object Row(string id,string title,string project=null,bool archived=false,string kind="chatgpt")
    {return Obj(new{id,title,projectId=project,archived,kind});}
    private static object Sidebar(params object[] rows){return Obj(new{threads=rows,pinnedThreads=new object[0]});}
    private static object Archive(string next,params object[] rows){return Obj(new{threads=rows,nextCursor=next});}
    private static object[] Rows(object page){return RelayEngine.Rows(Json.Get(page,"conversations")).ToArray();}
    private static string Receipt(object page,string id){return Text(Rows(page).Single(row=>Text(row,"id")==id),"catalogToken");}

    private sealed class Invocation
    {
        internal string Tool,Instance,Account,Home;
        internal object Arguments;
    }

    private sealed class Fixture
    {
        internal readonly RelayStore Store;
        internal readonly RelaySession Session;
        internal readonly WorkConversations Service;
        internal readonly WorkConversationOwner Owner;
        internal readonly List<Invocation> Calls=new List<Invocation>();
        internal readonly Dictionary<string,object> ArchivePages=new Dictionary<string,object>();
        internal object ProjectsReply=Obj(new{projects=new object[]{new{projectId="g-p-certivan",projectKind="chatgpt",label="Certivan Marketplace"},new{projectId="g-p-similar",projectKind="chatgpt",label="Certivan Marketplace"},new{projectId="local-project",projectKind="codex",label="Certivan Marketplace"}}});
        internal object SidebarReply=Sidebar();
        internal object ReadReply;
        internal bool Enabled=true,SourceValid=true,Online=true;
        internal string Revision="native-catalog-policy-one";
        internal DateTime UtcNow=new DateTime(2026,10,26,10,0,0,DateTimeKind.Utc);
        internal Action<Invocation> DuringCall;
        private readonly RelaySession source;

        internal Fixture(string root)
        {
            Store=new RelayStore(Path.Combine(root,"work-native-catalog-"+Guid.NewGuid().ToString("N")));
            Session=new RelaySession{Token="catalog-session",Channel="catalog-caller",Thread="catalog-chat",Home=Path.Combine(Store.Root,"caller"),Account="caller-account",RuntimeId="catalog-runtime"};
            source=Json.Read<RelaySession>(Json.Write(Session));
            Owner=new WorkConversationOwner{Id="native-owner",Name="Syntonomy",Account="syntonomy-account",Home=Path.Combine(Store.Root,"owner"),DesktopPid=201,DesktopStarted=2001,AnchorThreadId="verified-native-context"};
            ArchivePages[""]=Archive(null);
            Service=new WorkConversations(Store,new WorkConversationDependencies{
                UtcNow=()=>UtcNow,
                Authorize=session=>{
                    if(!SourceValid||session.Token!=source.Token||session.Channel!=source.Channel||session.Thread!=source.Thread||session.Account!=source.Account||session.RuntimeId!=source.RuntimeId||!RelayStore.SamePath(session.Home,source.Home))throw new InvalidOperationException("Calling chat is not verified");
                    return new ToolAccessPolicyState{Enabled=Enabled,Revision=Revision};
                },
                Pin=instance=>{
                    if(!Online||(instance!=Owner.Id&&instance!="Syntonomy"))throw new InvalidOperationException("Owner unavailable");
                    return new WorkConversationOwner{Id=Owner.Id,Name=Owner.Name,Account=Owner.Account,Home=Owner.Home,DesktopPid=Owner.DesktopPid,DesktopStarted=Owner.DesktopStarted,AnchorThreadId=Owner.AnchorThreadId};
                },
                Call=(owner,tool,arguments,token)=>{
                    token.ThrowIfCancellationRequested();
                    if(!new[]{"list_projects","list_threads","list_archived_threads","read_thread"}.Contains(tool))throw new Exception("Unexpected native operation: "+tool);
                    var call=new Invocation{Tool=tool,Instance=owner.Id,Account=owner.Account,Home=owner.Home,Arguments=Obj(arguments)};Calls.Add(call);
                    object result;
                    if(tool=="list_projects")result=ProjectsReply;
                    else if(tool=="list_threads")result=SidebarReply;
                    else if(tool=="list_archived_threads"){
                        string cursor=Text(call.Arguments,"cursor");
                        if(!ArchivePages.TryGetValue(cursor,out result))throw new Exception("Unknown archive cursor: "+cursor);
                    }else result=ReadReply??Obj(new{thread=new{id=Text(call.Arguments,"threadId"),kind="chatgpt"},turns=new[]{new{id="native-turn",items=new object[]{new{type="userMessage",id="user-item",content=new object[]{new{type="text",text="Project question",truncated=false}}},new{type="agentMessage",id="assistant-item",text="Project answer",truncated=false}}}},page=new{order="newest_first",nextCursor=(string)null,hasMore=false}});
                    if(DuringCall!=null)DuringCall(call);
                    return Task.FromResult(result);
                }
            });
        }

        internal object Projects(){return Obj(Service.Projects(Session,Owner.Id,CancellationToken.None).GetAwaiter().GetResult());}
        internal object Catalog(string query=null,string project=null,string scope="all",string archive="all",string cursor=null,int limit=50,CancellationToken token=default(CancellationToken))
        {return Obj(Service.Catalog(Session,Owner.Id,query,project,scope,archive,cursor,limit,token).GetAwaiter().GetResult());}
        internal object Read(string thread,string receipt,string cursor=null,int turns=4,int chars=20000,CancellationToken token=default(CancellationToken))
        {return Obj(Service.ReadCatalog(Session,Owner.Id,thread,receipt,cursor,turns,chars,token).GetAwaiter().GetResult());}
        internal object Mcp(string tool,object arguments)
        {
            var mcp=new RelayMcp(Store,Session.Home,null,key=>{if(key!=Session.Token)throw new InvalidOperationException("Wrong MCP session");return Session;},Service);
            mcp.Handle(Obj(new{jsonrpc="2.0",id=1,method="initialize",@params=new{protocolVersion="2025-11-25"}}),CancellationToken.None).GetAwaiter().GetResult();
            return Obj(mcp.Handle(Obj(new{jsonrpc="2.0",id=2,method="tools/call",@params=new{name=tool,arguments=arguments}}),CancellationToken.None).GetAwaiter().GetResult());
        }
        internal int Reads {get{return Calls.Count(call=>call.Tool=="read_thread");}}
        internal object[] Collect(string project=null,string scope="all",string archive="all",string query=null,int limit=50)
        {
            var rows=new List<object>();var seen=new HashSet<string>(StringComparer.Ordinal);string cursor=null;
            for(int page=0;page<12;page++){
                var result=Catalog(query,project,scope,archive,cursor,limit);rows.AddRange(Rows(result));
                string next=Text(result,"nextCursor");bool more=Object.Equals(Json.Get(result,"hasMore"),true);
                Assert(more==!String.IsNullOrEmpty(next),"Native catalog cursor and hasMore disagree");
                if(!more)return rows.ToArray();
                Assert(seen.Add(next),"Native catalog cursor repeated");cursor=next;
            }
            throw new Exception("Native catalog never reached a terminal page");
        }
        internal void ReadOnly()
        {
            Assert(Calls.All(call=>new[]{"list_projects","list_threads","list_archived_threads","read_thread"}.Contains(call.Tool)),"A native mutation was invoked");
            Assert(!ToolTunnel.AllowedServer("codex_app"),"Generic native control was exported");
            Assert(Calls.All(call=>call.Instance==Owner.Id),"Request reached a different instance");
        }
    }

    internal static void RunAll(Action<string,Action> check,string root)
    {
        check("Work native projects preserve stable IDs and filter the actual native backing",()=>{
            var f=new Fixture(root);var result=f.Projects();var projects=RelayEngine.Rows(Json.Get(result,"projects")).ToArray();
            Assert(projects.Length==2,"Native ChatGPT projects were collapsed by equal labels or a Codex project leaked");
            string serialized=Json.Write(result);Assert(serialized.Contains("g-p-certivan")&&serialized.Contains("g-p-similar")&&!serialized.Contains("local-project"),"Native project IDs were not retained");
            Assert(f.Calls.Count==1&&f.Calls[0].Tool=="list_projects","Project lookup queried unrelated histories");f.ReadOnly();
        });
        check("Work native project catalog filters exact project metadata rather than similar titles",()=>{
            var f=new Fixture(root);f.SidebarReply=Sidebar(Row("wanted","Unrelated title","g-p-certivan"),Row("same-title-other-project","Certivan Marketplace","g-p-similar"),Row("unassigned-title","Certivan Marketplace"));
            var rows=f.Collect("g-p-certivan","project","active");
            Assert(rows.Length==1&&Text(rows[0],"id")=="wanted"&&Text(rows[0],"projectId")=="g-p-certivan","Project selection inferred membership from a title");f.ReadOnly();
        });
        check("Work native unassigned scope excludes every identified project",()=>{
            var f=new Fixture(root);f.SidebarReply=Sidebar(Row("outside-project","Outside"),Row("project-member","Outside","g-p-certivan"));
            var rows=f.Collect(null,"unassigned","active");Assert(rows.Length==1&&Text(rows[0],"id")=="outside-project","Unassigned scope included a project member");f.ReadOnly();
        });
        check("Work native archive pagination retrieves old conversations absent from the recent sidebar",()=>{
            var f=new Fixture(root);f.SidebarReply=Sidebar(Row("recent-only","Recent","g-p-certivan"));
            f.ArchivePages[""]=Archive("native-archive-page-two",Row("old-project","Old project","g-p-certivan",true));
            f.ArchivePages["native-archive-page-two"]=Archive("native-archive-page-three",Row("old-unassigned","Old outside",null,true));
            f.ArchivePages["native-archive-page-three"]=Archive(null,Row("oldest","Oldest","g-p-certivan",true));
            var rows=f.Collect(archive:"archived",limit:1);var ids=rows.Select(row=>Text(row,"id")).ToArray();
            Assert(ids.SequenceEqual(new[]{"old-project","old-unassigned","oldest"}),"An archive page or an old unassigned conversation was lost");
            Assert(f.Calls.Count(call=>call.Tool=="list_archived_threads")>=3,"Archive pagination was replaced by recent sidebar filtering");f.ReadOnly();
        });
        check("Work native archive filtering keeps pagination alive through an empty matching page",()=>{
            var f=new Fixture(root);f.ArchivePages[""]=Archive("native-next",Row("other-project","Older unrelated","g-p-similar",true));
            f.ArchivePages["native-next"]=Archive(null,Row("matching-last-page","Older match","g-p-certivan",true));
            var rows=f.Collect("g-p-certivan","project","archived","match",1);
            Assert(rows.Length==1&&Text(rows[0],"id")=="matching-last-page","A filtered empty archive page was incorrectly treated as end of history");f.ReadOnly();
        });
        check("Work native active and combined catalogs disclose their incomplete old active coverage",()=>{
            foreach(string archive in new[]{"active","all"}){
                var f=new Fixture(root);f.SidebarReply=Sidebar(Row("recent","Recent"));var result=f.Catalog(archive:archive);
                Assert(!Object.Equals(Json.Get(result,"complete"),true),"A limited sidebar was presented as a complete active catalog");
                Assert(Text(result,"coverage").Length>0&&RelayEngine.Rows(Json.Get(result,"diagnostics")).Any(),"Missing coverage was not explained");f.ReadOnly();
            }
            var archived=new Fixture(root);var eof=archived.Catalog(archive:"archived");Assert(Object.Equals(Json.Get(eof,"complete"),true),"Terminal native archive page was not distinguished from limited active coverage");
        });
        check("Work native archived receipts authorize an old owner conversation outside the sidebar",()=>{
            var f=new Fixture(root);f.ArchivePages[""]=Archive(null,Row("old-read","Archived project discussion","g-p-certivan",true));
            var listed=f.Catalog(archive:"archived");string receipt=Receipt(listed,"old-read");Assert(!String.IsNullOrEmpty(receipt),"Archive result did not include a read receipt");
            var read=f.Read("old-read",receipt);Assert(f.Reads==1&&Text(read,"threadId")=="old-read","Old archive read still required recent-sidebar membership");
            Assert(!Object.Equals(Json.Get(read,"contentComplete"),true)&&Text(read,"completeness")=="unverified_native_history","Native projection was falsely reported as full history");f.ReadOnly();
        });
        check("Work native read receipts cannot be used for another thread or forged as raw IDs",()=>{
            var f=new Fixture(root);f.SidebarReply=Sidebar(Row("listed","Listed"));string receipt=Receipt(f.Catalog(archive:"active"),"listed");
            Refused(()=>f.Read("not-listed",receipt));Refused(()=>f.Read("listed","listed"));Refused(()=>f.Read("listed",receipt+"x"));Assert(f.Reads==0,"A borrowed or forged native receipt reached history access");f.ReadOnly();
        });
        check("Work native pagination cursors are opaque and bound to their exact catalog filters",()=>{
            var f=new Fixture(root);f.ArchivePages[""]=Archive("native-secret-page-two",Row("first","First","g-p-certivan",true));f.ArchivePages["native-secret-page-two"]=Archive(null,Row("last","Last",null,true));
            var first=f.Catalog(project:"g-p-certivan",scope:"project",archive:"archived",limit:1);string cursor=Text(first,"nextCursor");
            Assert(!String.IsNullOrEmpty(cursor)&&!cursor.Contains("native-secret")&&!cursor.Contains("syntonomy-account"),"Catalog cursor exposed a native cursor or owner account");int calls=f.Calls.Count;
            Refused(()=>f.Catalog(scope:"all",archive:"archived",cursor:cursor,limit:1));
            Refused(()=>f.Catalog(project:"g-p-certivan",scope:"project",archive:"active",cursor:cursor,limit:1));
            Refused(()=>f.Catalog(query:"changed",project:"g-p-certivan",scope:"project",archive:"archived",cursor:cursor,limit:1));
            Assert(f.Calls.Count==calls,"A differently scoped cursor reached a native request");f.ReadOnly();
        });
        check("Work native catalog receipts and cursors reject changed policy generations",()=>{
            var f=new Fixture(root);f.ArchivePages[""]=Archive("native-next",Row("listed","Listed",null,true));f.ArchivePages["native-next"]=Archive(null);
            var first=f.Catalog(archive:"archived",limit:1);string cursor=Text(first,"nextCursor"),receipt=Receipt(first,"listed");int calls=f.Calls.Count;f.Revision="native-catalog-policy-two";
            Refused(()=>f.Catalog(archive:"archived",cursor:cursor,limit:1));Refused(()=>f.Read("listed",receipt));Assert(f.Calls.Count==calls,"A previous policy generation authorized a native page or read");f.ReadOnly();
        });
        check("Work native catalog receipts and cursors expire without granting new owner requests",()=>{
            var f=new Fixture(root);f.ArchivePages[""]=Archive("native-next",Row("listed","Listed",null,true));f.ArchivePages["native-next"]=Archive(null);
            var first=f.Catalog(archive:"archived",limit:1);string cursor=Text(first,"nextCursor"),receipt=Receipt(first,"listed");int calls=f.Calls.Count;f.UtcNow=f.UtcNow.AddMinutes(31);
            Refused(()=>f.Catalog(archive:"archived",cursor:cursor,limit:1));Refused(()=>f.Read("listed",receipt));Assert(f.Calls.Count==calls,"An expired receipt or cursor authorized another owner request");f.ReadOnly();
        });
        check("Work native catalog tokens stay bound to the original owner account and home",()=>{
            foreach(string change in new[]{"account","home"}){
                var f=new Fixture(root);f.SidebarReply=Sidebar(Row("listed","Listed"));string receipt=Receipt(f.Catalog(archive:"active"),"listed");int calls=f.Calls.Count;
                if(change=="account")f.Owner.Account="reassigned-account";else f.Owner.Home=Path.Combine(f.Store.Root,"relocated-owner");
                Refused(()=>f.Read("listed",receipt));Assert(f.Calls.Count==calls,"An old receipt authorized a reassigned owner "+change);f.ReadOnly();
            }
        });
        check("Work native archive cursor cycles cannot be reported as a complete traversal",()=>{
            var f=new Fixture(root);f.ArchivePages[""]=Archive("native-repeat",Row("one","One",null,true));f.ArchivePages["native-repeat"]=Archive("native-repeat",Row("two","Two",null,true));
            var first=f.Catalog(archive:"archived",limit:1);string cursor=Text(first,"nextCursor");Assert(!String.IsNullOrEmpty(cursor),"Archive fixture did not exercise a continuation");
            Refused(()=>f.Catalog(archive:"archived",cursor:cursor,limit:1));f.ReadOnly();
        });
        check("Work native policy and owner drift discard responses from every newly admitted native source",()=>{
            foreach(string tool in new[]{"list_projects","list_threads","list_archived_threads"})foreach(string change in new[]{"source","policy","account","home","pid","started"}){
                var f=new Fixture(root);f.DuringCall=call=>{if(call.Tool!=tool)return;if(change=="source")f.SourceValid=false;if(change=="policy")f.Enabled=false;if(change=="account")f.Owner.Account="different-account";if(change=="home")f.Owner.Home=Path.Combine(f.Store.Root,"different-home");if(change=="pid")f.Owner.DesktopPid++;if(change=="started")f.Owner.DesktopStarted++;};
                if(tool=="list_projects")Refused(()=>f.Projects());else Refused(()=>f.Catalog(archive:tool=="list_threads"?"active":"archived"));
                Assert(f.Calls.Any(call=>call.Tool==tool),"The intended native admission was not exercised");f.ReadOnly();
            }
        });
        check("Work native read pagination remains opaque and never equates EOF with untruncated content",()=>{
            var f=new Fixture(root);f.SidebarReply=Sidebar(Row("long-history","Long history"));string receipt=Receipt(f.Catalog(archive:"active"),"long-history");
            f.ReadReply=Obj(new{thread=new{id="long-history",kind="chatgpt"},turns=new[]{new{id="turn-last",items=new object[]{new{type="agentMessage",id="truncated-assistant",text=new string('a',20000),truncated=true},new{type="userMessage",id="truncated-user",content=new object[]{new{type="text",text="Truncated prompt",truncated=true}}}}}},page=new{hasMore=true,nextCursor="native-message-before-123"}});
            var first=f.Read("long-history",receipt);string cursor=Text(first,"nextCursor");Assert(!String.IsNullOrEmpty(cursor)&&!cursor.Contains("native-message-before"),"Native message cursor was exposed directly");
            Assert(!Object.Equals(Json.Get(first,"contentComplete"),true)&&RelayEngine.Rows(Json.Get(first,"truncatedMessageIds")).Count()==2,"Per-message truncation was not disclosed");
            f.ReadReply=Obj(new{thread=new{id="long-history",kind="chatgpt"},turns=new object[0],page=new{hasMore=false,nextCursor=(string)null}});
            var last=f.Read("long-history",receipt,cursor);Assert(!Object.Equals(Json.Get(last,"hasMore"),true)&&!Object.Equals(Json.Get(last,"contentComplete"),true),"Terminal native projection was falsely reported as full source content");
            var args=f.Calls.Last(call=>call.Tool=="read_thread").Arguments;Assert(Text(args,"cursor")=="native-message-before-123"&&Object.Equals(Json.Get(args,"includeOutputs"),false),"Bounded read pagination lost its native cursor or enabled outputs");f.ReadOnly();
        });
        check("Work native read cursor rejects a nonadjacent cycle before another misleading page is returned",()=>{
            var f=new Fixture(root);f.SidebarReply=Sidebar(Row("cycle-history","Cycle history"));string receipt=Receipt(f.Catalog(archive:"active"),"cycle-history");
            f.ReadReply=Obj(new{thread=new{id="cycle-history",kind="chatgpt"},turns=new object[0],page=new{hasMore=true,nextCursor="native-page-A"}});string first=Text(f.Read("cycle-history",receipt),"nextCursor");
            f.ReadReply=Obj(new{thread=new{id="cycle-history",kind="chatgpt"},turns=new object[0],page=new{hasMore=true,nextCursor="native-page-B"}});string second=Text(f.Read("cycle-history",receipt,first),"nextCursor");
            f.ReadReply=Obj(new{thread=new{id="cycle-history",kind="chatgpt"},turns=new object[0],page=new{hasMore=true,nextCursor="native-page-A"}});Refused(()=>f.Read("cycle-history",receipt,second));Assert(f.Reads==3,"The intended nonadjacent native cursor cycle was not exercised");f.ReadOnly();
        });
        check("Work native archive malformed backing and conflicting identities cannot grant read receipts",()=>{
            foreach(object[] rows in new[]{new[]{Row("codex-id","Codex archive",null,true,"codex")},new[]{Row("same-id","One","g-p-certivan",true),Row("same-id","Two","g-p-similar",true)}}){
                var f=new Fixture(root);f.ArchivePages[""]=Archive(null,rows);Refused(()=>f.Catalog(archive:"archived"));Assert(f.Reads==0,"An unverified archive identity reached history access");f.ReadOnly();
            }
        });
        check("Work native MCP search supplies the documented omitted scope and archive defaults",()=>{
            var f=new Fixture(root);f.SidebarReply=Sidebar(Row("minimal-search","Minimal search"));var reply=f.Mcp("search_instance_work_conversations",new{session=f.Session.Token,instance=f.Owner.Id});var result=Json.Get(reply,"result");
            Assert(Object.Equals(Json.Get(result,"isError"),false),"A schema-valid minimal Work search rejected its documented default scopes");
            var item=RelayEngine.Rows(Json.Get(result,"content")).Single();var payload=Json.Read<object>(Text(item,"text"));Assert(Text(payload,"scope")=="all"&&Text(payload,"archive")=="all","MCP search did not apply all/all defaults");f.ReadOnly();
        });
        check("Work native MCP rejects non-string filters and non-integer numeric inputs before owner access",()=>{
            var invalid=new object[]{new Dictionary<string,object>{{"query",true}},new Dictionary<string,object>{{"query",new[]{"title"}}},new Dictionary<string,object>{{"query",null}},new Dictionary<string,object>{{"projectId",12}},new Dictionary<string,object>{{"scope",true}},new Dictionary<string,object>{{"archive",true}},new Dictionary<string,object>{{"cursor",true}},new Dictionary<string,object>{{"limit",true}},new Dictionary<string,object>{{"limit","1"}},new Dictionary<string,object>{{"limit",1.5}},new Dictionary<string,object>{{"limit",null}},new Dictionary<string,object>{{"unrecognizedFilter","value"}}};
            foreach(object fields in invalid){
                var f=new Fixture(root);var args=Json.Obj(fields);args["session"]=f.Session.Token;args["instance"]=f.Owner.Id;if(!args.ContainsKey("scope"))args["scope"]="all";if(!args.ContainsKey("archive"))args["archive"]="all";
                var reply=f.Mcp("search_instance_work_conversations",args);Assert(Object.Equals(Json.Get(Json.Get(reply,"result"),"isError"),true),"A schema-invalid Work search was accepted: "+Json.Write(fields));Assert(f.Calls.Count==0,"A schema-invalid Work search reached the owner");f.ReadOnly();
            }
        });
        check("Work native MCP tools declare read-only bounded parameters and explicit history limitations",()=>{
            var tools=RelayMcp.Tools().Select(Obj).ToArray();
            foreach(string name in new[]{"list_instance_work_projects","search_instance_work_conversations","read_instance_work_conversation"}){
                var tool=tools.Single(value=>Text(value,"name")==name);object schema=Json.Get(tool,"inputSchema"),annotations=Json.Get(tool,"annotations");
                Assert(Object.Equals(Json.Get(annotations,"readOnlyHint"),true)&&Object.Equals(Json.Get(annotations,"destructiveHint"),false)&&Object.Equals(Json.Get(schema,"additionalProperties"),false),"New Work tool widened writes or accepted unspecified inputs");
            }
            var search=tools.Single(value=>Text(value,"name")=="search_instance_work_conversations");string description=Text(search,"description");Assert(description.IndexOf("Older active",StringComparison.OrdinalIgnoreCase)>=0&&description.IndexOf("NOT exposed",StringComparison.OrdinalIgnoreCase)>=0,"MCP search omitted its native active-history limitation");
            var read=tools.Single(value=>Text(value,"name")=="read_instance_work_conversation");Assert(Text(read,"description").Contains("contentComplete is false")&&Json.Number(Json.Get(Json.Get(Json.Get(Json.Get(read,"inputSchema"),"properties"),"maxChars"),"maximum"))==20000,"MCP read advertised unbounded or full source content");
        });
        check("Work native catalog refuses malformed scope combinations before native transport",()=>{
            var f=new Fixture(root);Refused(()=>f.Catalog(scope:"unknown"));Refused(()=>f.Catalog(archive:"unknown"));Refused(()=>f.Catalog(scope:"project"));Refused(()=>f.Catalog(project:"g-p-certivan",scope:"unassigned"));Refused(()=>f.Catalog(query:"bad\nquery"));Refused(()=>f.Catalog(limit:0));Refused(()=>f.Catalog(limit:51));
            Assert(f.Calls.Count==0,"Invalid catalog request reached owner tools");f.ReadOnly();
        });
        check("Work native catalog cancellation prevents reading a pending archive page",()=>{
            var f=new Fixture(root);using(var cancelled=new CancellationTokenSource()){
                cancelled.Cancel();try{f.Catalog(archive:"archived",token:cancelled.Token);}catch(OperationCanceledException){Assert(f.Calls.Count==0,"Cancelled archive request reached native transport");f.ReadOnly();return;}
                throw new Exception("Cancelled catalog request was accepted");
            }
        });
    }
}
