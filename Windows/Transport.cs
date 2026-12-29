using Microsoft.Win32;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;

static class Transport
{
    const string Win="BootSwitchWin4",Mac="BootSwitchMac4",Ack="BootSwitchAck4";
    const string Apple="{7C436110-AB2A-4BBB-A880-FE41995C9F82}";
    static byte[]? Firmware(string name) {
        Native.Enable("SeSystemEnvironmentPrivilege");
        return Native.Read(name,Apple);
    }
    static void Publish(string name,byte[]? data) {
        if((Firmware(name)??[]).SequenceEqual(data??[])) return;
        Native.WriteBluetooth(name,Apple,data);
        if(!(Firmware(name)??[]).SequenceEqual(data??[])) throw new IOException();
    }

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool GetVolumeNameForVolumeMountPoint(string path,StringBuilder volume,uint length);
    static void Mount(string letter,string option)
    {
        var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"mountvol.exe")) {
            UseShellExecute=false,CreateNoWindow=true,ArgumentList={letter,option}
        };
        using var process=Process.Start(info)!;
        process.WaitForExit();
        if(process.ExitCode!=0) throw new IOException("无法访问 Windows EFI 分区。");
    }
    // Keep the temporary mount until I/O completes. Some ESPs do not have
    // a usable persistent volume name even after mountvol /S succeeds.
    static T WithEsp<T>(RegistryKey config,Func<string,T> action)
    {
        string? path=config.GetValue("EspVolume") as string;
        if(path!=null && System.Text.RegularExpressions.Regex.IsMatch(path,@"^\\\\\?\\Volume\{[0-9a-fA-F-]{36}\}\\$") &&
           Directory.Exists(path+@"EFI\Microsoft\Boot"))
            return action(path+@"EFI\BootSwitch");

        var drives=Environment.GetLogicalDrives();
        var letter=Enumerable.Range('D',23).Reverse().Select(c=>((char)c)+@":\")
            .First(d=>!drives.Contains(d,StringComparer.OrdinalIgnoreCase));
        Mount(letter,"/S");
        try {
            if(!Directory.Exists(letter+@"EFI\Microsoft\Boot") ||
               !new DriveInfo(letter).DriveFormat.Equals("FAT32",StringComparison.OrdinalIgnoreCase))
                throw new IOException("Windows ESP 不可用。");
            var guid=new StringBuilder(128);
            if(GetVolumeNameForVolumeMountPoint(letter,guid,128) && Directory.Exists(guid.ToString()+@"EFI\Microsoft\Boot"))
                config.SetValue("EspVolume",guid.ToString());
            return action(letter+@"EFI\BootSwitch");
        } finally { Mount(letter,"/D"); }
    }
    static byte[]? Read(string file,int max)
    {
        if(!File.Exists(file)) return null;
        using var input=File.OpenRead(file);
        if(input.Length>max) throw new InvalidDataException();
        byte[] value=new byte[input.Length];
        input.ReadExactly(value);
        return value;
    }
    static void PublishBackup(string dir,byte[] key)
    {
        Directory.CreateDirectory(dir);
        string marker=Path.Combine(dir,"windows.pub");
        if(Read(marker,65)?.SequenceEqual(key)==true) return;
        var temp=Path.Combine(dir,Guid.NewGuid().ToString("N")+".tmp");
        try {
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                stream.Write(key);
                stream.Flush(true);
            }
            File.Move(temp,marker,true);
            if(Read(marker,65)?.SequenceEqual(key)!=true) throw new IOException();
        } finally { File.Delete(temp); }
    }
    public static Delivery? Receive(RegistryKey config,ECDiffieHellman local,long last,bool retry,out string channel)
    {
        var pub=Delivery.Public(local);
        bool nv=false,esp=config.GetValue("Backup") is 1;
        try { Publish(Win,pub); nv=true; } catch { }
        if(!esp || retry || !nv) {
            try { WithEsp(config,dir=>{ PublishBackup(dir,pub); return true; }); config.SetValue("Backup",1); esp=true; }
            catch { esp=false; config.DeleteValue("Backup",false); }
        }
        if(!nv && !esp) throw new IOException("无法发布公钥。");
        channel=nv ? (esp?"NVRAM，ESP 备用":"NVRAM，ESP 不可用") : "ESP";
        return Delivery.Receive(local,config.GetValue("Peer") as byte[],last,
            ()=>nv ? Firmware(Mac) : null,()=>{
                if(!esp) return null;
                return WithEsp(config,dir=>{
                    if(Read(Path.Combine(dir,"windows.pub"),65)?.SequenceEqual(pub)!=true) return null;
                    return Read(Path.Combine(dir,"pairing.bin"),1089);
                });
            });
    }
    public static void Confirm(Delivery delivery) {
        try { Publish(Ack,delivery.Receipt); } catch { /* sender will use ESP */ }
    }
    public static void Clear(RegistryKey config)
    {
        foreach(var name in new[]{Win,Ack}) try { Publish(name,null); } catch {}
        if(config.GetValue("Backup") is not 1) return;
        try {
            WithEsp(config,dir=>{
                File.Delete(Path.Combine(dir,"windows.pub"));
                File.Delete(Path.Combine(dir,"pairing.bin"));
                return true;
            });
        } catch { /* public key and encrypted data only */ }
    }
}
