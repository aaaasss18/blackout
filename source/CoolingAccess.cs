// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using TimeoutException=System.TimeoutException;

internal static class CoolingAccess
{
    internal const string ServiceName="BlackoutCoolingV1";
    private const string ServiceKey=@"SYSTEM\CurrentControlSet\Services\"+ServiceName;
    private const string Resource="Blackout.CoolingHost.exe";
    private static readonly SecurityIdentifier SystemSid=new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null);
    private static readonly SecurityIdentifier Admins=new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null);
    private static readonly string Folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Blackout Cooling");
    private static readonly string Host=Path.Combine(Folder,"CoolingHost.exe");

    private static string CommandLine(SecurityIdentifier user){return "\""+Host+"\" "+user.Value;}
    internal static string PipeName(SecurityIdentifier user){return "Blackout.Cooling.v1."+user.Value;}
    internal static SecurityIdentifier User()
    {
        using(var current=WindowsIdentity.GetCurrent())return current.User;
    }
    internal static SecurityIdentifier Account(string value)
    {
        var user=new SecurityIdentifier(value);
        if(!user.IsAccountSid() || user.IsWellKnown(WellKnownSidType.LocalSystemSid))throw new ArgumentException("Invalid cooling account.");
        return user;
    }
    internal static bool Installed(SecurityIdentifier user)
    {
        try
        {
            using(var key=Registry.LocalMachine.OpenSubKey(ServiceKey))
                return key!=null && String.Equals(key.GetValue("ImagePath") as string,CommandLine(user),StringComparison.OrdinalIgnoreCase)
                    && File.Exists(Host);
        }
        catch(System.Security.SecurityException){return false;}
        catch(UnauthorizedAccessException){return false;}
    }
    internal static bool Installed(){return Installed(User());}
    internal static bool BoardInstalled()
    {
        if(!Installed())return false;
        var version=FileVersionInfo.GetVersionInfo(Host);
        return version.FileMajorPart>3 || version.FileMajorPart==3 && version.FileMinorPart>=5;
    }

    internal static Task<bool> ChangeGrant(IntPtr owner,bool enable)
    {
        return Task.Run(()=>
        {
            var user=User();
            using(var run=Process.Start(new ProcessStartInfo(LocalState.Executable,(enable?"--enable-cooling ":"--remove-cooling ")+user.Value)
            {
                UseShellExecute=true,Verb="runas",WindowStyle=ProcessWindowStyle.Hidden,
                WorkingDirectory=Environment.SystemDirectory,ErrorDialog=false,ErrorDialogParentHandle=owner
            }))
                return run!=null && run.WaitForExit(45000) && run.ExitCode==0 && Installed(user)==enable;
        });
    }

    internal static int Install(string account)
    {
        if(!Lighting.IsAdministrator)return 4;
        var user=Account(account);
        if(Installed(user))
        {
            using(var service=new ServiceController(ServiceName))
                if(service.Status!=ServiceControllerStatus.Stopped)return 8;
            var existing=new FileInfo(Host);
            if(!ProtectedDirectory() || (existing.Attributes&FileAttributes.ReparsePoint)!=0)return 6;
            string update=Path.Combine(Folder,"CoolingHost-"+Guid.NewGuid().ToString("N")+".tmp");
            try
            {
                if(!WriteHost(update))return 7;
                File.Replace(update,Host,null);
            }
            finally
            {
                if(File.Exists(update))File.Delete(update);
            }
            return 0;
        }
        using(var key=Registry.LocalMachine.OpenSubKey(ServiceKey))
            if(key!=null)return 5;

        var security=new DirectorySecurity();
        security.SetAccessRuleProtection(true,false);
        security.SetOwner(Admins);
        foreach(var identity in new[]{SystemSid,Admins,user})
        {
            var rights=identity.Equals(user)?FileSystemRights.ReadAndExecute:FileSystemRights.FullControl;
            security.AddAccessRule(new FileSystemAccessRule(identity,rights,
                InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        }
        if(Directory.Exists(Folder))return 6;
        Directory.CreateDirectory(Folder,security);
        if(!ProtectedDirectory())return 6;
        bool registered=false;
        try
        {
            if(!WriteHost(Host))return 7;
            Register(user);
            registered=true;
            return 0;
        }
        finally
        {
            if(!registered)
            {
                try {if(File.Exists(Host))File.Delete(Host);Directory.Delete(Folder,false);}
                catch(IOException) { }
                catch(UnauthorizedAccessException) { }
            }
        }
    }
    private static bool ProtectedDirectory()
    {
        var directory=new DirectoryInfo(Folder);
        return (directory.Attributes&FileAttributes.ReparsePoint)==0 &&
            Admins.Equals(directory.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)));
    }
    private static bool WriteHost(string target)
    {
        // The elevated setup reads the trusted host from its own loaded assembly.
        using(var package=typeof(CoolingAccess).Assembly.GetManifestResourceStream(Resource))
        {
            if(package==null || package.Length<1024 || package.Length>8*1024*1024)return false;
            using(var file=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None))package.CopyTo(file);
        }
        return true;
    }
    internal static int Remove(string account)
    {
        if(!Lighting.IsAdministrator)return 4;
        var user=Account(account);
        if(!Installed(user))return 5;
        // The service restores Auto before stopping. Leave a running session in place for the owner to close.
        using(var control=new ServiceController(ServiceName))
            if(control.Status!=ServiceControllerStatus.Stopped)return 8;
        using(var manager=OpenSCManager(null,null,1))
        using(var service=OpenService(manager,ServiceName,0x10000))
        {
            Check(!manager.IsInvalid && !service.IsInvalid && DeleteService(service));
        }
        if(ProtectedDirectory() && (File.GetAttributes(Host)&FileAttributes.ReparsePoint)==0)
        {
            File.Delete(Host);
            if(Directory.GetFileSystemEntries(Folder).Length==0)Directory.Delete(Folder,false);
        }
        return 0;
    }

    private static void Register(SecurityIdentifier user)
    {
        using(var manager=OpenSCManager(null,null,3))
        {
            Check(!manager.IsInvalid);
            using(var service=CreateService(manager,ServiceName,"Blackout Cooling",0x50000,0x10,3,1,
                CommandLine(user),null,IntPtr.Zero,null,null,null))
            {
                Check(!service.IsInvalid);
                try
                {
                    const string manage="CCDCLCSWRPWPDTLOCRSDRCWDWO";
                    string sddl="D:P(A;;"+manage+";;;SY)(A;;"+manage+";;;BA)(A;;LCRP;;;"+user.Value+")";
                    IntPtr descriptor;
                    Check(ConvertStringSecurityDescriptorToSecurityDescriptor(sddl,1,out descriptor,IntPtr.Zero));
                    try {Check(SetServiceObjectSecurity(service,4,descriptor));}
                    finally {LocalFree(descriptor);}
                }
                catch {DeleteService(service);throw;}
            }
        }
    }

    internal static uint ServicePid()
    {
        using(var manager=OpenSCManager(null,null,1))
        {
            if(manager.IsInvalid)return 0;
            using(var service=OpenService(manager,ServiceName,4))
            {
                ServiceStatus data; int size;
                return !service.IsInvalid && QueryServiceStatusEx(service,0,out data,Marshal.SizeOf(typeof(ServiceStatus)),out size)?data.Pid:0;
            }
        }
    }
    private static void Check(bool success){if(!success)throw new Win32Exception(Marshal.GetLastWin32Error());}
    private sealed class ServiceHandle:SafeHandleZeroOrMinusOneIsInvalid
    {
        private ServiceHandle():base(true){}
        protected override bool ReleaseHandle(){return CloseServiceHandle(handle);}
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        internal uint Type,State,Accepted,Win32Code,ServiceCode,Checkpoint,Hint,Pid,Flags;
    }
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern ServiceHandle OpenSCManager(string machine,string database,uint access);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern ServiceHandle OpenService(ServiceHandle manager,string service,uint access);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern ServiceHandle CreateService(ServiceHandle manager,string name,string display,uint access,uint type,uint start,
        uint error,string path,string group,IntPtr tag,string dependencies,string account,string password);
    [DllImport("advapi32.dll",SetLastError=true)]
    private static extern bool CloseServiceHandle(IntPtr handle);
    [DllImport("advapi32.dll",SetLastError=true)]
    private static extern bool DeleteService(ServiceHandle service);
    [DllImport("advapi32.dll",SetLastError=true)]
    private static extern bool SetServiceObjectSecurity(ServiceHandle service,uint info,IntPtr security);
    [DllImport("advapi32.dll",SetLastError=true)]
    private static extern bool QueryServiceStatusEx(ServiceHandle service,int level,out ServiceStatus data,int bytes,out int needed);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string sddl,uint revision,out IntPtr descriptor,IntPtr size);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr value);
}

internal static class CoolingAccessProtocol
{
    internal const int CommandLimit=4096, FrameLimit=196608;
    internal const byte Hello=0x34;
    internal const PipeAccessRights ClientRights=PipeAccessRights.Read|PipeAccessRights.WriteData|PipeAccessRights.Synchronize;
    [DllImport("kernel32.dll",SetLastError=true)]
    internal static extern bool GetNamedPipeServerProcessId(SafePipeHandle handle,out uint pid);

    internal static bool WaitForClient(NamedPipeServerStream pipe,int timeout)
    {
        var connection=pipe.BeginWaitForConnection(null,null);
        using(var done=connection.AsyncWaitHandle)
        {
            if(!done.WaitOne(timeout))return false;
            pipe.EndWaitForConnection(connection);
            return true;
        }
    }

    internal static async Task<T> Receive<T>(Stream stream,int limit) where T:class
    {
        var size=new byte[4];
        if(!await Read(stream,size).ConfigureAwait(false))return null;
        int bytes=BitConverter.ToInt32(size,0);
        if(bytes<1 || bytes>limit)throw new InvalidDataException("Invalid cooling message size.");
        var payload=new byte[bytes];
        if(!await Read(stream,payload).ConfigureAwait(false))throw new EndOfStreamException();
        return BenchJson.Read<T>(payload);
    }
    private static async Task<bool> Read(Stream stream,byte[] bytes)
    {
        int position=0;
        while(position<bytes.Length)
        {
            int count=await stream.ReadAsync(bytes,position,bytes.Length-position).ConfigureAwait(false);
            if(count==0)return false;
            position+=count;
        }
        return true;
    }
    internal static async Task Send<T>(Stream stream,T message,int limit)
    {
        var bytes=BenchJson.Bytes(message);
        if(bytes.Length>limit)throw new InvalidDataException("Cooling message is too large.");
        byte[] length=BitConverter.GetBytes(bytes.Length);
        await stream.WriteAsync(length,0,length.Length).ConfigureAwait(false);
        await stream.WriteAsync(bytes,0,bytes.Length).ConfigureAwait(false);
    }
}

internal sealed class CoolingServiceEntry:ServiceBase
{
    private readonly SecurityIdentifier account;
    private readonly object gate=new object();
    private Thread worker;
    private NamedPipeServerStream channel;
    private bool stopping;
    private CoolingServiceEntry(SecurityIdentifier account)
    {
        this.account=account;ServiceName=CoolingAccess.ServiceName;AutoLog=false;
    }
    internal static int Main(string[] args)
    {
        using(var identity=WindowsIdentity.GetCurrent())
        {
            if(!identity.IsSystem || args.Length!=1)return 4;
        }
        CoolingWorker.AttachSensors();
        Run(new CoolingServiceEntry(CoolingAccess.Account(args[0])));
        return 0;
    }
    protected override void OnStart(string[] args)
    {
        worker=new Thread(Serve){IsBackground=true,Name="Blackout cooling"};
        worker.Start();
    }
    private void Serve()
    {
        try
        {
            var acl=new PipeSecurity();
            var system=new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null);
            acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),
                PipeAccessRights.FullControl,AccessControlType.Deny));
            acl.AddAccessRule(new PipeAccessRule(system,PipeAccessRights.FullControl,AccessControlType.Allow));
            acl.AddAccessRule(new PipeAccessRule(account,CoolingAccessProtocol.ClientRights,AccessControlType.Allow));
            using(var pipe=new NamedPipeServerStream(CoolingAccess.PipeName(account),PipeDirection.InOut,1,
                PipeTransmissionMode.Byte,PipeOptions.Asynchronous,4096,65536,acl))
            {
                lock(gate){if(stopping)return;channel=pipe;}
                if(!CoolingAccessProtocol.WaitForClient(pipe,12000))return;
                var hello=new byte[1];
                var greeting=pipe.ReadAsync(hello,0,hello.Length);
                if(!greeting.Wait(3000) || greeting.Result!=1 || hello[0]!=CoolingAccessProtocol.Hello)return;
                bool verified=false;
                pipe.RunAsClient(()=>
                {
                    using(var peer=WindowsIdentity.GetCurrent())verified=account.Equals(peer.User);
                });
                if(!verified)return;
                CoolingWorker.RunSession(()=>CoolingAccessProtocol.Receive<CoolingCommand>(pipe,CoolingAccessProtocol.CommandLimit),frame=>
                {
                    var send=CoolingAccessProtocol.Send(pipe,frame,CoolingAccessProtocol.FrameLimit);
                    if(!send.Wait(1000))throw new TimeoutException();
                    send.GetAwaiter().GetResult();
                });
            }
        }
        catch(Exception e)
        {
            if(e is OutOfMemoryException || e is StackOverflowException)throw;
        }
        finally
        {
            lock(gate)
            {
                channel=null;
                if(!stopping)ThreadPool.QueueUserWorkItem(_=>Stop());
            }
        }
    }
    protected override void OnStop()
    {
        lock(gate)
        {
            stopping=true;
            if(channel!=null)channel.Dispose();
        }
        if(worker!=null && !worker.Join(4000)){RequestAdditionalTime(7000);worker.Join(6500);}
    }
}

internal sealed class CoolingAccessClient:IDisposable
{
    private readonly NamedPipeClientStream pipe;
    private CoolingAccessClient(NamedPipeClientStream pipe){this.pipe=pipe;}
    internal static Task<CoolingAccessClient> Open()
    {
        return Task.Run(()=>
        {
            var user=CoolingAccess.User();
            if(!CoolingAccess.Installed(user))throw new IOException("Cooling access unavailable.");
            using(var service=new ServiceController(CoolingAccess.ServiceName))
            {
                if(service.Status==ServiceControllerStatus.StopPending)
                    service.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromMilliseconds(3500));
                if(service.Status==ServiceControllerStatus.Stopped)service.Start();
            }
            var pipe=new NamedPipeClientStream(".",CoolingAccess.PipeName(user),CoolingAccessProtocol.ClientRights,
                PipeOptions.Asynchronous,TokenImpersonationLevel.Identification,HandleInheritability.None);
            try
            {
                pipe.Connect(4500);
                uint peer;
                if(!CoolingAccessProtocol.GetNamedPipeServerProcessId(pipe.SafePipeHandle,out peer) ||
                    peer==0 || peer!=CoolingAccess.ServicePid())throw new IOException("Wrong cooling service endpoint.");
                pipe.WriteByte(CoolingAccessProtocol.Hello);
                return new CoolingAccessClient(pipe);
            }
            catch{pipe.Dispose();throw;}
        });
    }
    internal async Task<ThermalFrame> Exchange(CoolingCommand request)
    {
        var exchange=SendRead(request);
        if(await Task.WhenAny(exchange,Task.Delay(2900)).ConfigureAwait(false)!=exchange)throw new TimeoutException();
        return await exchange.ConfigureAwait(false);
    }
    private async Task<ThermalFrame> SendRead(CoolingCommand request)
    {
        await CoolingAccessProtocol.Send(pipe,request,CoolingAccessProtocol.CommandLimit).ConfigureAwait(false);
        var frame=await CoolingAccessProtocol.Receive<ThermalFrame>(pipe,CoolingAccessProtocol.FrameLimit).ConfigureAwait(false);
        if(frame==null || !frame.ThroughAccess)throw new EndOfStreamException();
        return frame;
    }
    public void Dispose(){pipe.Dispose();}
}
