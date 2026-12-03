using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Creezio.Switcher
{
    // This receipt is not a grant. Every use still requires the live caller,
    // resource-access policy and exact desktop owner to be revalidated.
    public sealed class WorkReadContextRecord
    {
        public int SchemaVersion {get;set;}
        public string Instance {get;set;} public string Account {get;set;} public string Home {get;set;}
        public string ThreadId {get;set;} public string State {get;set;} public string Purpose {get;set;}
        public string OperationId {get;set;} public string CreatedUtc {get;set;}
        public bool CreatedByHelper {get;set;}
    }

    internal sealed class WorkReadContextDependencies
    {
        internal Func<WorkConversationOwner,CancellationToken,IHeadlessRpc> Connect=null;
    }

    // A persisted, empty native execution context is archived before its SDK
    // process is closed. Only its native ID is then used for desktop read tools.
    // No prompt, turn, goal, account switch or permission change is implemented.
    internal sealed class WorkReadContexts
    {
        private const string Purpose="read-only-work-context-v1";
        private readonly RelayStore store;
        private readonly WorkReadContextDependencies dependencies;

        internal WorkReadContexts(RelayStore value,WorkReadContextDependencies adapters=null)
        {if(value==null)throw new ArgumentNullException("value");store=value;dependencies=adapters??new WorkReadContextDependencies();}

        private static WorkConversationOwner Snapshot(WorkConversationOwner owner)
        {
            if(owner==null||String.IsNullOrWhiteSpace(owner.Id)||String.IsNullOrWhiteSpace(owner.Account)||String.IsNullOrWhiteSpace(owner.Home)||!Path.IsPathRooted(owner.Home)||owner.DesktopPid<=0||owner.DesktopStarted<=0)throw new InvalidOperationException("Le proprietaire du contexte de lecture n'est pas verifiable.");
            return new WorkConversationOwner{Id=owner.Id,Name=owner.Name,Account=owner.Account,Home=Path.GetFullPath(owner.Home),DesktopPid=owner.DesktopPid,DesktopStarted=owner.DesktopStarted,AnchorThreadId=owner.AnchorThreadId};
        }

        internal static string RecordName(WorkConversationOwner value)
        {
            var owner=Snapshot(value);
            // Hash the same length-framed text on .NET Framework and .NET 10;
            // their JSON serializers escape non-ASCII/path characters differently.
            string binding=String.Concat(new[]{owner.Id,owner.Account,owner.Home.TrimEnd('\\','/').ToUpperInvariant(),Purpose}.Select(part=>part.Length.ToString(CultureInfo.InvariantCulture)+":"+part));
            using(var sha=SHA256.Create())return "work-read-context-"+BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(binding))).Replace("-","").ToLowerInvariant()+".dpapi";
        }

        private static bool NativeId(string id)
        {Guid parsed;return !String.IsNullOrEmpty(id)&&Guid.TryParseExact(id,"D",out parsed)&&parsed!=Guid.Empty;}

        private WorkReadContextRecord Read(WorkConversationOwner owner)
        {
            var record=store.ReadRecord<WorkReadContextRecord>(RecordName(owner));
            if(record.SchemaVersion==0&&record.State==null&&record.Instance==null&&!File.Exists(Path.Combine(store.Root,RecordName(owner))))return null;
            if(record.SchemaVersion!=1||record.Instance!=owner.Id||record.Account!=owner.Account||String.IsNullOrEmpty(record.Home)||!RelayStore.SamePath(record.Home,owner.Home)||record.Purpose!=Purpose||!NativeId(record.OperationId)||!new[]{"pending","identified","archiving","archived","uncertain","blocked"}.Contains(record.State)||(!String.IsNullOrEmpty(record.ThreadId)&&!NativeId(record.ThreadId))||(record.State=="archived"&&!NativeId(record.ThreadId)))throw new InvalidOperationException("Le journal du contexte de lecture ne correspond plus au proprietaire.");
            return record;
        }

        internal string Existing(WorkConversationOwner value)
        {
            var owner=Snapshot(value);var record=Read(owner);
            if(record==null||record.State!="archived")return null;
            if(!NativeId(record.ThreadId))throw new InvalidOperationException("Le contexte de lecture archive n'a pas d'identifiant natif confirme.");
            return record.ThreadId;
        }

        private IHeadlessRpc Connect(WorkConversationOwner owner,CancellationToken token)
        {
            if(dependencies.Connect!=null)return dependencies.Connect(owner,token);
            var accounts=new AccountService(Path.GetDirectoryName(store.Root));
            var current=NamedInstances.Resolve(accounts,owner.Id);NamedInstances.VerifyAccount(accounts,current);
            if(current.AccountKey!=owner.Account||!RelayStore.SamePath(accounts.Instances.Home(current),owner.Home))throw new InvalidOperationException("Le compte ou le profil proprietaire a change avant le contexte de lecture.");
            return new HeadlessRpc(accounts.Settings.CodexExecutable,owner.Home,owner.Account,token);
        }

        private static async Task<object> Rpc(IHeadlessRpc rpc,string method,object arguments,Action verify,CancellationToken token,Action<object> capture=null)
        {
            if(!new[]{"thread/start","thread/read","thread/goal/get","thread/archive"}.Contains(method))throw new InvalidOperationException("Operation interdite dans le contexte de lecture.");
            token.ThrowIfCancellationRequested();verify();
            var result=await rpc.Call(method,arguments,token).ConfigureAwait(false);
            // Retain a returned creation ID even if the caller's grant is
            // revoked immediately after the native server has created it.
            if(capture!=null)capture(result);
            token.ThrowIfCancellationRequested();verify();return result;
        }

        private static bool Archived(object thread,WorkConversationOwner owner)
        {
            if(Object.Equals(Json.Get(thread,"archived"),true))return true;
            string path=Json.Str(Json.Get(thread,"path"));
            if(String.IsNullOrEmpty(path)||!Path.IsPathRooted(path))return false;
            string root=Path.GetFullPath(Path.Combine(owner.Home,"archived_sessions")).TrimEnd('\\','/')+Path.DirectorySeparatorChar;
            return Path.GetFullPath(path).StartsWith(root,StringComparison.OrdinalIgnoreCase)&&path.EndsWith(Json.Str(Json.Get(thread,"id"))+".jsonl",StringComparison.Ordinal);
        }

        private static async Task<object> Empty(IHeadlessRpc rpc,WorkConversationOwner owner,string id,Action verify,CancellationToken token)
        {
            var result=await Rpc(rpc,"thread/read",new{threadId=id,includeTurns=true},verify,token).ConfigureAwait(false);
            var thread=Json.Get(result,"thread");var turns=Json.Get(thread,"turns");
            string cwd=Json.Str(Json.Get(thread,"cwd"));
            if(Json.Str(Json.Get(thread,"id"))!=id||String.IsNullOrEmpty(cwd)||!RelayStore.SamePath(cwd,owner.Home)||!(turns is IEnumerable)||turns is string||turns is IDictionary||RelayEngine.Rows(turns).Any())throw new InvalidOperationException("Le contexte technique natif n'est pas confirme vide pour ce profil. Aucun archivage effectue.");
            string status=Json.Str(Json.Get(Json.Get(thread,"status"),"type"));
            if(status!="idle"&&status!="notLoaded")throw new InvalidOperationException("Le contexte technique n'est pas inactif. Aucun archivage effectue.");
            return thread;
        }

        internal Task<string> Ensure(WorkConversationOwner owner,Action verify,CancellationToken token)
        {return EnsureCore(owner,null,verify,token);}

        // Adoption is explicit and verifies the native archived, empty context.
        // It never imports a probe receipt or archives an externally supplied ID.
        internal Task<string> AdoptVerifiedContext(WorkConversationOwner owner,string threadId,Action verify,CancellationToken token)
        {
            if(!NativeId(threadId))throw new InvalidOperationException("L'identifiant du contexte a adopter n'est pas natif.");
            return EnsureCore(owner,threadId,verify,token);
        }

        private async Task<string> EnsureCore(WorkConversationOwner value,string adoption,Action verify,CancellationToken token)
        {
            if(verify==null)throw new ArgumentNullException("verify");
            var owner=Snapshot(value);token.ThrowIfCancellationRequested();verify();string name=RecordName(owner);
            using(store.Lease(Path.GetFileNameWithoutExtension(name))){
                var record=Read(owner);
                if(record!=null&&record.State=="archived"){
                    if(adoption!=null&&record.ThreadId!=adoption)throw new InvalidOperationException("Un contexte de lecture different est deja enregistre pour ce proprietaire.");
                    token.ThrowIfCancellationRequested();verify();return record.ThreadId;
                }
                if(record!=null&&(record.State=="blocked"||!NativeId(record.ThreadId)))throw new InvalidOperationException("La creation du contexte de lecture reste indeterminee. Aucun nouvel essai ni recherche d'une autre conversation n'est effectue.");
                if(record!=null&&adoption!=null&&record.ThreadId!=adoption)throw new InvalidOperationException("Le contexte a adopter differe du contexte deja journalise.");
                bool create=record==null&&adoption==null;
                bool hadRecord=record!=null;
                if(record==null)record=new WorkReadContextRecord{SchemaVersion=1,Instance=owner.Id,Account=owner.Account,Home=owner.Home,ThreadId=adoption,State=create?"pending":"identified",Purpose=Purpose,OperationId=Guid.NewGuid().ToString("D"),CreatedUtc=DateTime.UtcNow.ToString("o"),CreatedByHelper=create};
                var sync=new object();Exception notificationError=null;bool acceptingStart=false;
                Action save=()=>store.WriteRecord(name,record);
                IHeadlessRpc rpc=null;HeadlessProcesses tracking=null;bool journaled=hadRecord;
                try{
                    verify();rpc=Connect(owner,token);if(rpc==null)throw new InvalidOperationException("Le moteur du contexte de lecture est absent.");
                    // Do not install a RequestHandler: native interaction requests
                    // retain HeadlessRpc's default refusal, never an approval.
                    tracking=new HeadlessProcesses(store,rpc,owner.Home,owner.Account);
                    rpc.Notification+=(method,args)=>{
                        if(method!="thread/started")return;
                        lock(sync){if(!acceptingStart)return;
                            try{
                                string id=Json.Str(Json.Get(Json.Get(args,"thread"),"id"));
                                if(!NativeId(id)||(!String.IsNullOrEmpty(record.ThreadId)&&record.ThreadId!=id)){record.State="blocked";save();throw new InvalidOperationException("Identite native du contexte incoherente.");}
                                record.ThreadId=id;record.State="identified";save();
                            }catch(Exception error){notificationError=error;}
                        }
                    };
                    // Persist intent before the first thread/start can be sent.
                    lock(sync){save();journaled=true;acceptingStart=create;}
                    if(create){
                        Action<object> capture=started=>{lock(sync){
                            if(notificationError!=null)throw new InvalidOperationException("L'identite native du contexte n'a pas pu etre journalisee.",notificationError);
                            string id=Json.Str(Json.Get(Json.Get(started,"thread"),"id"));
                            if(!NativeId(id)||(!String.IsNullOrEmpty(record.ThreadId)&&record.ThreadId!=id)){record.State="blocked";save();throw new InvalidOperationException("Codex n'a pas confirme l'identite du contexte technique.");}
                            record.ThreadId=id;record.State="identified";save();acceptingStart=false;
                            string cwd=Json.Str(Json.Get(started,"cwd"));if(String.IsNullOrEmpty(cwd))cwd=Json.Str(Json.Get(Json.Get(started,"thread"),"cwd"));
                            if(Json.Str(Json.Get(Json.Get(started,"sandbox"),"type"))!="readOnly"||Json.Str(Json.Get(started,"approvalPolicy"))!="never"||String.IsNullOrEmpty(cwd)||!RelayStore.SamePath(cwd,owner.Home)){record.State="blocked";save();throw new InvalidOperationException("Codex n'a pas confirme les permissions et le dossier du contexte technique.");}
                        }};
                        await Rpc(rpc,"thread/start",new{cwd=owner.Home,ephemeral=false,sandbox="read-only",approvalPolicy="never"},verify,token,capture).ConfigureAwait(false);
                    }
                    var thread=await Empty(rpc,owner,record.ThreadId,verify,token).ConfigureAwait(false);
                    if(!Archived(thread,owner)){
                        if(!record.CreatedByHelper)throw new InvalidOperationException("Le contexte externe a adopter n'est pas archive. Aucun archivage effectue.");
                        // Native goal/get needs a loaded context. An already
                        // archived context is only adopted/read, never resumed
                        // or archived again. Before our own archive, prove that
                        // the still-loaded empty context has no native goal.
                        var goal=await Rpc(rpc,"thread/goal/get",new{threadId=record.ThreadId},verify,token).ConfigureAwait(false);
                        if(!Json.Obj(goal).ContainsKey("goal")||Json.Get(goal,"goal")!=null)throw new InvalidOperationException("Le contexte technique possede un objectif ou son absence n'est pas confirmee. Aucun archivage effectue.");
                        lock(sync){record.State="archiving";save();}
                        await Rpc(rpc,"thread/archive",new{threadId=record.ThreadId},verify,token).ConfigureAwait(false);
                    }
                    // The desktop can use the native context only once this SDK
                    // has flushed and released its profile/process lease.
                    rpc.Dispose();rpc=null;
                    if(tracking!=null){tracking.Dispose();tracking=null;}
                    token.ThrowIfCancellationRequested();verify();
                    lock(sync){record.State="archived";save();}
                    verify();return record.ThreadId;
                }catch{
                    lock(sync){acceptingStart=false;if(journaled&&record.State!="blocked"&&record.State!="archived"){record.State="uncertain";save();}}
                    throw;
                }finally{
                    lock(sync)acceptingStart=false;
                    try{if(rpc!=null)rpc.Dispose();}finally{if(tracking!=null)tracking.Dispose();}
                }
            }
        }
    }
}
