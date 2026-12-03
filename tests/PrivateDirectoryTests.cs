using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using Creezio.Switcher;

internal static class PrivateDirectoryTests
{
    private static void Assert(bool value,string reason){if(!value)throw new Exception(reason);}
    private static string Folder(string root,string label){string path=Path.Combine(root,"private-directory-"+label+"-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(path);return path;}
    private static DirectorySecurity Read(string path)
    {
#if NETCOREAPP
        return new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access);
#else
        return Directory.GetAccessControl(path,AccessControlSections.Access);
#endif
    }
    private static void Write(string path,DirectorySecurity security)
    {
#if NETCOREAPP
        new DirectoryInfo(path).SetAccessControl(security);
#else
        Directory.SetAccessControl(path,security);
#endif
    }
    private static DirectorySecurity Expected(bool reverse=false)
    {
        var security=new DirectorySecurity();security.SetAccessRuleProtection(true,false);
        var owner=new FileSystemAccessRule(WindowsIdentity.GetCurrent().User,FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow);
        var system=new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow);
        security.AddAccessRule(reverse?system:owner);security.AddAccessRule(reverse?owner:system);return security;
    }
    private static void Private(string path,ref int writes)
    {
        int count=0;SafeFiles.PrivateDirectory(path,Read,(target,security)=>{count++;Write(target,security);});writes+=count;
    }
    internal static void RunAll(Action<string,Action> check,string root)
    {
        check("private directory skips repeated ACL writes only after reading exact protected access rules",()=>{
            string path=Folder(root,"repeat");int writes=0;Private(path,ref writes);var before=Read(path).GetSecurityDescriptorSddlForm(AccessControlSections.Access);
            for(int at=0;at<12;at++)Private(path,ref writes);
            Assert(writes==1&&Same(path)&&Read(path).GetSecurityDescriptorSddlForm(AccessControlSections.Access)==before,"A conforming ACL was rewritten or its policy changed");
        });
        check("private directory repairs an extra access grant and checks again on every call",()=>{
            string path=Folder(root,"tampered");SafeFiles.PrivateDirectory(path);var tampered=Read(path);
            tampered.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid,null),FileSystemRights.ReadAndExecute,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));Write(path,tampered);
            Assert(!Same(path),"Fixture did not add an unexpected access grant");int writes=0;Private(path,ref writes);Private(path,ref writes);Assert(writes==1&&Same(path),"Unexpected access was retained or a repaired ACL was rewritten");
        });
        check("private directory repairs inheritance even when explicit grants match",()=>{
            string path=Folder(root,"inheritance");SafeFiles.PrivateDirectory(path);var inherited=Read(path);inherited.SetAccessRuleProtection(false,false);Write(path,inherited);
            Assert(!Read(path).AreAccessRulesProtected,"Fixture did not enable ACL inheritance");int writes=0;Private(path,ref writes);Assert(writes==1&&Same(path)&&Read(path).AreAccessRulesProtected,"Inherited access was considered equivalent to private access");
        });
        check("private directory requires canonical exact rules and permits canonical allow ordering",()=>{
            var expected=Expected();Assert(SafeFiles.SamePrivateDirectoryAccess(Expected(true),expected),"Equivalent canonical allow ordering was rejected");
            var changed=Expected();changed.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid,null),FileSystemRights.ReadData,AccessControlType.Deny));Assert(!SafeFiles.SamePrivateDirectoryAccess(changed,expected),"An extra deny rule was ignored");
            var unprotected=Expected();unprotected.SetAccessRuleProtection(false,false);Assert(!SafeFiles.SamePrivateDirectoryAccess(unprotected,expected),"An unprotected ACL was accepted");
            var noncanonical=new DirectorySecurity();string sid=WindowsIdentity.GetCurrent().User.Value;
            noncanonical.SetSecurityDescriptorSddlForm("D:P(A;OICI;FA;;;"+sid+")(D;OICI;FR;;;WD)(A;OICI;FA;;;SY)",AccessControlSections.Access);
            Assert(!noncanonical.AreAccessRulesCanonical&&!SafeFiles.SamePrivateDirectoryAccess(noncanonical,expected),"A noncanonical ACL was accepted");
        });
        check("private directory falls back to normal ACL repair after access policy read errors",()=>{
            foreach(Exception failure in new Exception[]{new IOException("fixture read"),new UnauthorizedAccessException("fixture access"),new System.Security.SecurityException("fixture security"),new InvalidOperationException("fixture descriptor")}){
                string path=Folder(root,"read-error");int writes=0;
                SafeFiles.PrivateDirectory(path,target=>{throw failure;},(target,security)=>{writes++;Write(target,security);});Assert(writes==1&&Same(path),"An ACL read failure skipped the normal repair path");
            }
        });
        check("private directory propagates repair failure instead of accepting unknown access policy",()=>{
            string path=Folder(root,"write-error");bool refused=false;
            try{SafeFiles.PrivateDirectory(path,target=>{throw new IOException("fixture read");},(target,security)=>{throw new UnauthorizedAccessException("fixture repair");});}catch(UnauthorizedAccessException){refused=true;}
            Assert(refused,"ACL repair failure was hidden");
        });
    }
    private static bool Same(string path){return SafeFiles.SamePrivateDirectoryAccess(Read(path),Expected());}
}
