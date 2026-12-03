using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Creezio.Switcher;

// Explicit read-only acceptance probe. Secrets arrive on hidden stdin only.
// No window launch, model turn, credential or policy mutation. Uses the archived
// technical context receipt; no context creation operation is exposed here.
// Run beside the portable payload with the same .NET Framework 4.8 .exe.config
// as CreezioRelay.exe, so native process/window checks use its supported runtime.
internal static class WorkConversationNativeProbe
{
    [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int kind);
    [DllImport("kernel32.dll")] private static extern bool GetConsoleMode(IntPtr handle,out uint mode);
    [DllImport("kernel32.dll")] private static extern bool SetConsoleMode(IntPtr handle,uint mode);
    private static string Input()
    {
        IntPtr handle=GetStdHandle(-10);uint mode;bool console=GetConsoleMode(handle,out mode);
        if(console&&!SetConsoleMode(handle,mode&~4u))throw new InvalidOperationException("Hidden input unavailable.");
        try{Console.WriteLine("Ready for read-only Work probe JSON (hidden input).");return Console.ReadLine();}
        finally{if(console)SetConsoleMode(handle,mode);}
    }
    private static void Emit(object value)
    {
        string encoded=Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(Json.Write(value)));
        for(int offset=0;offset<encoded.Length;offset+=60)Console.WriteLine("RESULT:"+encoded.Substring(offset,Math.Min(60,encoded.Length-offset)));
        Console.WriteLine("RESULT_END");
    }
    public static int Main()
    {
        try{
            var input=Json.Read<object>(Input());var store=new RelayStore(RelayStore.DefaultRoot);
            string home=Json.Str(Json.Get(input,"home")),key=Json.Str(Json.Get(input,"session"));
            var session=RelaySessions.Resolve(store,key,home);
            var policy=ToolAccessPolicy.Read(store);if(!policy.Enabled)throw new InvalidOperationException("Explicit global access is required for this probe.");
            var accounts=new AccountService(Path.GetDirectoryName(store.Root));var owner=NamedInstances.Resolve(accounts,Json.Str(Json.Get(input,"instance")));NamedInstances.VerifyAccount(accounts,owner);
            string account=owner.AccountKey,ownerHome=accounts.Instances.Home(owner);
            if(new[]{"adopt-service-context","service-mcp-read","activate-relay","inspect-work-project","inspect-work-routing","catalog-acceptance","attachment-acceptance"}.Contains(Json.Str(Json.Get(input,"operation")))){
                var runtime=accounts.Instances.Runtime.Probe(owner);
                var selected=new WorkConversationOwner{Id=owner.Id,Name=owner.Name,Account=account,Home=ownerHome,DesktopPid=runtime.DesktopPid,DesktopStarted=runtime.DesktopStartTicks};
                Action verify=()=>{
                    var caller=RelaySessions.Resolve(store,key,home);var fresh=ToolAccessPolicy.Read(store);var currentAccounts=new AccountService(Path.GetDirectoryName(store.Root));var current=NamedInstances.Resolve(currentAccounts,owner.Id);NamedInstances.VerifyAccount(currentAccounts,current);var state=currentAccounts.Instances.Runtime.Probe(current);
                    if(caller.Account!=session.Account||caller.Thread!=session.Thread||caller.Channel!=session.Channel||caller.RuntimeId!=session.RuntimeId||!RelayStore.SamePath(caller.Home,session.Home)||!fresh.Enabled||fresh.Revision!=policy.Revision||current.AccountKey!=account||!RelayStore.SamePath(currentAccounts.Instances.Home(current),ownerHome)||state.DesktopPid!=selected.DesktopPid||state.DesktopStartTicks!=selected.DesktopStarted||!DesktopRuntime.SameProcess(state.DesktopPid,state.DesktopStartTicks))throw new InvalidOperationException("Caller, grant or owner changed during Work acceptance.");
                };
                verify();
                if(Json.Str(Json.Get(input,"operation"))=="inspect-work-routing"){
                    using(var rpc=new HeadlessRpc(accounts.Settings.CodexExecutable,ownerHome,account))
                    using(var tracking=new HeadlessProcesses(store,rpc,ownerHome,account)){
                        var native=rpc.Call("account/read",new{refreshToken=false},CancellationToken.None).GetAwaiter().GetResult();verify();
                        Emit(new{state="native_routing",fields=Json.Obj(native).Keys.ToArray(),workspaceRouting=Json.Get(native,"workspaceRouting")});return 0;
                    }
                }
                if(Json.Str(Json.Get(input,"operation"))=="inspect-work-project"){
                    string context=new WorkReadContexts(store).Existing(selected);
                    if(String.IsNullOrEmpty(context))throw new InvalidOperationException("The existing Work read context is unavailable; no new context created.");
                    string pipe;
                    using(var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(50)))
                    using(var client=NamedInstances.OpenDesktop(store,accounts,owner,deadline.Token,out pipe)){
                        if(client.ServerPid!=selected.DesktopPid||client.ServerStartTicks!=selected.DesktopStarted)throw new InvalidOperationException("The native owner changed.");
                        verify();var catalog=client.Request("tools/list",new{threadStartKind="all"},deadline.Token).GetAwaiter().GetResult();verify();
                        var schemas=RelayEngine.Rows(Json.Get(catalog,"tools")).Where(t=>Json.Str(Json.Get(t,"namespace"))=="codex_app"&&new[]{"list_projects","list_threads"}.Contains(Json.Str(Json.Get(t,"name")))).ToArray();
                        if(schemas.Length!=2)throw new InvalidOperationException("Required native project metadata tools are unavailable.");
                        var projects=client.Call(context,"list_projects",new{},deadline.Token).GetAwaiter().GetResult();verify();
                        var threads=client.Call(context,"list_threads",new{limit=50},deadline.Token).GetAwaiter().GetResult();verify();
                        string requested=Json.Str(Json.Get(input,"project"));
                        if(String.IsNullOrWhiteSpace(requested))throw new InvalidOperationException("An exact project title is required for the bounded inventory.");
                        var matches=RelayEngine.Rows(Json.Get(projects,"projects")).Where(p=>Json.Str(Json.Get(p,"projectKind"))=="chatgpt"&&Json.Str(Json.Get(p,"label"))==requested).ToArray();
                        var ids=matches.Select(p=>Json.Str(Json.Get(p,"projectId"))).Where(id=>!String.IsNullOrEmpty(id)).ToArray();
                        var rows=RelayEngine.Rows(Json.Get(threads,"pinnedThreads")).Concat(RelayEngine.Rows(Json.Get(threads,"threads"))).Where(t=>Json.Str(Json.Get(t,"kind"))=="chatgpt"&&ids.Contains(Json.Str(Json.Get(t,"projectId")))).ToArray();
                        Emit(new{state="native_project_inventory",instance=owner.Name,schemas=schemas.Select(s=>new{name=Json.Str(Json.Get(s,"name")),inputSchema=Json.Get(s,"inputSchema")}).ToArray(),projectResultFields=Json.Obj(projects).Keys.ToArray(),projects=matches,threads=rows,recentUnpinnedCount=RelayEngine.Rows(Json.Get(threads,"threads")).Count(),unavailableSources=Json.Get(threads,"unavailableSources"),unavailableHosts=Json.Get(threads,"unavailableHosts")});return 0;
                    }
                }
                if(Json.Str(Json.Get(input,"operation"))=="activate-relay"){
                    var installed=RelayIntegration.Install(store,home,accounts.Settings.CodexExecutable,false,CancellationToken.None).GetAwaiter().GetResult();verify();
                    Emit(new{state="relay_activated",version=RelayWorker.Version,healthy=installed.Healthy,status=installed.Status,installedVersion=installed.InstalledVersion});return installed.Healthy?0:1;
                }
                if(Json.Str(Json.Get(input,"operation"))=="adopt-service-context"){
                    var receipt=store.ReadRecord<object>("work-read-probe-context.dpapi");
                    if(Json.Str(Json.Get(receipt,"instance"))!=owner.Id||Json.Str(Json.Get(receipt,"account"))!=account||!RelayStore.SamePath(Json.Str(Json.Get(receipt,"home")),ownerHome)||!Object.Equals(Json.Get(receipt,"archived"),true)||Json.Str(Json.Get(receipt,"purpose"))!="read-only-work-probe-no-turn")throw new InvalidOperationException("Archived acceptance context receipt mismatch.");
                    new WorkReadContexts(store).AdoptVerifiedContext(selected,Json.Str(Json.Get(receipt,"threadId")),verify,CancellationToken.None).GetAwaiter().GetResult();
                }
                // Exercise the actual MCP argument/session/dispatch boundary.
                var mcp=new RelayMcp(store,home);
                mcp.Handle(Json.Read<object>(Json.Write(new{jsonrpc="2.0",id=1,method="initialize",@params=new{protocolVersion="2025-11-25"}})),CancellationToken.None).GetAwaiter().GetResult();
                Func<string,object,object> call=(name,args)=>{
                    var request=Json.Read<object>(Json.Write(new{jsonrpc="2.0",id=2,method="tools/call",@params=new{name=name,arguments=args}}));
                    var envelope=Json.Read<object>(Json.Write(mcp.Handle(request,CancellationToken.None).GetAwaiter().GetResult()));
                    var result=Json.Get(envelope,"result");
                    if(Object.Equals(Json.Get(result,"isError"),true)||Json.Get(envelope,"error")!=null)throw new InvalidOperationException("Work MCP acceptance refused: "+Json.Str(Json.Get(RelayEngine.Rows(Json.Get(result,"content")).FirstOrDefault(),"text")));
                    string payload=Json.Str(Json.Get(RelayEngine.Rows(Json.Get(result,"content")).FirstOrDefault(),"text"));
                    if(String.IsNullOrWhiteSpace(payload))throw new InvalidOperationException("Work MCP acceptance returned no payload.");
                    return Json.Read<object>(payload);
                };
                if(Json.Str(Json.Get(input,"operation"))=="attachment-acceptance"){
                    string wanted=Json.Str(Json.Get(input,"project"));
                    var projects=call("list_instance_work_projects",new{session=key,instance=owner.Id});
                    var matches=RelayEngine.Rows(Json.Get(projects,"projects")).Where(p=>Json.Str(Json.Get(p,"title"))==wanted).ToArray();
                    if(matches.Length!=1)throw new InvalidOperationException("The exact project was not uniquely confirmed.");
                    var catalog=call("search_instance_work_conversations",new{session=key,instance=owner.Id,scope="project",projectId=Json.Str(Json.Get(matches[0],"id")),archive="active",limit=3});
                    var checks=new List<object>();int available=0;
                    foreach(object row in RelayEngine.Rows(Json.Get(catalog,"conversations")).Take(3)){
                        var page=call("read_instance_work_conversation",new{session=key,instance=owner.Id,threadId=Json.Str(Json.Get(row,"id")),catalogToken=Json.Str(Json.Get(row,"catalogToken")),turnLimit=1,maxChars=100});
                        object summary=Json.Get(page,"attachmentSummary");var files=RelayEngine.Rows(Json.Get(page,"attachments")).ToArray();
                        if(summary==null||!Object.Equals(Json.Get(page,"attachmentsComplete"),false)||!Object.Equals(Json.Get(summary,"complete"),false)||Json.Str(Json.Get(summary,"coverage"))!="latest_native_user_uploads"||!Object.Equals(Json.Get(summary,"temporary"),true)||!Object.Equals(Json.Get(summary,"firstPageOnly"),true)||!Object.Equals(Json.Get(page,"attachmentsNotIncluded"),files.Length==0)||files.Length>10)throw new InvalidOperationException("Attachment MCP contract mismatch.");
                        if(Json.Write(files)!=Json.Write(Json.Get(Json.Get(page,"conversation"),"attachments")))throw new InvalidOperationException("Native attachment paths were not normalized consistently.");
                        foreach(object file in files){if(!File.Exists(Json.Str(Json.Get(file,"path")))||!Object.Equals(Json.Get(file,"temporary"),true))throw new InvalidOperationException("Materialized native attachment unavailable.");}
                        available+=files.Length;checks.Add(new{title=Json.Str(Json.Get(row,"title")),attachmentSummary=summary,availableCount=files.Length});
                    }
                    verify();Emit(new{state="native_attachment_acceptance",version=RelayWorker.Version,project=wanted,readCount=checks.Count,availableCount=available,checks=checks.ToArray(),complete=false,contentComplete=false});return checks.Count>0?0:1;
                }
                if(Json.Str(Json.Get(input,"operation"))=="catalog-acceptance"){
                    string wanted=Json.Str(Json.Get(input,"project"));
                    var projectList=call("list_instance_work_projects",new{session=key,instance=owner.Id});
                    var matches=RelayEngine.Rows(Json.Get(projectList,"projects")).Where(p=>Json.Str(Json.Get(p,"title"))==wanted).ToArray();
                    if(matches.Length!=1)throw new InvalidOperationException("The exact project was not uniquely confirmed.");
                    string projectId=Json.Str(Json.Get(matches[0],"id")),context=new WorkReadContexts(store).Existing(selected),pipe;
                    if(String.IsNullOrEmpty(context))throw new InvalidOperationException("The archived technical context is unavailable.");
                    var controlRecent=new List<object>();var controlArchive=new List<object>();
                    using(var client=NamedInstances.OpenDesktop(store,accounts,owner,CancellationToken.None,out pipe)){
                        verify();var native=client.Call(context,"list_threads",new{limit=50},CancellationToken.None).GetAwaiter().GetResult();verify();
                        if(RelayEngine.Rows(Json.Get(native,"unavailableSources")).Any()||RelayEngine.Rows(Json.Get(native,"unavailableHosts")).Any())throw new InvalidOperationException("Native control source unavailable.");
                        controlRecent.AddRange(RelayEngine.Rows(Json.Get(native,"threads")).Concat(RelayEngine.Rows(Json.Get(native,"pinnedThreads"))).Where(t=>Json.Str(Json.Get(t,"kind"))=="chatgpt"));
                        string archiveCursor=null;var seen=new HashSet<string>(StringComparer.Ordinal);int pages=0;
                        do{
                            if(++pages>256)throw new InvalidOperationException("Native control archive pagination exceeded the acceptance bound.");
                            var args=new Dictionary<string,object>{{"source","chatgpt"},{"limit",50}};if(archiveCursor!=null)args["cursor"]=archiveCursor;
                            native=client.Call(context,"list_archived_threads",args,CancellationToken.None).GetAwaiter().GetResult();verify();
                            controlArchive.AddRange(RelayEngine.Rows(Json.Get(native,"threads")));archiveCursor=Json.Get(native,"nextCursor") as string;
                            if(archiveCursor!=null&&!seen.Add(archiveCursor))throw new InvalidOperationException("Native archive control repeated a cursor.");
                        }while(archiveCursor!=null);
                    }
                    Func<string,string,string,object[]> walk=(scope,archive,query)=>{
                        var rows=new List<object>();string cursor=null;var cursors=new HashSet<string>(StringComparer.Ordinal);int pages=0;
                        do{
                            if(++pages>512)throw new InvalidOperationException("MCP pagination exceeded the acceptance bound.");
                            var args=new Dictionary<string,object>{{"session",key},{"instance",owner.Id},{"scope",scope},{"archive",archive},{"limit",7}};
                            if(scope=="project")args["projectId"]=projectId;if(query!=null)args["query"]=query;if(cursor!=null)args["cursor"]=cursor;
                            var page=call("search_instance_work_conversations",args);rows.AddRange(RelayEngine.Rows(Json.Get(page,"conversations")));
                            bool more=Object.Equals(Json.Get(page,"hasMore"),true);cursor=Json.Get(page,"nextCursor") as string;
                            if(more!=(cursor!=null)||cursor!=null&&!cursors.Add(cursor))throw new InvalidOperationException("MCP catalog pagination did not advance.");
                            if(archive!="archived"&&Object.Equals(Json.Get(page,"complete"),true))throw new InvalidOperationException("MCP falsely claimed exhaustive active coverage.");
                            if(archive=="archived"&&!more&&!Object.Equals(Json.Get(page,"complete"),true))throw new InvalidOperationException("MCP did not confirm archive EOF.");
                        }while(cursor!=null);
                        return rows.ToArray();
                    };
                    var projectRows=walk("project","all",null);var unassigned=walk("unassigned","all",null);var archives=walk("all","archived",null);
                    Func<IEnumerable<object>,string[]> ids=rows=>rows.Select(r=>Json.Str(Json.Get(r,"id"))).Distinct().OrderBy(id=>id,StringComparer.Ordinal).ToArray();
                    var expected=controlRecent.Concat(controlArchive).ToArray();
                    if(!ids(projectRows).SequenceEqual(ids(expected.Where(t=>Json.Str(Json.Get(t,"projectId"))==projectId)))||!ids(unassigned).SequenceEqual(ids(expected.Where(t=>String.IsNullOrEmpty(Json.Str(Json.Get(t,"projectId"))))))||!ids(archives).SequenceEqual(ids(controlArchive)))throw new InvalidOperationException("MCP catalog differs from the native reference inventory.");
                    int readPages=0,readItems=0,truncated=0,readCount=0;var failures=new List<object>();
                    Action<object> readAll=row=>{
                        string id=Json.Str(Json.Get(row,"id")),receipt=Json.Str(Json.Get(row,"catalogToken")),cursor=null;var cursors=new HashSet<string>(StringComparer.Ordinal);int pages=0;
                        do{
                            if(++pages>512)throw new InvalidOperationException("Read pagination exceeded the acceptance bound.");
                            var args=new Dictionary<string,object>{{"session",key},{"instance",owner.Id},{"threadId",id},{"catalogToken",receipt},{"turnLimit",8},{"maxChars",20000}};if(cursor!=null)args["cursor"]=cursor;
                            var page=call("read_instance_work_conversation",args);
                            if(!Object.Equals(Json.Get(page,"contentComplete"),false))throw new InvalidOperationException("Native read falsely claimed complete content.");
                            readPages++;truncated+=RelayEngine.Rows(Json.Get(page,"truncatedMessageIds")).Count();readItems+=RelayEngine.Rows(Json.Get(Json.Get(page,"conversation"),"turns")).Sum(t=>RelayEngine.Rows(Json.Get(t,"items")).Count());
                            bool more=Object.Equals(Json.Get(page,"hasMore"),true);cursor=Json.Get(page,"nextCursor") as string;if(more!=(cursor!=null)||cursor!=null&&!cursors.Add(cursor))throw new InvalidOperationException("Native read pagination did not advance.");
                        }while(cursor!=null);
                        readCount++;
                    };
                    foreach(object row in projectRows.GroupBy(r=>Json.Str(Json.Get(r,"id"))).Select(g=>g.First())){
                        try{readAll(row);}catch(Exception error){verify();failures.Add(new{id=Json.Str(Json.Get(row,"id")),title=Json.Str(Json.Get(row,"title")),error=Program.SafeError(error)});}
                    }
                    object outside=unassigned.FirstOrDefault(r=>Object.Equals(Json.Get(r,"archived"),true))??unassigned.FirstOrDefault();
                    object outsideProof=null;if(outside!=null){int before=readCount;try{readAll(outside);outsideProof=new{title=Json.Str(Json.Get(outside,"title")),archived=Json.Get(outside,"archived"),read=readCount>before};}catch(Exception error){verify();outsideProof=new{title=Json.Str(Json.Get(outside,"title")),error=Program.SafeError(error)};}}
                    verify();Emit(new{state="native_catalog_acceptance",version=RelayWorker.Version,project=wanted,projectId=projectId,exposedProjectConversations=ids(projectRows).Length,unassignedConversations=ids(unassigned).Length,archivedConversations=ids(archives).Length,nativeReferenceMatched=true,projectReadCount=readCount-(outsideProof!=null&&Object.Equals(Json.Get(Json.Read<object>(Json.Write(outsideProof)),"read"),true)?1:0),readPages=readPages,visibleItems=readItems,truncatedMessageCount=truncated,failures=failures.ToArray(),outsideProjectSample=outsideProof,activeInventoryComplete=false,contentComplete=false});return failures.Count==0?0:1;
                }
                var listed=call("list_instance_work_conversations",new{session=key,instance=owner.Id,query="Certivan",limit=50});
                string target=Json.Str(Json.Get(input,"threadId"));
                object read=null;if(target.Length>0)read=call("read_instance_work_conversation",new{session=key,instance=owner.Id,threadId=target,turnLimit=1,maxChars=1000});
                verify();Emit(new{state="work_service_verified",version=RelayWorker.Version,listed=listed,read=read});return 0;
            }
            throw new InvalidOperationException("Unknown acceptance operation.");
        }catch(Exception error){Emit(new{state="failed",error=Program.SafeError(error),errorType=error.GetType().Name,innerType=error.InnerException==null?null:error.InnerException.GetType().Name});return 1;}
    }
}
