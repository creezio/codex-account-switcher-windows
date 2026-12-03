using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Creezio.Switcher;
using Microsoft.Win32.SafeHandles;

// These fixtures are small, explicitly owned temporary files. They never read a
// profile, contact a service, run an agent or enumerate native attachment data.
internal static class WorkAttachmentTests
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool DeviceIoControl(SafeFileHandle handle,uint code,byte[] input,int inputLength,IntPtr output,int outputLength,out int bytesReturned,IntPtr overlapped);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.U1)] private static extern bool CreateSymbolicLink(string link,string target,uint flags);
    private static void Assert(bool condition,string message){if(!condition)throw new Exception(message);}
    private static object Obj(object value){return Json.Read<object>(Json.Write(value));}
    private static object[] Items(object value){return value is IEnumerable&&!(value is string)?((IEnumerable)value).Cast<object>().ToArray():new object[0];}
    private static string Text(object value,string name){return Json.Str(Json.Get(Obj(value),name));}
    private static int Number(object value,string name){return Convert.ToInt32(Json.Get(Obj(value),name));}
    private static object Native(params object[] attachments){return Obj(new{schemaVersion=1,thread=new{id="fixture-work-thread"},turns=new object[0],attachments=attachments});}
    private static object Descriptor(string path,string name="native-name.txt"){return new{name=name,path=path};}
    private static WorkAttachmentProjection Project(object native,bool firstPage=true,CancellationToken token=default(CancellationToken)){return WorkAttachments.Project(Obj(native),firstPage,token);}
    private static void Contract(WorkAttachmentProjection result)
    {
        var summary=Obj(result.Summary);var normalized=Items(Json.Get(Obj(result.Conversation),"attachments"));
        Assert(Number(summary,"availableCount")==result.Attachments.Length,"Available count does not match verified attachments");
        Assert(Json.Write(normalized)==Json.Write(result.Attachments),"Conversation and top-level attachment metadata disagree");
        Assert(Object.Equals(Json.Get(summary,"complete"),false)&&Number(summary,"nativeLimit")==10&&Object.Equals(Json.Get(summary,"firstPageOnly"),true)&&Object.Equals(Json.Get(summary,"temporary"),true),"Native limits or temporary lifetime were hidden");
        Assert(Text(summary,"coverage")=="latest_native_user_uploads"&&Json.Get(summary,"diagnostics") is IEnumerable,"Coverage or diagnostics contract is missing");
        Assert(result.NotIncluded==(result.Attachments.Length==0),"Legacy attachment availability flag contradicts verified files");
        foreach(var raw in result.Attachments){var item=Obj(raw);Assert(Json.Obj(item).Keys.OrderBy(k=>k).SequenceEqual(new[]{"name","path","sizeBytes","temporary"}.OrderBy(k=>k)),"Attachment metadata leaks native descriptor fields or file content");Assert(Object.Equals(Json.Get(item,"temporary"),true),"App-managed attachment was advertised as durable");}
    }
    private static void Omitted(object descriptor,string why)
    {
        var result=Project(Native(descriptor));Contract(result);
        Assert(result.Attachments.Length==0&&Number(result.Summary,"returnedCount")==1&&Number(result.Summary,"unavailableCount")==1,"Unverified path was exposed: "+why);
        Assert(Items(Json.Get(Obj(result.Summary),"diagnostics")).Length>0,"Unavailable attachment has no diagnostic: "+why);
    }
    private sealed class Fixture:IDisposable
    {
        internal readonly string Root;
        private readonly List<string> files=new List<string>(),directories=new List<string>();
        internal Fixture(bool outside=false)
        {
            string temp=Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\','/');Root=Path.Combine(temp,(outside?"creezio-work-attachment-tests-":"codex-file-preview-tests-")+Guid.NewGuid().ToString("N"));
            Assert(RelayStore.SamePath(Path.GetDirectoryName(Root),temp),"Fixture escaped the OS temporary directory");System.IO.Directory.CreateDirectory(Root);directories.Add(Root);
        }
        private void Owned(string path){Assert(path.StartsWith(Root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"Fixture attempted to change an unowned path");}
        internal string File(string name="equipment.txt",byte[] bytes=null)
        {string path=Path.Combine(Root,name);Owned(path);System.IO.File.WriteAllBytes(path,bytes??Encoding.UTF8.GetBytes("owned fixture"));files.Add(path);return path;}
        internal string Directory(string name)
        {string path=Path.Combine(Root,name);Owned(path);System.IO.Directory.CreateDirectory(path);directories.Add(path);return path;}
        internal void OwnFile(string path){Owned(path);files.Add(path);}
        public void Dispose()
        {
            // Delete only exact paths registered by this fixture. No recursive
            // operation or directory traversal is needed, including for links.
            foreach(string file in files.AsEnumerable().Reverse()){Owned(file);if(System.IO.File.Exists(file)||(System.IO.Directory.Exists(file)&&((System.IO.File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)))System.IO.File.Delete(file);}
            foreach(string directory in directories.AsEnumerable().Reverse()){Assert(RelayStore.SamePath(directory,Root)||directory.StartsWith(Root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"Fixture directory escaped its root");if(System.IO.Directory.Exists(directory))System.IO.Directory.Delete(directory,false);}
        }
    }
    private static void Junction(string path,string target)
    {
        string substitute=@"\??\"+Path.GetFullPath(target),print=Path.GetFullPath(target);byte[] sub=Encoding.Unicode.GetBytes(substitute),display=Encoding.Unicode.GetBytes(print);int length=8+sub.Length+2+display.Length+2;var data=new byte[8+length];
        Array.Copy(BitConverter.GetBytes(0xA0000003u),0,data,0,4);Array.Copy(BitConverter.GetBytes((ushort)length),0,data,4,2);Array.Copy(BitConverter.GetBytes((ushort)sub.Length),0,data,10,2);Array.Copy(BitConverter.GetBytes((ushort)(sub.Length+2)),0,data,12,2);Array.Copy(BitConverter.GetBytes((ushort)display.Length),0,data,14,2);Array.Copy(sub,0,data,16,sub.Length);Array.Copy(display,0,data,18+sub.Length,display.Length);
        using(var handle=CreateFile(path,0x40000000,0,IntPtr.Zero,3,0x02200000,IntPtr.Zero)){int returned;if(handle.IsInvalid||!DeviceIoControl(handle,0x000900A4,data,data.Length,IntPtr.Zero,0,out returned,IntPtr.Zero))throw new Win32Exception(Marshal.GetLastWin32Error());}
    }
    private sealed class BridgeFixture
    {
        internal readonly WorkConversations Service;
        internal readonly RelaySession Session;
        internal readonly WorkConversationOwner Owner;
        internal readonly List<string> Calls=new List<string>();
        internal Action DuringRead;
        internal bool Enabled=true;
        internal const string Thread="fixture-native-chatgpt";
        internal BridgeFixture(string root,string path)
        {
            var store=new RelayStore(Path.Combine(root,"attachment-bridge-"+Guid.NewGuid().ToString("N")));
            Session=new RelaySession{Token="attachment-fixture-session",Channel="fixture-channel",Thread="fixture-caller",Home=Path.Combine(store.Root,"caller"),Account="caller-account",RuntimeId="fixture-runtime"};
            Owner=new WorkConversationOwner{Id="fixture-owner",Name="Syntonomy",Account="owner-account",Home=Path.Combine(store.Root,"owner"),DesktopPid=101,DesktopStarted=1001,AnchorThreadId="fixture-anchor"};
            Service=new WorkConversations(store,new WorkConversationDependencies{
                Authorize=session=>{if(session.Token!=Session.Token||session.Thread!=Session.Thread||session.Account!=Session.Account)throw new InvalidOperationException("Unverified fixture source");return new ToolAccessPolicyState{Enabled=Enabled,Revision="fixture-revision"};},
                Pin=instance=>{if(instance!=Owner.Id)throw new InvalidOperationException("Unknown fixture owner");return new WorkConversationOwner{Id=Owner.Id,Name=Owner.Name,Account=Owner.Account,Home=Owner.Home,DesktopPid=Owner.DesktopPid,DesktopStarted=Owner.DesktopStarted,AnchorThreadId=Owner.AnchorThreadId};},
                Call=(owner,tool,args,token)=>{
                    token.ThrowIfCancellationRequested();Calls.Add(tool);
                    if(tool=="list_threads")return Task.FromResult(Obj(new{threads=new object[]{new{id=Thread,title="Certivan attachments",kind="chatgpt"}},pinnedThreads=new object[0]}));
                    if(tool!="read_thread")throw new Exception("An unexpected native operation was attempted: "+tool);
                    bool first=String.IsNullOrEmpty(Json.Str(Json.Get(args,"cursor")));
                    var reply=Obj(new{thread=new{id=Thread,kind="chatgpt"},turns=new object[0],page=new{order="newest_first",hasMore=first,nextCursor=first?"native-second":null},attachments=new object[]{Descriptor(path)}});
                    if(DuringRead!=null)DuringRead();return Task.FromResult(reply);
                }
            });
        }
        internal object Legacy(string cursor=null,CancellationToken token=default(CancellationToken)){return Obj(Service.Read(Session,Owner.Id,Thread,cursor,4,20000,token).GetAwaiter().GetResult());}
        internal string Receipt()
        {var listed=Obj(Service.Catalog(Session,Owner.Id,null,null,"all","active",null,50,CancellationToken.None).GetAwaiter().GetResult());return Text(Items(Json.Get(listed,"conversations")).Single(),"catalogToken");}
        internal object CatalogRead(string receipt,string cursor=null,CancellationToken token=default(CancellationToken)){return Obj(Service.ReadCatalog(Session,Owner.Id,Thread,receipt,cursor,4,20000,token).GetAwaiter().GetResult());}
        internal void ReadOnly(){Assert(Calls.All(tool=>tool=="list_threads"||tool=="read_thread"),"Attachment retrieval attempted an unexpected native operation");}
    }
    internal static void RunAll(Action<string,Action> check,string root)
    {
        check("Work attachment absence is distinguished from an explicit empty native list",()=>{
            foreach(object native in new[]{Obj(new{thread=new{id="fixture"}}),Obj(new{attachments=(object)null})}){var result=Project(native);Contract(result);Assert(Text(result.Summary,"status")=="unsupported_native_response"&&result.NotIncluded&&Number(result.Summary,"returnedCount")==0,"A missing native attachment contract was advertised as an empty complete list");}
            var empty=Project(Native());Contract(empty);Assert(Text(empty.Summary,"status")=="none_returned"&&empty.NotIncluded&&Number(empty.Summary,"returnedCount")==0,"An explicit empty native list was not retained");
        });
        check("Work malformed native attachment list cannot introduce paths",()=>{
            foreach(object malformed in new object[]{"C:\\fictional.txt",new{path="C:\\fictional.txt"},42,true}){var result=Project(new{attachments=malformed});Contract(result);Assert(Text(result.Summary,"status")=="unsupported_native_response"&&result.NotIncluded,"Malformed attachment list was accepted");}
        });
        check("Work available native attachment exposes actual basename size and temporary path only",()=>{
            using(var f=new Fixture()){string path=f.File("batterie-équipement.txt",new byte[]{1,2,3,4,5});var result=Project(Native(new{name="../../misleading.txt",path=path,sizeBytes=9000,url="https://example.invalid/private",content="PRIVATE-DESCRIPTOR-CONTENT"}));Contract(result);var item=Obj(result.Attachments.Single());Assert(Text(result.Summary,"status")=="available"&&Number(result.Summary,"returnedCount")==1&&Number(result.Summary,"unavailableCount")==0,"Available native attachment was omitted");Assert(Text(item,"name")==Path.GetFileName(path)&&RelayStore.SamePath(Text(item,"path"),path)&&Number(item,"sizeBytes")==5,"Untrusted descriptor name or size overrode the verified file");Assert(!Json.Write(result.Conversation).Contains("PRIVATE-DESCRIPTOR-CONTENT"),"Unverified descriptor content leaked");Assert(System.IO.File.Exists(path),"Projection moved or removed an app-managed file");}
        });
        check("Work valid empty native file remains available",()=>{
            using(var f=new Fixture()){var result=Project(Native(Descriptor(f.File("empty.txt",new byte[0]))));Contract(result);Assert(result.Attachments.Length==1&&Number(result.Attachments[0],"sizeBytes")==0,"An empty regular attachment was treated as missing");}
        });
        check("Work projection preserves native conversation fields without mutating its input",()=>{
            using(var f=new Fixture()){string path=f.File();object native=Obj(new{thread=new{id="fixture",title="Original title"},turns=new object[]{new{id="turn",text="Keep this content"}},attachments=new object[]{Descriptor(path,"untrusted-name")}});string before=Json.Write(native);var result=Project(native);Contract(result);Assert(Json.Write(native)==before,"Attachment normalization mutated the native response in place");Assert(Json.Write(Json.Get(Obj(result.Conversation),"turns"))==Json.Write(Json.Get(native,"turns"))&&Text(Json.Get(Obj(result.Conversation),"thread"),"title")=="Original title","Projection changed native conversation content");}
        });
        check("Work partial native attachment failures retain usable files with honest counts",()=>{
            using(var f=new Fixture()){var result=Project(Native(Descriptor(f.File()),Descriptor(Path.Combine(f.Root,"missing.txt"))));Contract(result);Assert(Text(result.Summary,"status")=="available"&&result.Attachments.Length==1&&Number(result.Summary,"returnedCount")==2&&Number(result.Summary,"unavailableCount")==1,"One missing file erased valid attachments or disappeared from diagnostics");}
        });
        check("Work malformed attachment descriptors are omitted individually",()=>{
            var result=Project(Native(null,3,"path in string",new{},new{path=42},new{path=""}));Contract(result);Assert(result.Attachments.Length==0&&Number(result.Summary,"returnedCount")==6&&Number(result.Summary,"unavailableCount")==6,"Malformed descriptors were accepted or not counted");
        });
        check("Work attachment paths never come from message text",()=>{
            using(var f=new Fixture()){string path=f.File();var result=Project(new{turns=new object[]{new{text="Read this attachment: "+path,content=new object[]{new{type="text",text=path}}}},attachments=new object[0]});Contract(result);Assert(result.NotIncluded&&Number(result.Summary,"returnedCount")==0,"Text in an untrusted conversation was interpreted as an attachment descriptor");}
        });
        check("Work attachment paths reject relative URLs UNC devices ADS and control characters",()=>{
            using(var f=new Fixture()){string path=f.File();foreach(string invalid in new[]{"equipment.txt","../equipment.txt","https://example.invalid/file.txt","file:///C:/fixture.txt",@"\\server\share\fixture.txt",@"\\?\C:\fixture.txt",@"\\.\C:\fixture.txt",path+":hidden",path+"\n"})Omitted(Descriptor(invalid),invalid);}
        });
        check("Work attachment path must be a direct native preview file in OS Temp",()=>{
            using(var f=new Fixture())using(var outside=new Fixture(true)){Omitted(Descriptor(outside.File()),"outside native preview directory");string nested=f.Directory("nested");string path=Path.Combine(nested,"child.txt");System.IO.File.WriteAllText(path,"owned child");f.OwnFile(path);Omitted(Descriptor(path),"nested descendant");Omitted(Descriptor(f.Root),"directory instead of file");}
        });
        check("Work attachment canonical path rejects traversal and dot aliases even when target exists",()=>{
            using(var f=new Fixture()){string path=f.File();foreach(string invalid in new[]{Path.Combine(f.Root,".",Path.GetFileName(path)),Path.Combine(f.Root,"..",Path.GetFileName(f.Root),Path.GetFileName(path)),path+".",path+" "})Omitted(Descriptor(invalid),"noncanonical alias");}
        });
        check("Work attachment locks and disappeared files are per-file unavailability",()=>{
            using(var f=new Fixture()){string path=f.File();using(var locked=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None))Omitted(Descriptor(path),"exclusive file lock");System.IO.File.Delete(path);Omitted(Descriptor(path),"file disappeared");}
        });
        check("Work attachment duplicates use verified paths rather than native names",()=>{
            using(var first=new Fixture())using(var second=new Fixture()){string a=first.File("same.txt"),b=second.File("same.txt");var result=Project(Native(Descriptor(a,"same"),Descriptor(b,"same"),Descriptor(a.ToUpperInvariant(),"another name")));Contract(result);Assert(result.Attachments.Length==2&&Number(result.Summary,"returnedCount")==3&&Number(result.Summary,"unavailableCount")==0,"Distinct same-name files were collapsed or identical Windows paths repeated");var paths=result.Attachments.Select(item=>Text(item,"path")).ToArray();Assert(paths.Any(p=>RelayStore.SamePath(p,a))&&paths.Any(p=>RelayStore.SamePath(p,b)),"A verified file was lost during deduplication");}
        });
        check("Work native attachment count is bounded and reports excess descriptors",()=>{
            using(var f=new Fixture()){var native=Enumerable.Range(0,12).Select(index=>Descriptor(f.File("file-"+index+".txt"))).ToArray();var result=Project(Native(native));Contract(result);Assert(result.Attachments.Length==10&&Number(result.Summary,"returnedCount")==12&&Number(result.Summary,"unavailableCount")==2,"Native descriptor limit was ignored or excess files hidden");Assert(Items(Json.Get(Obj(result.Summary),"diagnostics")).Length>0,"Excess native attachments have no diagnostic");}
        });
        check("Work attachment continuation never reuses first-page native descriptors",()=>{
            using(var f=new Fixture()){string path=f.File();using(var locked=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None)){var result=Project(Native(Descriptor(path)),false);Contract(result);Assert(result.NotIncluded&&Text(result.Summary,"status")=="not_requested_on_continuation"&&Number(result.Summary,"returnedCount")==0&&Number(result.Summary,"unavailableCount")==0,"A continuation inspected or exposed first-page attachments");}}
        });
        check("Work cancelled attachment projection propagates cancellation on any page",()=>{
            using(var f=new Fixture())using(var stop=new CancellationTokenSource()){stop.Cancel();foreach(bool first in new[]{true,false}){bool cancelled=false;try{Project(Native(Descriptor(f.File("cancel-"+first+".txt"))),first,stop.Token);}catch(OperationCanceledException){cancelled=true;}Assert(cancelled,"Cancellation was classified as a missing file or ignored");}}
        });
        check("Work attachment preview directory junction is refused without following its target",()=>{
            using(var target=new Fixture())using(var link=new Fixture()){string targetFile=target.File();Junction(link.Root,target.Root);Assert((System.IO.File.GetAttributes(link.Root)&FileAttributes.ReparsePoint)!=0,"Junction fixture was not created");Omitted(Descriptor(Path.Combine(link.Root,Path.GetFileName(targetFile))),"preview directory junction");Assert(System.IO.File.Exists(targetFile),"Attachment projection changed a junction target");}
        });
        check("Work attachment file symlink is refused even inside a native preview directory",()=>{
            using(var f=new Fixture()){string target=f.File("target.txt"),link=Path.Combine(f.Root,"link.txt");bool created=CreateSymbolicLink(link,target,2);if(!created&&Marshal.GetLastWin32Error()==87)created=CreateSymbolicLink(link,target,0);if(!created&&Marshal.GetLastWin32Error()==1314){Console.WriteLine("SKIP Work attachment file symlink fixture: Windows symlink privilege unavailable.");return;}Assert(created,"File symlink fixture unavailable");f.OwnFile(link);Assert((System.IO.File.GetAttributes(link)&FileAttributes.ReparsePoint)!=0,"File symlink fixture is not a reparse point");Omitted(Descriptor(link),"file symlink");Assert(System.IO.File.Exists(target),"Attachment projection changed a file symlink target");}
        });
        check("Work attachment size bound rejects sparse oversized files without allocating their content",()=>{
            using(var f=new Fixture()){string path=f.File("oversize.bin",new byte[0]);using(var file=new FileStream(path,FileMode.Open,FileAccess.Write,FileShare.None)){int returned;Assert(DeviceIoControl(file.SafeFileHandle,0x000900C4,null,0,IntPtr.Zero,0,out returned,IntPtr.Zero),"Sparse file fixture unavailable");file.SetLength(256L*1024*1024+1);}Omitted(Descriptor(path),"file above 256 MiB");}
        });
        check("Work attachments are available through both legacy and catalog reads only on the first page",()=>{
            using(var f=new Fixture()){string path=f.File();var bridge=new BridgeFixture(root,path);object legacy=bridge.Legacy();string receipt=bridge.Receipt();object catalog=bridge.CatalogRead(receipt);
                foreach(object first in new[]{legacy,catalog}){var attachments=Items(Json.Get(first,"attachments"));Assert(attachments.Length==1&&RelayStore.SamePath(Text(attachments[0],"path"),path)&&Text(Json.Get(first,"attachmentSummary"),"status")=="available","One read entry point omitted the same verified native attachment");Assert(Object.Equals(Json.Get(first,"attachmentsNotIncluded"),false)&&Object.Equals(Json.Get(first,"attachmentsComplete"),false),"Read entry point contradicts partial native availability");Assert(Json.Write(attachments)==Json.Write(Json.Get(Json.Get(first,"conversation"),"attachments")),"Read entry point exposes different nested attachment metadata");}
                foreach(object next in new[]{bridge.Legacy("native-second"),bridge.CatalogRead(receipt,Text(catalog,"nextCursor"))})Assert(Items(Json.Get(next,"attachments")).Length==0&&Text(Json.Get(next,"attachmentSummary"),"status")=="not_requested_on_continuation"&&Items(Json.Get(Json.Get(next,"conversation"),"attachments")).Length==0,"A read continuation leaked native first-page descriptors");bridge.ReadOnly();
            }
        });
        check("Work attachment-bearing read responses remain blocked by policy owner drift and cancellation",()=>{
            using(var f=new Fixture()){string path=f.File();foreach(bool catalog in new[]{false,true})foreach(string change in new[]{"policy","owner","cancel"}){
                var bridge=new BridgeFixture(root,path);string receipt=catalog?bridge.Receipt():null;using(var stop=new CancellationTokenSource()){bridge.DuringRead=()=>{if(change=="policy")bridge.Enabled=false;else if(change=="owner")bridge.Owner.Account="changed-owner-account";else stop.Cancel();};bool refused=false;
                    try{if(catalog)bridge.CatalogRead(receipt,token:stop.Token);else bridge.Legacy(token:stop.Token);}catch(OperationCanceledException){Assert(change=="cancel","A policy or owner refusal became cancellation");refused=true;}catch(InvalidOperationException){Assert(change!="cancel","Cancellation became a generic refusal");refused=true;}
                    Assert(refused,"A revoked attachment-bearing response was returned: "+change);bridge.ReadOnly();
                }
            }}
        });
    }
}
