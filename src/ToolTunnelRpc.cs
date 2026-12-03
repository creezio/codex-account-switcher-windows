using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Creezio.Switcher
{
    internal interface IToolTunnelConnection : IDisposable
    {
        Task<TunnelTool[]> Inventory(CancellationToken token);
        Task<object> Invoke(string server,string tool,object arguments,CancellationToken token);
    }
    internal interface IToolTunnelRefreshConnection
    {
        Task<TunnelTool[]> RefreshInventory(CancellationToken token);
    }
    internal interface IToolTunnelWaitRefreshConnection : IToolTunnelRefreshConnection
    {
        Task<TunnelTool[]> RefreshInventory(CancellationToken token,int waitMs,Action verifyBinding);
        object RefreshDiagnostics {get;}
    }
    internal sealed class TunnelInteractionException : InvalidOperationException
    { public TunnelInteractionException():base("Le connecteur demande une interaction native. Aucune approbation n'a été accordée par le tunnel. Effectuez cette opération dans Codex."){} }

    // A short-lived official app-server client. Never starts a model turn or resumes a user's chat.
    internal sealed class ToolTunnelRpc : IToolTunnelConnection,IToolTunnelArchiveConnection,IToolTunnelRefreshConnection,IToolTunnelWaitRefreshConnection
    {
        private readonly IHeadlessRpc client;
        private readonly HeadlessProcesses tracking;
        private string thread;
        private readonly string home;
        private readonly string accountKey;
        private readonly SemaphoreSlim contextGate=new SemaphoreSlim(1,1);
        private readonly Stopwatch metadataTimer=Stopwatch.StartNew();
        internal Func<long> MetadataClock=null;
        internal Func<int,CancellationToken,Task> MetadataDelay=null;
        internal object LastInventoryDiagnostics {get;private set;}
        public object RefreshDiagnostics {get;private set;}
        private long MetadataNow(){return MetadataClock==null?metadataTimer.ElapsedMilliseconds:MetadataClock();}
        internal ToolTunnelRpc(string executable,string profile,string accountKey=null,RelayStore store=null)
        {
            home=Path.GetFullPath(profile);SafeFiles.RejectLinks(home);
            this.accountKey=accountKey??AuthIdentity.Parse(SafeFiles.ReadText(Path.Combine(home,"auth.json"))).Key;
            client=new HeadlessRpc(executable,home,this.accountKey);
            try{tracking=new HeadlessProcesses(store,client,home,this.accountKey);}catch{client.Dispose();throw;}
        }
        internal ToolTunnelRpc(IHeadlessRpc connection,string profile,string accountKey=null){client=connection;home=Path.GetFullPath(profile);this.accountKey=accountKey;}
        private async Task<object> Rpc(string method,object args,CancellationToken token)
        {
            try{return await client.Call(method,args,token).ConfigureAwait(false);}
            catch(HeadlessInteractionException){throw new TunnelInteractionException();}
        }
        private async Task Ready(CancellationToken token)
        {
            if(thread!=null)return;
            await contextGate.WaitAsync(token).ConfigureAwait(false);try{
                if(thread!=null)return;
                var context=await Rpc("thread/start",new{cwd=home,ephemeral=true},token).ConfigureAwait(false);
                thread=Json.Str(Json.Get(Json.Get(context,"thread"),"id"));if(String.IsNullOrEmpty(thread))throw new IOException("Contexte d'outils Codex absent.");
            }finally{contextGate.Release();}
        }
        public async Task<TunnelTool[]> Inventory(CancellationToken token)
        {
            await Ready(token).ConfigureAwait(false);var tools=new List<TunnelTool>();var rawTools=new List<TunnelTool>();var seen=new HashSet<string>();string cursor=null;int rawCount=0;
            var installed=await Rpc("app/installed",new{threadId=thread,forceRefresh=true},token).ConfigureAwait(false);
            var apps=RelayEngine.Rows(Json.Get(installed,"apps")).ToArray();
            var enabled=new HashSet<string>(apps.Where(a=>Object.Equals(Json.Get(a,"enabled"),true)).Select(a=>Json.Str(Json.Get(a,"id"))));
            var callable=new HashSet<string>(apps.Where(a=>Object.Equals(Json.Get(a,"enabled"),true)&&Object.Equals(Json.Get(a,"callable"),true)).Select(a=>Json.Str(Json.Get(a,"id"))));
            do{
                var result=await Rpc("mcpServerStatus/list",new{threadId=thread,detail="toolsAndAuthOnly",cursor=cursor},token).ConfigureAwait(false);
                foreach(var server in RelayEngine.Rows(Json.Get(result,"data"))){
                    string serverName=Json.Str(Json.Get(server,"name"));
                    rawCount+=Json.Obj(Json.Get(server,"tools")).Count;
                    if(rawCount>20000)throw new IOException("Inventaire Codex trop volumineux.");
                    // Desktop control, shell interpreters and this relay are never exported recursively.
                    if(!ToolTunnel.AllowedServer(serverName))continue;
                    foreach(var pair in Json.Obj(Json.Get(server,"tools"))){
                        var raw=pair.Value;string name=Json.Str(Json.Get(raw,"name"));if(String.IsNullOrEmpty(name))continue;
                        var meta=Json.Get(raw,"_meta");var annotations=Json.Get(raw,"annotations");
                        string connector=Json.Str(Json.Get(meta,"connector_id"));
                        var tool=new TunnelTool{Server=serverName,Name=name,Title=Json.Str(Json.Get(raw,"title")),Group=Json.Str(Json.Get(meta,"connector_name")),ConnectorId=connector,Annotations=annotations,Description=Json.Str(Json.Get(raw,"description")),Schema=Json.Get(raw,"inputSchema"),ReadOnly=Object.Equals(Json.Get(annotations,"readOnlyHint"),true)&&!Object.Equals(Json.Get(annotations,"destructiveHint"),true)};
                        rawTools.Add(tool);if(serverName!="codex_apps"||callable.Contains(connector))tools.Add(tool);
                    }
                }
                cursor=Json.Str(Json.Get(result,"nextCursor"));if(cursor.Length>0&&!seen.Add(cursor))throw new IOException("Pagination Codex répétée.");
                if(tools.Count>20000||seen.Count>100)throw new IOException("Inventaire Codex trop volumineux.");
            }while(cursor.Length>0);
            foreach(var t in tools)if(String.IsNullOrWhiteSpace(t.Group))t.Group=t.Server;
            Func<string,string> diagnosticId=value=>!String.IsNullOrEmpty(value)&&System.Text.RegularExpressions.Regex.IsMatch(value,"^[A-Za-z0-9_.:-]{1,300}$")?value:"[unavailable]";
            var exported=new HashSet<TunnelTool>(tools);
            LastInventoryDiagnostics=new{rawMcpToolCount=rawCount,allowedServerRawToolCount=rawTools.Count,exportedToolCount=tools.Count,
                connectors=rawTools.GroupBy(t=>t.Server+"\n"+t.ConnectorId).Select(group=>new{server=diagnosticId(group.First().Server),connectorId=diagnosticId(group.First().ConnectorId),rawCount=group.Count(),filteredCount=group.Count(t=>exported.Contains(t)),enabled=enabled.Contains(group.First().ConnectorId),callable=callable.Contains(group.First().ConnectorId)}).ToArray()};
            return tools.OrderBy(t=>t.Group).ThenBy(t=>t.Name).ToArray();
        }
        public async Task<TunnelTool[]> RefreshInventory(CancellationToken token)
        {
            await Ready(token).ConfigureAwait(false);
            // Explicit runtime refresh only. The generated native contract takes
            // null params; it neither edits config nor selects another thread.
            // One acknowledgement queues a refresh, not proof of changed tools.
            await Rpc("config/mcpServer/reload",null,token).ConfigureAwait(false);
            return await Inventory(token).ConfigureAwait(false);
        }
        public async Task<TunnelTool[]> RefreshInventory(CancellationToken token,int waitMs,Action verifyBinding)
        {
            if(waitMs<0||waitMs>60000)throw new InvalidOperationException("refreshWaitMs doit être compris entre0 et60000.");
            if(waitMs==0)return await RefreshInventory(token).ConfigureAwait(false);
            await Ready(token).ConfigureAwait(false);verifyBinding();
            var tools=await Inventory(token).ConfigureAwait(false);var before=LastInventoryDiagnostics;
            verifyBinding();await Rpc("config/mcpServer/reload",null,token).ConfigureAwait(false);
            long started=MetadataNow(),lastRead=0;int polls=0;bool interrupted=false;
            using(var bounded=CancellationTokenSource.CreateLinkedTokenSource(token)){
                bounded.CancelAfter(waitMs);
                try{
                    while(true){
                        token.ThrowIfCancellationRequested();verifyBinding();
                        tools=await Inventory(bounded.Token).ConfigureAwait(false);polls++;lastRead=MetadataNow()-started;
                        long remaining=waitMs-(MetadataNow()-started);if(remaining<=0)break;
                        int delay=(int)Math.Min(2000,remaining);
                        if(MetadataDelay==null)await Task.Delay(delay,bounded.Token).ConfigureAwait(false);else await MetadataDelay(delay,bounded.Token).ConfigureAwait(false);
                        if(MetadataNow()-started>=waitMs)break;
                    }
                }catch(OperationCanceledException){if(token.IsCancellationRequested)throw;interrupted=true;}
            }
            verifyBinding();RefreshDiagnostics=new{method="same_connection_bounded_native_metadata_poll",requestedWaitMs=waitMs,elapsedMs=MetadataNow()-started,lastSnapshotElapsedMs=lastRead,polls=polls,reloads=1,newContextsAfterReload=0,completionEventClaimed=false,boundedDeadlineReached=interrupted||MetadataNow()-started>=waitMs,before=before,after=LastInventoryDiagnostics};
            return tools;
        }
        public async Task<object> Invoke(string server,string tool,object arguments,CancellationToken token)
        {await Ready(token).ConfigureAwait(false);return await Rpc("mcpServer/tool/call",new{threadId=thread,server=server,tool=tool,arguments=arguments},token).ConfigureAwait(false);}
        public async Task<object> InvokeArchive(string server,string tool,object arguments,Action validateBeforeSave,CancellationToken token)
        {
            // Only ToolTunnel's validated Sites archive path reaches here. The
            // actual provider receives the same file reference as native Codex.
            if(server!="codex_apps"||(tool!="sites.save_site_version"&&tool!="sites.save_version_and_deploy_private"))throw new InvalidOperationException("Outil de transfert non pris en charge.");
            await Ready(token).ConfigureAwait(false);
            using(var upload=NativeFileUpload.Create(()=>HeadlessRpc.ReadProfile(home,accountKey),accountKey)){
                var reference=await upload.Upload(Json.Str(Json.Get(arguments,"archive")),token).ConfigureAwait(false);
                var rewritten=new Dictionary<string,object>(Json.Obj(arguments));rewritten["archive"]=reference;
                validateBeforeSave();
                return await Invoke(server,tool,rewritten,token).ConfigureAwait(false);
            }
        }
        public void Dispose(){try{client.Dispose();}finally{if(tracking!=null)tracking.Dispose();}}
    }
}
