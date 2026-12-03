using System;
using System.Text;

namespace Creezio.Switcher
{
    // Inline tool arguments are bounded independently of connector responses.
    // The larger request envelope accommodates the provider's 4 MiB PDF in
    // canonical base64, its page text and the MCP/broker/native RPC wrappers.
    internal static class ToolPayloadLimits
    {
        internal const int ArgumentsBytes=8*1024*1024;
        internal const int RequestFrameBytes=16*1024*1024;
        private const int CanonicalBytes=64*1024*1024;
#if NETCOREAPP
        // Private protocol bodies are not embedded in HTML. Avoid turning every
        // base64 '+' into six ASCII characters while retaining all converters.
        private static readonly System.Text.Json.JsonSerializerOptions RequestOptions=new System.Text.Json.JsonSerializerOptions(Desktop.JsonCompatibility.Options){Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
#endif
        internal static bool FitsRequestFrame(string value)
        {return value!=null&&value.Length<=RequestFrameBytes&&Encoding.UTF8.GetByteCount(value)<=RequestFrameBytes;}
        internal static string WriteRequest(object value)
        {
#if NETCOREAPP
            string result=System.Text.Json.JsonSerializer.Serialize(value,RequestOptions);
#else
            string result=new System.Web.Script.Serialization.JavaScriptSerializer{MaxJsonLength=RequestFrameBytes}.Serialize(value);
#endif
            if(!FitsRequestFrame(result))throw new InvalidOperationException("Requete d'outils limitee a 16 Mio UTF-8.");return result;
        }
        internal static string WriteCanonical(object value)
        {
            // Persisted fingerprints must keep the historical encoder, including
            // HTML-sensitive characters. Its expansion is bounded separately;
            // these bytes are hashed locally and never become a request frame.
#if NETCOREAPP
            string result=Json.Write(value);
#else
            string result=new System.Web.Script.Serialization.JavaScriptSerializer{MaxJsonLength=CanonicalBytes}.Serialize(value);
#endif
            if(result.Length>CanonicalBytes||Encoding.UTF8.GetByteCount(result)>CanonicalBytes)throw new InvalidOperationException("Empreinte canonique trop volumineuse.");return result;
        }
        internal static T ReadRequest<T>(string value)
        {
            if(!FitsRequestFrame(value))throw new InvalidOperationException("Requete d'outils limitee a 16 Mio UTF-8.");
#if NETCOREAPP
            return System.Text.Json.JsonSerializer.Deserialize<T>(value,Desktop.JsonCompatibility.Options);
#else
            return new System.Web.Script.Serialization.JavaScriptSerializer{MaxJsonLength=RequestFrameBytes}.Deserialize<T>(value);
#endif
        }
    }
}
