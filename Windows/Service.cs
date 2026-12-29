using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using Microsoft.Win32.SafeHandles;

static class Native
{
    const string Guid = "{8BE4DF61-93CA-11D2-AA0D-00E098032B8C}";
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern uint GetFirmwareEnvironmentVariable(string key,string guid,[Out] byte[] bytes,uint size);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool SetFirmwareEnvironmentVariable(string key,string guid,byte[]? bytes,uint size);
    [DllImport("advapi32.dll",SetLastError=true)]
    static extern bool OpenProcessToken(IntPtr process,uint access,out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool LookupPrivilegeValue(string? host,string name,out long luid);
    [StructLayout(LayoutKind.Sequential,Pack=4)]
    struct Privilege { public uint count; public long luid; public uint flags; }
    [DllImport("advapi32.dll",SetLastError=true)]
    static extern bool AdjustTokenPrivileges(SafeAccessTokenHandle token,bool disable,ref Privilege privilege,uint size,IntPtr old,IntPtr required);
    [DllImport("kernel32.dll")]
    public static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out int pid);
    [DllImport("kernel32.dll")]
    public static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out int pid);
    [DllImport("kernel32.dll")]
    public static extern int WTSGetActiveConsoleSessionId();
    [DllImport("user32.dll",SetLastError=true)]
    public static extern bool ExitWindowsEx(uint flags,uint reason);
    public static void Enable(string name)
    {
        if (!OpenProcessToken(new IntPtr(-1),0x28,out var token)) throw new Win32Exception();
        using (token) {
            Privilege p = new(){count=1, flags=2};
            if (!LookupPrivilegeValue(null,name,out p.luid) ||
                !AdjustTokenPrivileges(token,false,ref p,0,IntPtr.Zero,IntPtr.Zero) ||
                Marshal.GetLastWin32Error()!=0) throw new Win32Exception();
        }
    }
    public static byte[]? Read(string key,string guid=Guid)
    {
        var buffer = new byte[65536];
        var n = GetFirmwareEnvironmentVariable(key,guid,buffer,(uint)buffer.Length);
        if(n>0) return buffer[..(int)n];
        int error=Marshal.GetLastWin32Error();
        if(error==203) return null; // ERROR_ENVVAR_NOT_FOUND
        throw new Win32Exception(error);
    }
    public static void WriteBluetooth(string name,string guid,byte[]? value)
    {
        if(name is not ("BootSwitchWin4" or "BootSwitchAck4") ||
           guid!="{7C436110-AB2A-4BBB-A880-FE41995C9F82}" ||
           (value!=null && value.Length!=(name=="BootSwitchWin4"?65:32))) throw new InvalidDataException();
        if(!SetFirmwareEnvironmentVariable(name,guid,value,(uint)(value?.Length??0))) throw new Win32Exception();
    }
    public static void Write(byte[]? id)
    {
        if(!SetFirmwareEnvironmentVariable("BootNext",Guid,id,(uint)(id?.Length??0))) throw new Win32Exception();
    }
}

sealed class BootService : ServiceBase
{
    readonly CancellationTokenSource stop = new();
    readonly Session session = new(key=>Native.Read(key),Native.Write,Program.Selected);
    public BootService() { ServiceName=Program.Name; }
    protected override void OnStart(string[] args) { _ = Task.Run(Serve); _ = Task.Run(()=>BluetoothSync.Sync(false,startup:true)); }
    protected override void OnStop() { stop.Cancel(); }
    async Task Serve()
    {
        PipeSecurity acl = new();
        acl.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null), PipeAccessRights.FullControl,AccessControlType.Allow));
        acl.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.InteractiveSid,null), PipeAccessRights.ReadWrite,AccessControlType.Allow));
        while(!stop.IsCancellationRequested) {
            try {
                using var pipe = NamedPipeServerStreamAcl.Create(Program.Name,PipeDirection.InOut,1,
                    PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.FirstPipeInstance,512,4096,acl);
                await pipe.WaitForConnectionAsync(stop.Token);
                if(!Native.GetNamedPipeClientProcessId(pipe.SafePipeHandle,out int pid)) continue;
                using var client=Process.GetProcessById(pid);
                if(client.SessionId!=Native.WTSGetActiveConsoleSessionId() ||
                    !Program.Installed(client.MainModule?.FileName)) continue;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                deadline.CancelAfter(5000);
                var b=new byte[1];
                await pipe.ReadExactlyAsync(b,deadline.Token);
                if(b[0]>=Program.Verbs.Length || client.HasExited) continue;
                string reply;
                try {
                    var verb=Program.Verbs[b[0]];
                    if(!verb.StartsWith("bt")) Native.Enable("SeSystemEnvironmentPrivilege");
                    reply=verb switch {
                        "btStatus"=>BluetoothSync.Sync(false),
                        "btRetry"=>BluetoothSync.Sync(true),
                        _=>session.Handle(verb)
                    };
                } catch(Exception e) { reply="!"+e.Message; }
                using var writer=new StreamWriter(pipe);
                await writer.WriteLineAsync(reply.ReplaceLineEndings(" "));
            } catch(Exception) when(!stop.IsCancellationRequested) { await Task.Delay(250); }
        }
    }
}
