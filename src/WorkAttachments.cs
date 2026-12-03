using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Creezio.Switcher
{
    internal sealed class WorkAttachmentProjection
    {
        internal object Conversation;
        internal object[] Attachments;
        internal object Summary;
        internal bool NotIncluded { get { return Attachments.Length==0; } }
    }

    // Only inspect files already materialized by the authenticated native read.
    // No arbitrary path argument, file copy, content read or remote download.
    internal static class WorkAttachments
    {
        private const int NativeLimit=10;
        private const long MaximumBytes=256L*1024*1024;
        private const string DirectoryPrefix="codex-file-preview-";

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern uint GetFinalPathNameByHandle(SafeFileHandle file,StringBuilder path,uint length,uint flags);

        private static string NativePath(object value)
        {
            string raw=value as string;
            if(String.IsNullOrWhiteSpace(raw)||raw.Length>32767||raw.Any(Char.IsControl)||raw.Length<3||!Char.IsLetter(raw[0])||raw[1]!=':'||(raw[2]!='\\'&&raw[2]!='/')||raw.IndexOf(':',2)>=0)throw new IOException("Unverified native attachment path.");
            // The native writer returns an absolute, canonical direct child.
            string path=Path.GetFullPath(raw),normal=raw.Replace('/','\\');
            if(!String.Equals(path,normal,StringComparison.OrdinalIgnoreCase)||normal.Split('\\').Any(part=>part=="."||part==".."||part.EndsWith(" ",StringComparison.Ordinal)||part.EndsWith(".",StringComparison.Ordinal)))throw new IOException("Noncanonical native attachment path.");
            string parent=Path.GetDirectoryName(path),temp=Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\','/');
            string folder=parent==null?null:Path.GetFileName(parent);
            if(parent==null||!RelayStore.SamePath(Path.GetDirectoryName(parent),temp)||folder==null||!folder.StartsWith(DirectoryPrefix,StringComparison.OrdinalIgnoreCase)||folder.Length<=DirectoryPrefix.Length)throw new IOException("Attachment outside the native temporary directory.");
            SafeFiles.RejectLinks(path);return path;
        }

        private static object Inspect(object row,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(!(row is IDictionary<string,object>))throw new IOException("Invalid native attachment descriptor.");
            string path=NativePath(Json.Get(row,"path"));
            using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){
                token.ThrowIfCancellationRequested();SafeFiles.RejectLinks(path);
                if((File.GetAttributes(path)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)throw new IOException("Not a regular native attachment.");
                var final=new StringBuilder(32768);uint length=GetFinalPathNameByHandle(file.SafeFileHandle,final,(uint)final.Capacity,0);
                if(length==0||length>=final.Capacity||!String.Equals(final.ToString(),"\\\\?\\"+path,StringComparison.OrdinalIgnoreCase))throw new IOException("Native attachment path changed.");
                long size=file.Length;if(size<0||size>MaximumBytes)throw new IOException("Native attachment exceeds the supported size.");
                token.ThrowIfCancellationRequested();
                return new Dictionary<string,object>{{"name",Path.GetFileName(path)},{"path",path},{"sizeBytes",size},{"temporary",true}};
            }
        }

        internal static WorkAttachmentProjection Project(object nativeConversation,bool firstPage,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var copy=Json.Obj(Json.Read<object>(Json.Write(nativeConversation)));
            object raw=Json.Get(copy,"attachments");
            var attachments=new List<object>();var diagnostics=new List<string>();
            int returned=0,unavailable=0;string status;
            if(!firstPage){status="not_requested_on_continuation";diagnostics.Add("attachments_only_on_first_page");}
            else if(!(raw is IList)||raw is string){status="unsupported_native_response";diagnostics.Add("native_attachment_list_unavailable");}
            else{
                var rows=(IList)raw;returned=rows.Count;var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for(int index=0;index<Math.Min(rows.Count,NativeLimit);index++){
                    token.ThrowIfCancellationRequested();
                    try{
                        var item=Inspect(rows[index],token);string path=Json.Str(Json.Get(item,"path"));
                        if(seen.Add(path))attachments.Add(item);
                    }
                    catch(IOException){unavailable++;}
                    catch(UnauthorizedAccessException){unavailable++;}
                    catch(SecurityException){unavailable++;}
                    catch(ArgumentException){unavailable++;}
                    catch(NotSupportedException){unavailable++;}
                }
                if(unavailable>0)diagnostics.Add("native_attachments_unavailable_or_unverified");
                if(rows.Count>NativeLimit){unavailable+=rows.Count-NativeLimit;diagnostics.Add("native_attachment_limit_exceeded");}
                status=attachments.Count>0?"available":"none_returned";
                if(returned>0&&attachments.Count==0)diagnostics.Add("no_usable_native_attachment");
                diagnostics.Add("native_user_uploads_only_coverage_unverified");
            }
            token.ThrowIfCancellationRequested();var items=attachments.ToArray();copy["attachments"]=items;
            return new WorkAttachmentProjection{Conversation=copy,Attachments=items,Summary=new{status=status,availableCount=items.Length,returnedCount=returned,unavailableCount=unavailable,complete=false,nativeLimit=NativeLimit,firstPageOnly=true,temporary=true,coverage="latest_native_user_uploads",diagnostics=diagnostics.ToArray()}};
        }
    }
}
