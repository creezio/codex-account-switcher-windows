using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Creezio.Switcher;

// Fictional connector and bytes only. No document is uploaded to a provider.
internal static class ToolPayloadTests
{
    private static void Assert(bool value,string message){if(!value)throw new Exception(message);}
    private static void Refused(Action action){try{action();}catch(InvalidOperationException){return;}throw new Exception("Expected bounded payload refusal");}
    private static string Digest(byte[] bytes){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
    private static string LegacyCanonical(object value)
    {
        var obj=value as IDictionary<string,object>;if(obj!=null)return "{"+String.Join(",",obj.OrderBy(p=>p.Key,StringComparer.Ordinal).Select(p=>Json.Write(p.Key)+":"+LegacyCanonical(p.Value)))+"}";
        var rows=value as IEnumerable;if(rows!=null&&!(value is string))return "["+String.Join(",",rows.Cast<object>().Select(LegacyCanonical))+"]";return Json.Write(value);
    }
    private sealed class Provider:IToolTunnelConnection
    {
        internal readonly TunnelTool Tool=new TunnelTool{Server="codex_apps",Name="certivan_socle_et_pilotage.roadmap_create_document_version",Group="Roadmap",ConnectorId="fictional-roadmap",ReadOnly=false,Description="Fixture inline document",Schema=ToolPayloadLimits.ReadRequest<object>("{\"type\":\"object\",\"properties\":{\"document\":{\"type\":\"object\",\"properties\":{\"pdfBase64\":{\"type\":\"string\"},\"text\":{\"type\":\"string\"}}}}}")};
        internal int Calls;internal string ReceivedHash;internal bool StartupBusy;
        public Task<TunnelTool[]> Inventory(CancellationToken token){if(StartupBusy)throw new HeadlessRpcException("tools-starting",null,false);return Task.FromResult(new[]{Tool});}
        public Task<object> Invoke(string server,string name,object arguments,CancellationToken token){
            Interlocked.Increment(ref Calls);
            if(Tool.Name=="certivan_socle_et_pilotage.roadmap_create_reference_version"){
                var reference=Json.Get(arguments,"reference");string base64=Json.Str(Json.Get(reference,"base64"));byte[] bytes=Convert.FromBase64String(base64);
                Assert(base64.Length<=5592408&&Convert.ToBase64String(bytes)==base64&&Digest(bytes)==Json.Str(Json.Get(reference,"sha256")),"Fictional image schema rejected canonical bytes or hash");
                Assert(Json.Str(Json.Get(reference,"fileName"))=="Pièces électriques été.png"&&Json.Str(Json.Get(reference,"brief"))=="Vue côté électrique : aménagement d’été.","UTF-8 image name or brief changed before fictional provider");
            }
            ReceivedHash=ToolTunnel.Hash(arguments);return Task.FromResult<object>(new{isError=false,structuredContent=new{receipt="fictional-document-once"}});
        }
        public void Dispose(){}
    }
    private sealed class Fixture
    {
        internal readonly Provider Provider=new Provider();internal readonly ToolTunnel Tunnel;internal readonly RelayStore Store;internal readonly RelaySession Session;internal readonly TunnelGrant Grant;
        internal Fixture(string root,bool image=false)
        {
            string directory=Path.Combine(root,"tool-payload-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);var store=new RelayStore(directory);Store=store;var owner=new TunnelOwner{Id="fictional-owner",Home=Path.Combine(directory,"owner"),Account="fictional-owner-account"};
            Session=new RelaySession{Home=Path.Combine(directory,"source"),Account="fictional-source-account",Thread="fictional-source-chat",Channel="fictional-source"};
            if(image){Provider.Tool.Name="certivan_socle_et_pilotage.roadmap_create_reference_version";Provider.Tool.Schema=ToolPayloadLimits.ReadRequest<object>("{\"type\":\"object\",\"properties\":{\"requestId\":{\"type\":\"string\",\"minLength\":8,\"maxLength\":128},\"reference\":{\"type\":\"object\",\"properties\":{\"title\":{\"type\":\"string\",\"maxLength\":250},\"kind\":{\"type\":\"string\",\"enum\":[\"projection\",\"capture\",\"source\"]},\"fileName\":{\"type\":\"string\",\"maxLength\":180},\"mimeType\":{\"type\":\"string\",\"enum\":[\"image/png\",\"image/jpeg\",\"image/webp\"]},\"base64\":{\"type\":\"string\",\"maxLength\":5592408},\"sha256\":{\"type\":\"string\",\"pattern\":\"^[a-f0-9]{64}$\"},\"brief\":{\"type\":\"string\",\"maxLength\":8000},\"origin\":{\"type\":\"string\",\"maxLength\":1000},\"links\":{\"type\":\"array\",\"minItems\":1,\"maxItems\":20,\"items\":{\"type\":\"object\",\"properties\":{\"lotId\":{\"type\":\"string\"},\"taskId\":{\"type\":\"string\"},\"workId\":{\"type\":\"string\"}}}},\"parentVersionId\":{\"type\":\"string\"}}}}}");}
            Tunnel=new ToolTunnel(store,id=>owner,o=>Provider,s=>{});Grant=new TunnelGrant{Id=Guid.NewGuid().ToString("N"),Instance=owner.Id,Enabled=true,Name="Fictional inline document",Tools=new List<TunnelTool>{Provider.Tool},Sources=new Dictionary<string,string>{{Session.Home,Session.Account}}};Tunnel.SaveGrant(Grant);
        }
        internal TunnelCall Call(string id,object arguments){return Tunnel.Invoke(Session,id,Grant.Id,Provider.Tool.Server,Provider.Tool.Name,arguments,CancellationToken.None).GetAwaiter().GetResult();}
    }
    private static object Arguments(string base64,string text){return new Dictionary<string,object>{{"document",new Dictionary<string,object>{{"pdfBase64",base64},{"text",text}}}};}
    private static object ReferenceArguments(byte[] bytes)
    {return new Dictionary<string,object>{{"reference",new Dictionary<string,object>{{"title","Projection électrique"},{"kind","projection"},{"fileName","Pièces électriques été.png"},{"mimeType","image/png"},{"base64",Convert.ToBase64String(bytes)},{"sha256",Digest(bytes)},{"brief","Vue côté électrique : aménagement d’été."},{"origin","Fictional test bytes only, never uploaded"},{"links",new[]{new Dictionary<string,object>{{"lotId","knowledge"},{"taskId","knowledge:p0:002"}}}}}},{"requestId","fictional-inline-reference-maximum"}};}
    private static object SizedArguments(int bytes)
    {
        object empty=Arguments("","" );int overhead=Encoding.UTF8.GetByteCount(ToolPayloadLimits.WriteRequest(empty));return Arguments("",new string('a',bytes-overhead));
    }
    private sealed class SegmentedStream:Stream
    {
        private readonly byte[][] segments;private int segment,offset;internal SegmentedStream(params byte[][] segments){this.segments=segments;}
        public override int Read(byte[] buffer,int start,int count){if(segment>=segments.Length)return 0;int length=Math.Min(count,segments[segment].Length-offset);Array.Copy(segments[segment],offset,buffer,start,length);offset+=length;if(offset==segments[segment].Length){segment++;offset=0;}return length;}
        public override bool CanRead{get{return true;}}public override bool CanSeek{get{return false;}}public override bool CanWrite{get{return false;}}public override long Length{get{throw new NotSupportedException();}}public override long Position{get{throw new NotSupportedException();}set{throw new NotSupportedException();}}
        public override void Flush(){}public override long Seek(long offset,SeekOrigin origin){throw new NotSupportedException();}public override void SetLength(long value){throw new NotSupportedException();}public override void Write(byte[] buffer,int offset,int count){throw new NotSupportedException();}
    }
    private sealed class NativeWire:IHeadlessWire
    {
        internal int Calls,FrameBytes;internal string ArgumentsHash;
        public event Action<string> Message;public event Action Closed;
        public void Send(string frame)
        {
            var request=ToolPayloadLimits.ReadRequest<object>(frame);string method=Json.Str(Json.Get(request,"method"));if(method=="initialized")return;object result=new{ok=true};
            if(method=="account/read")result=new{account=new{type="chatgpt",email="payload@example.test",id="payload-account"}};
            if(method=="mcpServer/tool/call"){Calls++;FrameBytes=Encoding.UTF8.GetByteCount(frame);ArgumentsHash=ToolTunnel.Hash(Json.Get(Json.Get(request,"params"),"arguments"));}
            var receive=Message;if(receive!=null)receive(Json.Write(new{id=Json.Get(request,"id"),result=result}));
        }
        public void Dispose(){var closed=Closed;if(closed!=null)closed();}
    }
    internal static void RunAll(Action<string,Action> check,string root)
    {
        check("not-sent admission receipt exposes retryability and resumes the same write id once",()=>{
            var fixture=new Fixture(root);string id=Guid.NewGuid().ToString("N");object arguments=Arguments("","fictional admission test");fixture.Provider.StartupBusy=true;var blocked=fixture.Call(id,arguments);
            Assert(blocked.State=="blocked"&&fixture.Provider.Calls==0&&Object.Equals(Json.Get(Json.Read<object>(Json.Write(ToolTunnel.Summary(blocked))),"admissionRetryable"),true),"Not-sent admission did not expose its safe retry receipt");
            fixture.Provider.StartupBusy=false;var completed=fixture.Call(id,arguments);Assert(completed.State=="completed"&&completed.Created==blocked.Created&&fixture.Call(id,arguments).State=="completed"&&fixture.Provider.Calls==1,"Retryable admission used a new id, lost its history, or duplicated a write");
            Assert(Object.Equals(Json.Get(Json.Read<object>(Json.Write(ToolTunnel.Summary(completed))),"admissionRetryable"),false)&&Object.Equals(Json.Get(Json.Read<object>(Json.Write(ToolTunnel.Summary(new TunnelCall{State="uncertain"}))),"admissionRetryable"),false),"Completed or uncertain writes were advertised as retryable admissions");
        });
        check("inline native PDF maximum crosses former limits with one idempotent fictional write",()=>{
            var fixture=new Fixture(root);string base64=Convert.ToBase64String(new byte[4*1024*1024]);object arguments=Arguments(base64,"Question francaise : électricité, pièces jointes et sécurité.");string json=ToolPayloadLimits.WriteRequest(arguments);Assert(base64.Length==5592408&&Encoding.UTF8.GetByteCount(json)>4*1024*1024,"Fixture did not exceed the old generic JSON ceiling");
            string id=Guid.NewGuid().ToString("N");var first=fixture.Call(id,arguments);Assert(first.State=="completed"&&fixture.Provider.Calls==1,"Inline PDF did not reach fictional provider once: state="+first.State+", calls="+fixture.Provider.Calls+", error="+first.Error);Assert(fixture.Call(id,arguments).State=="completed"&&fixture.Provider.Calls==1&&fixture.Provider.ReceivedHash==ToolTunnel.Hash(arguments),"Inline payload changed or replay caused a duplicate write");
        });
        check("inline reference image maximum preserves plus-heavy base64 UTF-8 names and one write",()=>{
            var fixture=new Fixture(root,true);var bytes=new byte[4*1024*1024];for(int i=0;i<bytes.Length;i++)bytes[i]=0xfb;string base64=Convert.ToBase64String(bytes);Assert(base64.Length==5592408&&base64.Contains("+"),"Image fixture did not exercise the native maximum or JSON plus escaping");
            object arguments=ReferenceArguments(bytes);
            string json=ToolPayloadLimits.WriteRequest(arguments);Assert(Encoding.UTF8.GetByteCount(json)<=ToolPayloadLimits.ArgumentsBytes,"JSON encoder expansion rejected a schema-sized inline image");object roundtrip=ToolPayloadLimits.ReadRequest<object>(json);string id=Guid.NewGuid().ToString("N");var first=fixture.Call(id,roundtrip);Assert(first.State=="completed"&&fixture.Provider.Calls==1,"Inline image did not reach fictional provider once: state="+first.State+", calls="+fixture.Provider.Calls+", error="+first.Error);Assert(fixture.Call(id,roundtrip).State=="completed"&&fixture.Provider.Calls==1&&fixture.Provider.ReceivedHash==ToolTunnel.Hash(arguments),"Reference import changed UTF-8/hash or duplicated its write");
        });
        check("request-local encoding preserves historical fingerprints for existing write ids",()=>{
            var fixture=new Fixture(root);object arguments=Arguments("Kysr","+ électricité < > ' apostrophe");var oldInput=Json.Read<object>(Json.Write(new{grantId=fixture.Grant.Id,server=fixture.Provider.Tool.Server,name=fixture.Provider.Tool.Name,args=arguments}));string fingerprint=Digest(Encoding.UTF8.GetBytes(LegacyCanonical(oldInput))),id=Guid.NewGuid().ToString("N");
            fixture.Store.WriteRecord("tool-call-"+id+".dpapi",new TunnelCall{Id=id,Grant=fixture.Grant.Id,Revision=fixture.Grant.Revision,SourceHome=fixture.Session.Home,SourceAccount=fixture.Session.Account,SourceThread=fixture.Session.Thread,Fingerprint=fingerprint,State="completed"});
            Assert(fixture.Call(id,arguments).State=="completed"&&fixture.Provider.Calls==0,"The request encoder changed a historical fingerprint or reissued an existing write");
        });
        check("maximum plus-heavy inline image crosses the real shared native RPC writer",()=>{
            var bytes=new byte[4*1024*1024];for(int i=0;i<bytes.Length;i++)bytes[i]=0xfb;object arguments=ReferenceArguments(bytes);var wire=new NativeWire();var identity=new AuthIdentity{Key="payload-key",AccountId="payload-account",UserId="payload-user",Email="payload@example.test",AccessToken="fictional-not-transmitted"};
            using(var rpc=new HeadlessRpc(wire,()=>identity,identity.Key){ConcurrentToolCalls=true}){
                rpc.Call("mcpServer/tool/call",new{threadId="fictional-ephemeral",server="codex_apps",tool="certivan_socle_et_pilotage.roadmap_create_reference_version",arguments=arguments},CancellationToken.None).GetAwaiter().GetResult();
                Assert(wire.Calls==1&&wire.FrameBytes>4*1024*1024&&wire.FrameBytes<=ToolPayloadLimits.RequestFrameBytes&&wire.ArgumentsHash==ToolTunnel.Hash(arguments)&&!rpc.HasPendingToolCalls,"Large native request was rejected, changed, resent, or left unfinished");
            }
        });
        check("tool argument boundary accepts eight MiB and refuses one extra byte before provider",()=>{
            var fixture=new Fixture(root);object exact=SizedArguments(ToolPayloadLimits.ArgumentsBytes);Assert(Encoding.UTF8.GetByteCount(ToolPayloadLimits.WriteRequest(exact))==ToolPayloadLimits.ArgumentsBytes,"Fixture boundary is inaccurate");Assert(fixture.Call(Guid.NewGuid().ToString("N"),exact).State=="completed"&&fixture.Provider.Calls==1,"Exact argument limit was rejected");
            Refused(()=>fixture.Call(Guid.NewGuid().ToString("N"),SizedArguments(ToolPayloadLimits.ArgumentsBytes+1)));Assert(fixture.Provider.Calls==1,"Oversized arguments reached the provider");
        });
        check("MCP request framing accepts former oversized inputs and rejects beyond sixteen MiB",()=>{
            var responses=new List<string>();int calls=0;string text=new string('a',300000)+"électricité";string valid=ToolPayloadLimits.WriteRequest(new{jsonrpc="2.0",id=1,method="tools/call",@params=new{text=text}});
            RelayMcp.RunStdio(new StringReader(valid+"\n"),line=>responses.Add(line),line=>{Interlocked.Increment(ref calls);Assert(Json.Str(Json.Get(Json.Get(ToolPayloadLimits.ReadRequest<object>(line),"params"),"text"))==text,"UTF-8 accents changed during framing");return Task.FromResult(Json.Write(new{jsonrpc="2.0",id=1,result=new{ok=true}}));});
            Assert(calls==1&&responses.Count==1&&Json.Get(Json.Read<object>(responses[0]),"error")==null,"A valid large MCP frame was rejected");
            responses.Clear();RelayMcp.RunStdio(new StringReader(new string('a',ToolPayloadLimits.RequestFrameBytes+1)+"\n"),line=>responses.Add(line),line=>{Interlocked.Increment(ref calls);return Task.FromResult<string>(null);});Assert(calls==1&&responses.Count==1&&Json.Get(Json.Read<object>(responses[0]),"error")!=null,"An oversized frame reached dispatch");
        });
        check("invalid UTF-8 stops admission and drains previously accepted MCP calls",()=>{
            string accepted="{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"text\":\"électricité\"}}\n";var responses=new List<string>();int calls=0;using(var entered=new ManualResetEventSlim())using(var completion=new ManualResetEventSlim())using(var stream=new SegmentedStream(Encoding.UTF8.GetBytes(accepted),new byte[]{0xc3,0x28,0x0a}))using(var reader=new StreamReader(stream,new UTF8Encoding(false,true),false)){
                var pending=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);var pump=Task.Run(()=>RelayMcp.RunStdio(reader,line=>{responses.Add(line);if(Json.Get(Json.Read<object>(line),"error")!=null)completion.Set();},line=>{Interlocked.Increment(ref calls);Assert(line.Contains("électricité"),"Strict decoding changed valid accents");entered.Set();return pending.Task;}));
                try{Assert(entered.Wait(5000)&&completion.Wait(5000)&&!pump.IsCompleted&&calls==1,"Invalid bytes were dispatched or an accepted request was abandoned");}
                finally{pending.TrySetResult(Json.Write(new{jsonrpc="2.0",id=1,result=new{ok=true}}));}
                Assert(pump.Wait(5000)&&responses.Count==2&&responses.Count(line=>Json.Get(Json.Read<object>(line),"error")!=null)==1&&calls==1,"Invalid input replayed work or lost an accepted response");
            }
        });
    }
}
