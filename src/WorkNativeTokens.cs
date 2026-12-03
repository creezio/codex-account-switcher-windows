using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Creezio.Switcher
{
    internal sealed class WorkNativeTokenEnvelope
    {
        public int Version {get;set;}
        public string Purpose {get;set;} public string Binding {get;set;} public string Payload {get;set;}
        public long IssuedTicks {get;set;} public long ExpiresTicks {get;set;}
    }

    // Opaque, expiring capabilities stay on this Windows user and installation.
    // They never replace live caller, policy, account or desktop verification.
    internal sealed class WorkNativeTokens
    {
        internal const int MaximumLength=32768;
        private readonly byte[] entropy;
        private readonly Func<DateTime> now;
        internal WorkNativeTokens(string root,Func<DateTime> clock)
        {entropy=Encoding.UTF8.GetBytes("Creezio.Work.Native.v1:"+root.TrimEnd('\\','/').ToUpperInvariant());now=clock??(()=>DateTime.UtcNow);}

        internal static string Digest(params string[] values)
        {
            var framed=new StringBuilder();foreach(string value in values){string part=value??"";framed.Append(part.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(part);}
            using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(framed.ToString()))).Replace("-","").ToLowerInvariant();
        }

        internal string Encode(string purpose,string binding,object value)
        {
            DateTime instant=now().ToUniversalTime();
            var record=new WorkNativeTokenEnvelope{Version=1,Purpose=purpose,Binding=binding,IssuedTicks=instant.Ticks,ExpiresTicks=instant.AddMinutes(30).Ticks,Payload=Json.Write(value)};
            byte[] clear=Encoding.UTF8.GetBytes(Json.Write(record));
            try{string encoded=Convert.ToBase64String(ProtectedData.Protect(clear,entropy,DataProtectionScope.CurrentUser));if(encoded.Length>MaximumLength)throw new InvalidOperationException("Le curseur natif depasse la taille autorisee. Recommencez la recherche.");return encoded;}
            finally{Array.Clear(clear,0,clear.Length);}
        }

        internal T Decode<T>(string encoded,string purpose,string binding)
        {
            byte[] clear=null;
            try{
                if(String.IsNullOrWhiteSpace(encoded)||encoded.Length>MaximumLength)throw new InvalidOperationException();
                clear=ProtectedData.Unprotect(Convert.FromBase64String(encoded),entropy,DataProtectionScope.CurrentUser);
                var record=Json.Read<WorkNativeTokenEnvelope>(Encoding.UTF8.GetString(clear));long ticks=now().ToUniversalTime().Ticks;
                if(record==null||record.Version!=1||record.Purpose!=purpose||record.Binding!=binding||record.IssuedTicks>ticks||record.ExpiresTicks<=ticks||record.ExpiresTicks-record.IssuedTicks!=TimeSpan.FromMinutes(30).Ticks||record.Payload==null)throw new InvalidOperationException();
                return Json.Read<T>(record.Payload);
            }catch(Exception error){if(error is OutOfMemoryException||error is OperationCanceledException)throw;throw new InvalidOperationException("Le justificatif ou curseur Work est invalide, expire ou lie a un autre contexte. Recommencez la recherche.");}
            finally{if(clear!=null)Array.Clear(clear,0,clear.Length);}
        }
    }
}
