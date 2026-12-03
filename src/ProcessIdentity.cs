using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Creezio.Switcher
{
    internal static class ProcessIdentity
    {
        private const uint QueryLimitedInformation=0x1000, Synchronize=0x100000;
        [DllImport("kernel32.dll",SetLastError=true)] private static extern IntPtr OpenProcess(uint access,bool inherit,int pid);
        [DllImport("kernel32.dll",SetLastError=true)] private static extern bool GetProcessTimes(IntPtr process,out long created,out long exited,out long kernel,out long user);
        [DllImport("kernel32.dll",SetLastError=true)] private static extern uint WaitForSingleObject(IntPtr process,uint milliseconds);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);

        private static IntPtr Open(uint access,int pid)
        {
            var handle=OpenProcess(access,false,pid);
            if(handle==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
            return handle;
        }
        private static long Started(IntPtr handle)
        {
            long created,exited,kernel,user;
            if(!GetProcessTimes(handle,out created,out exited,out kernel,out user))throw new Win32Exception(Marshal.GetLastWin32Error());
            return DateTime.FromFileTimeUtc(created).Ticks;
        }
        private static uint Wait(IntPtr handle)
        {
            uint result=WaitForSingleObject(handle,0);
            if(result==UInt32.MaxValue)throw new Win32Exception(Marshal.GetLastWin32Error());
            return result;
        }
        internal static bool Matches(int pid,long ticks)
        {return Matches(pid,ticks,Open,Started,Wait,handle=>{CloseHandle(handle);},ProcessInventory.Started);}

        internal static bool Matches(int pid,long ticks,Func<uint,int,IntPtr> open,Func<IntPtr,long> started,Func<IntPtr,uint> wait,Action<IntPtr> close,Func<int,long?> inventory)
        {
            if(pid<=0||ticks<=0)return false;
            IntPtr handle;
            try{handle=open(QueryLimitedInformation|Synchronize,pid);}
            catch(Win32Exception error){
                if(error.NativeErrorCode==87)return false; // The PID no longer exists.
                if(error.NativeErrorCode!=5)throw;
                // A protected process can reuse an old PID while denying SYNCHRONIZE.
                // Limited query rights suffice to disprove that saved identity.
                try{handle=open(QueryLimitedInformation,pid);}
                catch(Win32Exception limitedError){
                    if(limitedError.NativeErrorCode==87)return false;
                    if(limitedError.NativeErrorCode==5){
                        // Some Windows services deny even limited handles. The system
                        // inventory can still prove that the saved process is gone.
                        bool replaced=false;
                        try{long? observed=inventory(pid);replaced=!observed.HasValue||observed.Value!=ticks;}
                        catch{ /* An unavailable or unverified snapshot cannot clear the refusal. */ }
                        if(replaced)return false;
                    }
                    throw;
                }
                try{if(started(handle)!=ticks)return false;}
                finally{close(handle);}
                // Matching creation time without a liveness check is still uncertain.
                throw;
            }
            try{
                if(started(handle)!=ticks)return false;
                // Check the same handle, avoiding PID reuse between identity and liveness.
                uint status=wait(handle);
                if(status==0)return false;
                if(status==258)return true;
                throw new InvalidOperationException("L’état du processus ne peut pas être vérifié.");
            }finally{close(handle);}
        }
    }
}
