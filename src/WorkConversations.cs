using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Creezio.Switcher
{
    internal sealed class WorkConversationOwner
    {
        internal string Id,Name,Account,Home,AnchorThreadId;
        internal int DesktopPid;
        internal long DesktopStarted;
    }

    internal sealed class WorkConversationDependencies
    {
        internal Func<RelaySession,ToolAccessPolicyState> Authorize=null;
        internal Func<string,WorkConversationOwner> Pin=null;
        internal Func<WorkConversationOwner,string,object,CancellationToken,Task<object>> Call=null;
        internal Func<WorkConversationOwner,Action,CancellationToken,Task<string>> EnsureContext=null;
        internal Func<DateTime> UtcNow=null;
    }

    internal sealed class WorkNativeConversationRow
    {
        public string Id {get;set;} public string Title {get;set;} public string ProjectId {get;set;}
        public bool Archived {get;set;}
    }
    internal sealed class WorkNativeCatalogCursor
    {
        public string Filters {get;set;} public string Stage {get;set;} public int RecentOffset {get;set;}
        public string RecentHash {get;set;} public string NativeCursor {get;set;} public string LastPageHash {get;set;}
        public Dictionary<string,string> RecentRows {get;set;} public Dictionary<string,string> LastRows {get;set;}
        public List<string> ArchiveCursorHashes {get;set;}
    }
    internal sealed class WorkNativeConversationProof
    {
        public WorkNativeConversationRow Row {get;set;}
    }
    internal sealed class WorkNativeReadCursor
    {
        public string ThreadId {get;set;} public string CatalogHash {get;set;} public string NativeCursor {get;set;}
        public List<string> CursorHashes {get;set;}
    }

    // Read through the already open owner's desktop. When needed, the helper
    // registers one empty archived execution context; it never starts a turn.
    internal sealed class WorkConversations
    {
        private const int SidebarLimit=50;
        private readonly RelayStore store;
        private readonly WorkConversationDependencies dependencies;
        private readonly WorkReadContexts contexts;
        private readonly WorkNativeTokens nativeTokens;

        internal WorkConversations(RelayStore value,WorkConversationDependencies adapters=null)
        {
            if(value==null)throw new ArgumentNullException("value");store=value;
            dependencies=adapters??new WorkConversationDependencies();contexts=new WorkReadContexts(store);
            nativeTokens=new WorkNativeTokens(store.Root,()=>dependencies.UtcNow==null?DateTime.UtcNow:dependencies.UtcNow());
        }

        private static void Bound(string value,int maximum,string message,bool optional=false)
        {
            if((!optional&&String.IsNullOrWhiteSpace(value))||(value!=null&&(value.Length>maximum||value.Any(Char.IsControl))))throw new InvalidOperationException(message);
        }

        private ToolAccessPolicyState Authorize(RelaySession session)
        {
            if(session==null)throw new InvalidOperationException("Une session du relais verifiee est obligatoire.");
            if(dependencies.Authorize!=null)return dependencies.Authorize(session);
            var current=RelaySessions.Resolve(store,session.Token,session.Home);
            if(current.Channel!=session.Channel||current.Thread!=session.Thread||current.Account!=session.Account||current.RuntimeId!=session.RuntimeId||!RelayStore.SamePath(current.Home,session.Home))throw new InvalidOperationException("La session du chat appelant a change.");
            return ToolAccessPolicy.Read(store);
        }

        private WorkConversationOwner Pin(string instance)
        {
            if(dependencies.Pin!=null)return dependencies.Pin(instance);
            var accounts=new AccountService(Path.GetDirectoryName(store.Root));
            var selected=NamedInstances.Resolve(accounts,instance);NamedInstances.VerifyAccount(accounts,selected);
            string home=accounts.Instances.Home(selected);var state=accounts.Instances.Runtime.Probe(selected);
            // Runtime phases can lag behind a ready desktop endpoint. Match
            // OpenDesktop's admission; every tool call still proves the exact
            // native pipe owner PID/start, in addition to this process check.
            if(!state.Running||state.DesktopPid<=0||state.DesktopStartTicks<=0||state.Phase=="unknown"||!DesktopRuntime.SameProcess(state.DesktopPid,state.DesktopStartTicks))throw new InvalidOperationException("Ouvrez l'instance proprietaire pour lire ses discussions ChatGPT Work.");
            var owner=new WorkConversationOwner{Id=selected.Id,Name=selected.Name,Account=selected.AccountKey,Home=home,DesktopPid=state.DesktopPid,DesktopStarted=state.DesktopStartTicks};
            owner.AnchorThreadId=contexts.Existing(owner);if(!String.IsNullOrEmpty(owner.AnchorThreadId))return owner;
            var anchor=store.Channels().Where(c=>c.Enabled&&AgentProviders.Kind(c)=="codex"&&c.AccountKey==selected.AccountKey&&RelayStore.SamePath(c.Home,home)&&c.ServerPid==state.DesktopPid&&c.ServerStartTicks==state.DesktopStartTicks&&!String.IsNullOrWhiteSpace(c.AnchorThreadId)).OrderBy(c=>c.Id,StringComparer.Ordinal).FirstOrDefault();
            owner.AnchorThreadId=anchor==null?null:anchor.AnchorThreadId;return owner;
        }

        private static bool SameOwner(WorkConversationOwner expected,WorkConversationOwner actual,bool requireAnchor)
        {
            return actual!=null&&expected.Id==actual.Id&&expected.Account==actual.Account&&RelayStore.SamePath(expected.Home,actual.Home)&&expected.DesktopPid==actual.DesktopPid&&expected.DesktopStarted==actual.DesktopStarted&&(!requireAnchor||(!String.IsNullOrEmpty(expected.AnchorThreadId)&&expected.AnchorThreadId==actual.AnchorThreadId));
        }

        private static bool CrossInstance(RelaySession session,WorkConversationOwner owner)
        {
            if(owner==null||String.IsNullOrWhiteSpace(owner.Id)||String.IsNullOrWhiteSpace(owner.Home)||String.IsNullOrWhiteSpace(owner.Account)||owner.DesktopPid<=0||owner.DesktopStarted<=0)throw new InvalidOperationException("L'identite native de l'instance proprietaire n'est pas verifiable.");
            bool different=!RelayStore.SamePath(session.Home,owner.Home);
            if(!different&&session.Account!=owner.Account)throw new InvalidOperationException("Le profil proprietaire est lie a un autre compte que le chat appelant.");
            return different;
        }

        private void Verify(RelaySession session,WorkConversationOwner owner,ToolAccessPolicyState admission,bool requireAnchor=true)
        {
            var policy=Authorize(session);
            if(CrossInstance(session,owner)&&(policy==null||admission==null||!policy.Enabled||!admission.Enabled||policy.Revision!=admission.Revision))throw new InvalidOperationException("L'acces complet des ressources doit etre active pour lire les discussions d'une autre instance. Aucun partage ni regle n'a ete modifie.");
            if(!SameOwner(owner,Pin(owner.Id),requireAnchor))throw new InvalidOperationException("Le compte, le profil ou le processus proprietaire a change pendant la lecture.");
        }

        private async Task<object> NativeCall(WorkConversationOwner owner,string tool,object arguments,Action verify,CancellationToken token)
        {
            if(tool!="list_threads"&&tool!="read_thread"&&tool!="list_projects"&&tool!="list_archived_threads")throw new InvalidOperationException("Seules les listes et la lecture natives sont autorisees.");
            if(dependencies.Call!=null)return await dependencies.Call(owner,tool,arguments,token).ConfigureAwait(false);
            var accounts=new AccountService(Path.GetDirectoryName(store.Root));var instance=NamedInstances.Resolve(accounts,owner.Id);NamedInstances.VerifyAccount(accounts,instance);string pipe;
            using(var client=NamedInstances.OpenDesktop(store,accounts,instance,token,out pipe)){
                if(client.ServerPid!=owner.DesktopPid||client.ServerStartTicks!=owner.DesktopStarted)throw new InvalidOperationException("Le canal natif n'appartient plus a l'instance proprietaire.");
                token.ThrowIfCancellationRequested();verify();
                var catalog=await client.Request("tools/list",new{threadStartKind="all"},token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();verify();
                if(!RelayEngine.Rows(Json.Get(catalog,"tools")).Any(t=>Json.Str(Json.Get(t,"namespace"))=="codex_app"&&Json.Str(Json.Get(t,"name"))==tool))throw new InvalidOperationException("La version native n'expose pas l'outil de lecture demande. Aucun autre protocole n'a ete utilise.");
                token.ThrowIfCancellationRequested();verify();
                var result=await client.Call(owner.AnchorThreadId,tool,arguments,token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();verify();return result;
            }
        }

        private async Task<object> Call(RelaySession session,WorkConversationOwner owner,ToolAccessPolicyState admission,string tool,object arguments,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();Verify(session,owner,admission);
            var result=await NativeCall(owner,tool,arguments,()=>Verify(session,owner,admission),token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();Verify(session,owner,admission);return result;
        }

        private WorkConversationOwner Admit(RelaySession session,string instance,out ToolAccessPolicyState admission)
        {
            Bound(instance,200,"Indiquez une instance proprietaire valide.");admission=Authorize(session);var owner=Pin(instance);Verify(session,owner,admission,false);return owner;
        }

        private async Task<WorkConversationOwner> Ready(RelaySession session,WorkConversationOwner owner,ToolAccessPolicyState admission,CancellationToken token)
        {
            if(String.IsNullOrEmpty(owner.AnchorThreadId)){
                Action verify=()=>Verify(session,owner,admission,false);
                string id=dependencies.EnsureContext==null?await contexts.Ensure(owner,verify,token).ConfigureAwait(false):await dependencies.EnsureContext(owner,verify,token).ConfigureAwait(false);
                // Do not mutate the caller's or injected owner's snapshot.
                owner=new WorkConversationOwner{Id=owner.Id,Name=owner.Name,Account=owner.Account,Home=owner.Home,DesktopPid=owner.DesktopPid,DesktopStarted=owner.DesktopStarted,AnchorThreadId=id};
            }
            token.ThrowIfCancellationRequested();Verify(session,owner,admission);return owner;
        }

        private static object[] SidebarRows(object result)
        {
            foreach(string field in new[]{"threads","pinnedThreads"}){
                object data=Json.Get(result,field);
                if(!(data is IEnumerable)||data is string||data is IDictionary)throw new InvalidOperationException("Le format de la liste native a change ; les discussions Work ne peuvent pas etre confirmees.");
            }
            if(RelayEngine.Rows(Json.Get(result,"unavailableSources")).Any()||RelayEngine.Rows(Json.Get(result,"unavailableHosts")).Any())throw new InvalidOperationException("La liste native est partiellement indisponible ; la lecture Work n'est pas verifiable.");
            return RelayEngine.Rows(Json.Get(result,"pinnedThreads")).Concat(RelayEngine.Rows(Json.Get(result,"threads"))).ToArray();
        }

        private static string NativeId(object row)
        {
            string id=Json.Str(Json.Get(row,"id")),legacy=Json.Str(Json.Get(row,"threadId"));
            if(id.Length>0&&legacy.Length>0&&id!=legacy)throw new InvalidOperationException("La liste native contient une identite de discussion incoherente.");
            if(id.Length==0)id=legacy;Bound(id,200,"La liste native contient une identite de discussion invalide.");return id;
        }

        private static object[] ConfirmedRows(object result)
        {
            // `kind` is the native backing discriminator. A title, a missing
            // source, a UUID or a local rollout never proves a ChatGPT backing.
            // ChatGPT and Work share this backing; no undocumented Work subtype
            // is inferred when the native sidebar does not provide one.
            var sidebar=SidebarRows(result);
            var rows=sidebar.Where(row=>Json.Str(Json.Get(row,"kind"))=="chatgpt").ToArray();
            var seen=new HashSet<string>(StringComparer.Ordinal);var confirmed=new List<object>();
            foreach(var row in rows){string id=NativeId(row);if(!seen.Add(id))continue;
                if(sidebar.Any(other=>Json.Str(Json.Get(other,"kind"))!="chatgpt"&&(Json.Str(Json.Get(other,"id"))==id||Json.Str(Json.Get(other,"threadId"))==id)))throw new InvalidOperationException("La liste native attribue plusieurs backings au meme identifiant ; la lecture est refusee.");
                confirmed.Add(row);
            }
            return confirmed.ToArray();
        }

        internal async Task<object> List(RelaySession session,string instance,string query,int limit,CancellationToken token)
        {
            Bound(query,200,"Recherche de discussion trop longue ou invalide.",true);
            if(limit<1||limit>SidebarLimit)throw new InvalidOperationException("La liste native accepte entre 1 et 50 discussions recentes.");
            ToolAccessPolicyState admission;var owner=Admit(session,instance,out admission);
            owner=await Ready(session,owner,admission,token).ConfigureAwait(false);
            var result=await Call(session,owner,admission,"list_threads",new{limit=SidebarLimit},token).ConfigureAwait(false);var rows=ConfirmedRows(result);
            var filtered=rows.Where(row=>String.IsNullOrEmpty(query)||Json.Str(Json.Get(row,"title")).IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0).ToArray();
            Verify(session,owner,admission);
            return new{instanceId=owner.Id,conversations=filtered.Take(limit).Select(row=>new{id=NativeId(row),title=Json.Str(Json.Get(row,"title")),kind="chatgpt"}).ToArray(),coverage="recent_native_sidebar",nextCursor=(string)null,truncated=filtered.Length>limit||RelayEngine.Rows(Json.Get(result,"threads")).Count()>=SidebarLimit,diagnostic=rows.Length==0?"Aucun backing ChatGPT confirme dans la liste native recente. Cette lecture ne prouve pas l'absence d'autres discussions Work.":"La liste native identifie le backing ChatGPT commun a Chat et Work ; elle ne distingue pas leur mode."};
        }

        internal async Task<object> Read(RelaySession session,string instance,string thread,string cursor,int turnLimit,int maxChars,CancellationToken token)
        {
            Bound(thread,200,"Indiquez l'identifiant exact d'une discussion Work.");Bound(cursor,4096,"Curseur natif invalide ou trop long.",true);
            if(turnLimit<1||turnLimit>8||maxChars<100||maxChars>20000)throw new InvalidOperationException("La lecture accepte entre 1 et 8 tours et entre 100 et 20 000 caracteres par element.");
            ToolAccessPolicyState admission;var owner=Admit(session,instance,out admission);
            owner=await Ready(session,owner,admission,token).ConfigureAwait(false);
            var listed=await Call(session,owner,admission,"list_threads",new{limit=SidebarLimit},token).ConfigureAwait(false);
            if(!ConfirmedRows(listed).Any(row=>NativeId(row)==thread))throw new InvalidOperationException("Cette discussion n'est pas confirmee avec un backing ChatGPT dans la liste native recente de cette instance. Aucun historique Codex ni autre compte n'a ete lu.");
            var arguments=new Dictionary<string,object>{{"threadId",thread},{"turnLimit",turnLimit},{"includeOutputs",false},{"maxOutputCharsPerItem",maxChars}};
            if(!String.IsNullOrEmpty(cursor))arguments["cursor"]=cursor;
            var result=await Call(session,owner,admission,"read_thread",arguments,token).ConfigureAwait(false);
            DirectMessages.RequireThread(result,thread);
            if(Json.Str(Json.Get(Json.Get(result,"thread"),"kind"))!="chatgpt")throw new InvalidOperationException("La reponse native n'a pas confirme le backing ChatGPT de cette discussion. Aucun historique Codex n'est retourne.");
            var files=WorkAttachments.Project(result,String.IsNullOrEmpty(cursor),token);
            token.ThrowIfCancellationRequested();Verify(session,owner,admission);
            return new{instanceId=owner.Id,threadId=thread,conversation=files.Conversation,completeness="unverified_native_history",contentComplete=false,truncatedMessageIds=TruncatedIds(result),attachments=files.Attachments,attachmentSummary=files.Summary,attachmentsComplete=false,attachmentsNotIncluded=files.NotIncluded};
        }

        private static string ProjectId(object row)
        {
            string id=Json.Str(Json.Get(row,"projectId"));
            if(id.Length==0)return null;
            if(!System.Text.RegularExpressions.Regex.IsMatch(id,@"\Ag-p-[A-Za-z0-9_-]{1,180}\z"))throw new InvalidOperationException("La liste native contient un projet ChatGPT non reconnu.");
            return id;
        }

        private string Binding(RelaySession session,WorkConversationOwner owner,ToolAccessPolicyState admission)
        {
            return WorkNativeTokens.Digest(owner.Id,owner.Account,Path.GetFullPath(owner.Home).TrimEnd('\\','/').ToUpperInvariant(),owner.DesktopPid.ToString(System.Globalization.CultureInfo.InvariantCulture),owner.DesktopStarted.ToString(System.Globalization.CultureInfo.InvariantCulture),owner.AnchorThreadId,session.Token,session.Channel,session.Thread,session.Account,Path.GetFullPath(session.Home).TrimEnd('\\','/').ToUpperInvariant(),session.RuntimeId,admission==null?null:admission.Revision,admission!=null&&admission.Enabled?"enabled":"disabled");
        }

        private static WorkNativeConversationRow ProjectRow(object row,bool archived)
        {
            string title=Json.Str(Json.Get(row,"title"));Bound(title,20000,"Le titre natif est trop long ou invalide.",true);
            object archiveFlag=Json.Get(row,"archived")??Json.Get(row,"is_archived");
            if(archiveFlag!=null&&(!(archiveFlag is bool)||(bool)archiveFlag!=archived))throw new InvalidOperationException("L'etat d'archivage natif est incoherent.");
            return new WorkNativeConversationRow{Id=NativeId(row),Title=title,ProjectId=ProjectId(row),Archived=archived};
        }

        private static string RowHash(WorkNativeConversationRow row)
        {return WorkNativeTokens.Digest(row.Id,row.Title,row.ProjectId,row.Archived?"archived":"active");}

        private static WorkNativeConversationRow[] CatalogRows(IEnumerable<object> rows,bool archived)
        {
            var result=new List<WorkNativeConversationRow>();var seen=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(object value in rows){if(Json.Str(Json.Get(value,"kind"))!="chatgpt")throw new InvalidOperationException("Le catalogue natif contient un backing autre que ChatGPT.");var row=ProjectRow(value,archived);string hash=RowHash(row),previous;if(seen.TryGetValue(row.Id,out previous)){if(previous!=hash)throw new InvalidOperationException("Le catalogue natif contient plusieurs identites contradictoires pour une discussion.");continue;}seen.Add(row.Id,hash);result.Add(row);}
            return result.ToArray();
        }

        private static void ArrayField(object result,string field)
        {
            object data=Json.Get(result,field);if(!(data is IEnumerable)||data is string||data is IDictionary)throw new InvalidOperationException("Le format du catalogue natif a change.");
            foreach(string unavailable in new[]{"unavailableSources","unavailableHosts"}){object values=Json.Get(result,unavailable);if(values!=null&&(!(values is IEnumerable)||values is string||values is IDictionary||RelayEngine.Rows(values).Any()))throw new InvalidOperationException("Le catalogue natif est partiellement indisponible ou sa disponibilite n'est pas verifiable.");}
        }

        private async Task<object[]> ProjectCatalog(RelaySession session,WorkConversationOwner owner,ToolAccessPolicyState admission,CancellationToken token)
        {
            object result=await Call(session,owner,admission,"list_projects",new{},token).ConfigureAwait(false);ArrayField(result,"projects");
            var projects=new List<object>();var seen=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(object value in RelayEngine.Rows(Json.Get(result,"projects"))){if(Json.Str(Json.Get(value,"projectKind"))!="chatgpt")continue;string id=ProjectId(value),title=Json.Str(Json.Get(value,"label"));if(id==null)throw new InvalidOperationException("Un projet ChatGPT natif ne comporte pas d'identifiant.");Bound(title,20000,"Le titre du projet natif est invalide.",true);string previous;if(seen.TryGetValue(id,out previous)){if(previous!=title)throw new InvalidOperationException("Le catalogue natif contient un projet contradictoire.");continue;}seen.Add(id,title);projects.Add(new{id=id,projectId=id,title=title});}
            return projects.ToArray();
        }

        internal async Task<object> Projects(RelaySession session,string instance,CancellationToken token)
        {
            ToolAccessPolicyState admission;var owner=Admit(session,instance,out admission);owner=await Ready(session,owner,admission,token).ConfigureAwait(false);
            var projects=await ProjectCatalog(session,owner,admission,token).ConfigureAwait(false);Verify(session,owner,admission);
            return new{instanceId=owner.Id,projects=projects,coverage="native_chatgpt_projects"};
        }

        private static bool Matches(WorkNativeConversationRow row,string query,string project,string scope)
        {return (String.IsNullOrEmpty(query)||row.Title.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0)&&(scope=="all"||scope=="project"&&row.ProjectId==project||scope=="unassigned"&&row.ProjectId==null);}

        private object OutputRow(WorkNativeConversationRow row,string binding)
        {return new{id=row.Id,title=row.Title,kind="chatgpt",projectId=row.ProjectId,archived=row.Archived,catalogToken=nativeTokens.Encode("conversation",binding,new WorkNativeConversationProof{Row=row})};}

        internal async Task<object> Catalog(RelaySession session,string instance,string query,string projectId,string scope,string archive,string cursor,int limit,CancellationToken token)
        {
            Bound(query,200,"Recherche de discussion trop longue ou invalide.",true);Bound(cursor,WorkNativeTokens.MaximumLength,"Curseur de catalogue invalide.",true);
            if(scope!="all"&&scope!="project"&&scope!="unassigned")throw new InvalidOperationException("Le perimetre doit etre all, project ou unassigned.");
            if(archive!="all"&&archive!="active"&&archive!="archived")throw new InvalidOperationException("L'archivage doit etre all, active ou archived.");
            if(limit<1||limit>SidebarLimit)throw new InvalidOperationException("Le catalogue accepte entre 1 et 50 discussions par page.");
            if(scope=="project"){if(!System.Text.RegularExpressions.Regex.IsMatch(projectId??"",@"\Ag-p-[A-Za-z0-9_-]{1,180}\z"))throw new InvalidOperationException("Indiquez un identifiant exact de projet ChatGPT retourne par la liste des projets.");}
            else if(!String.IsNullOrEmpty(projectId))throw new InvalidOperationException("Un identifiant de projet exige le perimetre project.");
            ToolAccessPolicyState admission;var owner=Admit(session,instance,out admission);owner=await Ready(session,owner,admission,token).ConfigureAwait(false);string binding=Binding(session,owner,admission),filters=WorkNativeTokens.Digest(query,projectId,scope,archive);
            WorkNativeCatalogCursor state;
            if(String.IsNullOrEmpty(cursor))state=new WorkNativeCatalogCursor{Filters=filters,Stage=archive=="archived"?"archive":"recent",RecentOffset=0,RecentRows=new Dictionary<string,string>(StringComparer.Ordinal),LastRows=new Dictionary<string,string>(StringComparer.Ordinal),ArchiveCursorHashes=new List<string>()};
            else{state=nativeTokens.Decode<WorkNativeCatalogCursor>(cursor,"catalog",binding);if(state==null||state.Filters!=filters||(state.Stage!="recent"&&state.Stage!="archive")||state.RecentOffset<0||state.RecentRows==null||state.LastRows==null||state.ArchiveCursorHashes==null||state.Stage=="archive"&&archive=="active"||state.Stage=="recent"&&archive=="archived")throw new InvalidOperationException("Le curseur ne correspond pas aux filtres de recherche.");}
            if(scope=="project"){var projects=await ProjectCatalog(session,owner,admission,token).ConfigureAwait(false);if(!projects.Any(row=>Json.Str(Json.Get(Json.Read<object>(Json.Write(row)),"projectId"))==projectId))throw new InvalidOperationException("Ce projet ChatGPT n'est pas accessible dans l'instance selectionnee.");}
            WorkNativeConversationRow[] page;bool hasMore;
            if(state.Stage=="recent"){
                var result=await Call(session,owner,admission,"list_threads",new{limit=SidebarLimit},token).ConfigureAwait(false);
                // Inspect every duplicate before projecting; status/unread changes
                // deliberately do not invalidate a paging snapshot.
                ArrayField(result,"threads");var native=SidebarRows(result);ConfirmedRows(result);var rows=CatalogRows(native.Where(row=>Json.Str(Json.Get(row,"kind"))=="chatgpt"),false);
                string hash=WorkNativeTokens.Digest(rows.Select(RowHash).ToArray());if(state.RecentHash!=null&&state.RecentHash!=hash)throw new InvalidOperationException("Les discussions recentes ont change pendant la pagination. Recommencez la recherche.");state.RecentHash=hash;
                var filtered=rows.Where(row=>Matches(row,query,projectId,scope)).ToArray();if(state.RecentOffset>filtered.Length)throw new InvalidOperationException("Le curseur recent depasse son catalogue.");page=filtered.Skip(state.RecentOffset).Take(limit).ToArray();state.RecentOffset+=page.Length;
                state.RecentRows=rows.ToDictionary(row=>row.Id,RowHash,StringComparer.Ordinal);
                hasMore=state.RecentOffset<filtered.Length||archive=="all";
                if(state.RecentOffset>=filtered.Length&&archive=="all")state.Stage="archive";
            }else{
                var args=new Dictionary<string,object>{{"source","chatgpt"},{"limit",limit}};if(!String.IsNullOrEmpty(state.NativeCursor))args["cursor"]=state.NativeCursor;
                object result=await Call(session,owner,admission,"list_archived_threads",args,token).ConfigureAwait(false);ArrayField(result,"threads");
                object rawCursor=Json.Get(result,"nextCursor");if(rawCursor!=null&&!(rawCursor is string))throw new InvalidOperationException("Le curseur d'archives natif a change de format.");string next=rawCursor as string;Bound(next,4096,"Le curseur d'archives natif est invalide.",true);if(next!=null&&next.Length==0)throw new InvalidOperationException("Le curseur d'archives natif est vide.");
                var rows=CatalogRows(RelayEngine.Rows(Json.Get(result,"threads")),true);if(rows.Length>limit)throw new InvalidOperationException("La page d'archives native depasse la limite demandee.");
                string pageHash=WorkNativeTokens.Digest(rows.Select(RowHash).ToArray());if(state.LastPageHash!=null&&rows.Length>0&&state.LastPageHash==pageHash)throw new InvalidOperationException("La pagination des archives repete la meme page.");
                if(next!=null&&(next==state.NativeCursor||state.ArchiveCursorHashes.Contains(WorkNativeTokens.Digest(next))))throw new InvalidOperationException("La pagination des archives ne progresse plus.");
                foreach(var row in rows){string previous,hash=RowHash(row);if((state.LastRows.TryGetValue(row.Id,out previous)||state.RecentRows.TryGetValue(row.Id,out previous))&&previous!=hash)throw new InvalidOperationException("Une discussion a change d'identite ou d'archivage pendant la pagination.");}
                page=rows.Where(row=>Matches(row,query,projectId,scope)&&!state.LastRows.ContainsKey(row.Id)).ToArray();state.LastRows=rows.ToDictionary(row=>row.Id,RowHash,StringComparer.Ordinal);state.LastPageHash=pageHash;
                if(next!=null)state.ArchiveCursorHashes.Add(WorkNativeTokens.Digest(next));state.NativeCursor=next;hasMore=next!=null;
                object reportedMore=Json.Get(result,"hasMore");if(reportedMore!=null&&(!(reportedMore is bool)||(bool)reportedMore!=hasMore))throw new InvalidOperationException("La page d'archives native presente une pagination incoherente.");
            }
            Verify(session,owner,admission);string continuation=hasMore?nativeTokens.Encode("catalog",binding,state):null;
            string[] diagnostics=archive=="archived"?new string[0]:new[]{"older_active_unavailable"};
            return new{instanceId=owner.Id,conversations=page.Select(row=>OutputRow(row,binding)).ToArray(),scope=scope,archive=archive,projectId=projectId,coverage=archive=="all"?"recent_and_archived":archive=="archived"?"archived":"recent",complete=archive=="archived"&&!hasMore,hasMore=hasMore,nextCursor=continuation,diagnostics=diagnostics,diagnostic=archive=="archived"?"Archives ChatGPT natives paginees ; le contenu reste une projection native.":"Les discussions actives anciennes au-dela de la liste recente ne sont pas exposees par cette version native."};
        }

        private static string[] TruncatedIds(object result)
        {
            var ids=new HashSet<string>(StringComparer.Ordinal);foreach(object turn in RelayEngine.Rows(Json.Get(result,"turns")))foreach(object item in RelayEngine.Rows(Json.Get(turn,"items")))if(Object.Equals(Json.Get(item,"truncated"),true)||RelayEngine.Rows(Json.Get(item,"content")).Any(part=>Object.Equals(Json.Get(part,"truncated"),true))){string id=Json.Str(Json.Get(item,"id"));if(id.Length>0)ids.Add(id);}return ids.OrderBy(value=>value,StringComparer.Ordinal).ToArray();
        }

        internal async Task<object> ReadCatalog(RelaySession session,string instance,string thread,string catalogToken,string cursor,int turnLimit,int maxChars,CancellationToken token)
        {
            Bound(thread,200,"Indiquez l'identifiant exact d'une discussion Work.");Bound(catalogToken,WorkNativeTokens.MaximumLength,"Le justificatif de catalogue est invalide.");Bound(cursor,WorkNativeTokens.MaximumLength,"Le curseur de lecture est invalide.",true);
            if(turnLimit<1||turnLimit>8||maxChars<100||maxChars>20000)throw new InvalidOperationException("La lecture accepte entre 1 et 8 tours et entre 100 et 20 000 caracteres par element.");
            ToolAccessPolicyState admission;var owner=Admit(session,instance,out admission);owner=await Ready(session,owner,admission,token).ConfigureAwait(false);string binding=Binding(session,owner,admission);
            var proof=nativeTokens.Decode<WorkNativeConversationProof>(catalogToken,"conversation",binding);if(proof==null||proof.Row==null||proof.Row.Id!=thread)throw new InvalidOperationException("Le justificatif de catalogue ne correspond pas a cette discussion.");
            string nativeCursor=null,catalogHash=WorkNativeTokens.Digest(catalogToken);var cursorHashes=new List<string>();
            if(!String.IsNullOrEmpty(cursor)){var read=nativeTokens.Decode<WorkNativeReadCursor>(cursor,"read",binding);if(read==null||read.ThreadId!=thread||read.CatalogHash!=catalogHash||String.IsNullOrEmpty(read.NativeCursor)||read.CursorHashes==null)throw new InvalidOperationException("Le curseur ne correspond pas a cette discussion et son justificatif.");nativeCursor=read.NativeCursor;cursorHashes=read.CursorHashes;Bound(nativeCursor,4096,"Le curseur de lecture natif est invalide.");}
            var arguments=new Dictionary<string,object>{{"threadId",thread},{"turnLimit",turnLimit},{"includeOutputs",false},{"maxOutputCharsPerItem",maxChars}};if(nativeCursor!=null)arguments["cursor"]=nativeCursor;
            object result=await Call(session,owner,admission,"read_thread",arguments,token).ConfigureAwait(false);DirectMessages.RequireThread(result,thread);if(Json.Str(Json.Get(Json.Get(result,"thread"),"kind"))!="chatgpt")throw new InvalidOperationException("La reponse native n'a pas confirme le backing ChatGPT de cette discussion.");
            object nativePage=Json.Get(result,"page"),reportedMore=Json.Get(nativePage,"hasMore"),rawNext=Json.Get(nativePage,"nextCursor");if(!(reportedMore is bool)||rawNext!=null&&!(rawNext is string))throw new InvalidOperationException("Le format de pagination de lecture native a change.");bool hasMore=(bool)reportedMore;string next=rawNext as string;Bound(next,4096,"Le prochain curseur natif est invalide.",true);if(hasMore&&(String.IsNullOrEmpty(next)||next==nativeCursor)||!hasMore&&next!=null)throw new InvalidOperationException("La pagination de lecture native est incoherente ou ne progresse plus.");
            if(hasMore&&cursorHashes.Contains(WorkNativeTokens.Digest(next)))throw new InvalidOperationException("La pagination de lecture native repete un ancien curseur.");
            if(hasMore)cursorHashes.Add(WorkNativeTokens.Digest(next));
            string continuation=hasMore?nativeTokens.Encode("read",binding,new WorkNativeReadCursor{ThreadId=thread,CatalogHash=catalogHash,NativeCursor=next,CursorHashes=cursorHashes}):null;
            var files=WorkAttachments.Project(result,nativeCursor==null,token);var page=Json.Get(files.Conversation,"page") as IDictionary<string,object>;if(page==null)throw new InvalidOperationException("La page de lecture native est invalide.");page["nextCursor"]=continuation;token.ThrowIfCancellationRequested();Verify(session,owner,admission);
            return new{instanceId=owner.Id,threadId=thread,conversation=files.Conversation,nextCursor=continuation,hasMore=hasMore,completeness="unverified_native_history",contentComplete=false,truncatedMessageIds=TruncatedIds(result),attachments=files.Attachments,attachmentSummary=files.Summary,attachmentsComplete=false,attachmentsNotIncluded=files.NotIncluded};
        }
    }
}
