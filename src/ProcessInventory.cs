using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Creezio.Switcher
{
    internal static class ProcessInventory
    {
        private const int MaximumBytes=64*1024*1024, MaximumAttempts=8;
        private const int LengthMismatch=unchecked((int)0xC0000004), BufferTooSmall=unchecked((int)0xC0000023);
        [StructLayout(LayoutKind.Sequential)] private struct NativeString
        {public ushort Length,MaximumLength;public IntPtr Buffer;}
        // SYSTEM_PROCESS_INFORMATION prefix. Windows keeps the creation time in
        // the reserved timing area of its public declaration, at byte 32.
        [StructLayout(LayoutKind.Sequential)] private struct NativeProcessPrefix
        {
            public uint NextEntryOffset,NumberOfThreads;
            public long WorkingSetPrivateSize;
            public uint HardFaultCount,NumberOfThreadsHighWatermark;
            public ulong CycleTime;
            public long CreateTime,UserTime,KernelTime;
            public NativeString ImageName;
            public int BasePriority;
            public IntPtr UniqueProcessId;
        }
        [DllImport("ntdll.dll")] private static extern int NtQuerySystemInformation(int informationClass,IntPtr buffer,int length,out int returned);

        internal static long? Started(int pid)
        {
            if(pid<=0)throw new ArgumentOutOfRangeException("pid");
            using(var self=Process.GetCurrentProcess()) {
                int selfPid=self.Id;long selfTicks=self.StartTime.ToUniversalTime().Ticks;
                int length=65536;
                for(int attempt=0;attempt<MaximumAttempts;attempt++) {
                    IntPtr buffer=Marshal.AllocHGlobal(length);
                    try {
                        int returned;int status=NtQuerySystemInformation(5,buffer,length,out returned);
                        if(status==0) {
                            if(returned<=0||returned>length)throw new InvalidDataException("La taille de la liste des processus Windows est invalide.");
                            return Parse(buffer,returned,pid,selfPid,selfTicks);
                        }
                        if(status!=LengthMismatch&&status!=BufferTooSmall)
                            throw new InvalidOperationException("La liste des processus Windows est indisponible (0x"+unchecked((uint)status).ToString("X8")+").");
                        if(returned<0)throw new InvalidDataException("La taille de la liste des processus Windows est invalide.");
                        long next=Math.Max((long)length*2,(long)returned+65536);
                        if(next>MaximumBytes)throw new InvalidOperationException("La liste des processus Windows dépasse la limite de lecture.");
                        length=(int)next;
                    } finally {Marshal.FreeHGlobal(buffer);}
                }
            }
            throw new InvalidOperationException("La liste des processus Windows a changé pendant sa lecture.");
        }

        internal static long? Parse(IntPtr buffer,int length,int pid,int selfPid,long selfTicks)
        {
            int prefixSize=Marshal.SizeOf(typeof(NativeProcessPrefix));
            if(buffer==IntPtr.Zero||length<prefixSize||length>MaximumBytes||pid<=0||selfPid<=0||selfTicks<=0)
                throw new InvalidDataException("La liste des processus Windows est invalide.");
            if(Marshal.OffsetOf(typeof(NativeProcessPrefix),"CreateTime").ToInt32()!=32||
                Marshal.OffsetOf(typeof(NativeProcessPrefix),"UniqueProcessId").ToInt32()!=(IntPtr.Size==8?80:68))
                throw new InvalidDataException("Le format de la liste des processus Windows n'est pas reconnu.");
            bool selfFound=false,targetFound=false;long? targetTicks=null;int offset=0;
            while(true) {
                if(offset<0||offset>length-prefixSize)throw new InvalidDataException("Un enregistrement de processus Windows est incomplet.");
                var row=(NativeProcessPrefix)Marshal.PtrToStructure(IntPtr.Add(buffer,offset),typeof(NativeProcessPrefix));
                int remaining=length-offset;uint next=row.NextEntryOffset;
                if(next!=0&&(next<(uint)prefixSize||next>(uint)(remaining-prefixSize)||next%(uint)IntPtr.Size!=0))
                    throw new InvalidDataException("Un décalage de la liste des processus Windows est invalide.");
                int end=next==0?length:offset+(int)next;
                if(row.ImageName.Length>row.ImageName.MaximumLength||row.ImageName.Length%2!=0)
                    throw new InvalidDataException("Le nom d'un processus Windows est invalide.");
                if(row.ImageName.Length>0) {
                    long nameOffset=row.ImageName.Buffer.ToInt64()-buffer.ToInt64();
                    if(nameOffset<offset+prefixSize||nameOffset>(long)end-row.ImageName.Length)
                        throw new InvalidDataException("Le nom d'un processus Windows sort de son enregistrement.");
                }
                long rowPid=row.UniqueProcessId.ToInt64();
                if(rowPid==selfPid||rowPid==pid) {
                    if(row.CreateTime<=0)throw new InvalidDataException("La date de création d'un processus Windows est indisponible.");
                    long ticks;
                    try{ticks=DateTime.FromFileTimeUtc(row.CreateTime).Ticks;}
                    catch(ArgumentOutOfRangeException){throw new InvalidDataException("La date de création d'un processus Windows est invalide.");}
                    if(rowPid==selfPid) {
                        if(selfFound||ticks!=selfTicks)throw new InvalidDataException("L'identité du processus courant ne valide pas la liste Windows.");
                        selfFound=true;
                    }
                    if(rowPid==pid) {
                        if(targetFound)throw new InvalidDataException("Un processus Windows apparaît plusieurs fois dans la liste.");
                        targetFound=true;targetTicks=ticks;
                    }
                }
                if(next==0)break;
                offset+=(int)next;
            }
            if(!selfFound)throw new InvalidDataException("Le processus courant est absent de la liste Windows.");
            return targetTicks;
        }
    }
}
