using System.Security.Cryptography;
using Microsoft.Win32;
using System.Security.AccessControl;
using System.Security.Principal;

static class BluetoothSync
{
    const string Config=@"SOFTWARE\DualBootSwitch\Bluetooth";
    const string Keys=@"SYSTEM\CurrentControlSet\Services\BTHPORT\Parameters\Keys";
    static readonly object Gate=new();
    static string? result;

    static PairingResult ApplyBle(RegistryKey keys,LowEnergy device,bool allow,BluetoothPacket packet,bool migrate)
    {
        using var key=keys.OpenSubKey(device.Address,true);
        if(key==null) return allow && migrate ? BleMigration.Move(keys,packet,device,ApplyFields) : PairingResult.Skipped;
        if(migrate && device.Irk.Any(b=>b!=0) &&
           BleMigration.Known(keys).Any(p=>p.Address!=device.Address && p.Irk.SequenceEqual(device.Irk)))
            return PairingResult.Skipped;
        return ApplyFields(key,device,allow);
    }

    static PairingResult ApplyFields(RegistryKey key,LowEnergy device,bool allow)
    {
        return device.Apply(name=>key.GetValue(name), (name,value)=>{
            if(value==null) key.DeleteValue(name,false);
            else key.SetValue(name,value,value switch {
                int=>RegistryValueKind.DWord,
                long=>RegistryValueKind.QWord,
                byte[]=>RegistryValueKind.Binary,
                _=>throw new InvalidDataException()
            });
        },allow);
    }

    static ECDiffieHellman Identity(RegistryKey config)
    {
        var local=ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        try {
            if(config.GetValue("Private4") is byte[] blob) {
                var raw=ProtectedData.Unprotect(blob,null,DataProtectionScope.CurrentUser);
                try { local.ImportPkcs8PrivateKey(raw,out _); }
                finally { CryptographicOperations.ZeroMemory(raw); }
            } else {
                if(config.GetValue("Peer")!=null) throw new CryptographicException();
                var raw=local.ExportPkcs8PrivateKey();
                try { config.SetValue("Private4",ProtectedData.Protect(raw,null,DataProtectionScope.CurrentUser)); }
                finally { CryptographicOperations.ZeroMemory(raw); }
            }
            return local;
        } catch { local.Dispose(); throw; }
    }
    public static string Sync(bool retry,bool startup=false)
    {
        lock(Gate) {
            try {
                using var config=Registry.LocalMachine.OpenSubKey(Config,true);
                if(config?.GetValue("Enabled4") is not 1) return result="未启用蓝牙同步。";
                if(!startup && !retry && result!=null) return result;
                using var local=Identity(config);
                long last=(long)(config.GetValue("Version")??0L);
                var delivery=Transport.Receive(config,local,last,retry,out string channel);
                if(delivery==null) return result="已发布公钥（"+channel+"）。请在 macOS 启用同步。";
                var packet=delivery.Packet;
                if(config.GetValue("Controller") is string controller && controller!=packet.Controller)
                    return result="控制器已变化。请核对后在两端清除绑定再重新启用。";
                using var keys=Registry.LocalMachine.OpenSubKey(Keys+@"\"+packet.Controller,true);
                if(keys==null) return result="找不到对应蓝牙控制器的配对记录。";
                if(config.GetValue("Peer")==null) {
                    config.SetValue("Peer",delivery.Sender);
                    config.SetValue("Controller",packet.Controller);
                }
                string report=packet.Apply(last,
                    name=>keys.GetValue(name) as byte[],
                    (name,key)=>keys.SetValue(name,key,RegistryValueKind.Binary),
                    version=>config.SetValue("Version",version,RegistryValueKind.QWord),retry,
                    (device,allow)=>ApplyBle(keys,device,allow,packet,config.GetValue("Migrate") is 1));
                Transport.Confirm(delivery);
                return result=delivery.Route+" · "+report;
            } catch(PeerChanged) { return result="macOS 公钥已变化。请确认系统身份，再在两端重置绑定。"; }
              catch(CryptographicException) { return result="密钥或同步包校验失败，请确认两端绑定。"; }
              catch(MigrationRecoveryException) { return result="改址回滚未完成，请停用同步并在 Windows 检查设备配对。"; }
              catch(InvalidDataException) { return result="同步包已过期或无效。"; }
              catch(Exception) { return result="公钥发布、读取同步包或更新蓝牙注册表失败，请重试。"; }
        }
    }

    public static bool Configure()
    {
        using var form=new Form { Text="蓝牙配对同步",ClientSize=new(510,188),StartPosition=FormStartPosition.CenterScreen,
            FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false };
        var save=new Button { Text="启用同步",Left=260,Top=142,Width=100,DialogResult=DialogResult.OK };
        var remove=new Button { Text="停用并清除",Left=370,Top=142,Width=120,DialogResult=DialogResult.No };
        using var previous=Registry.LocalMachine.OpenSubKey(Config);
        var move=new CheckBox { Left=15,Top=94,AutoSize=true,Checked=previous?.GetValue("Migrate") is 1,
            Text="自动迁移唯一匹配 IRK 的改址 BLE 设备（实验性，会重命名注册表项）" };
        form.Controls.AddRange([new Label { Left=15,Top=14,Width=475,Height=73,
            Text="Windows 将自动生成密钥并发布公钥，首次自动信任发送配对记录的 macOS。优先使用 NVRAM，在系统 EFI 分区备份公钥。启用后请在 macOS 点击立即同步。"
        },move,save,remove]);
        form.AcceptButton=save;
        var choice=form.ShowDialog();
        if(choice==DialogResult.No) { Clear(); return true; }
        if(choice!=DialogResult.OK) return false;
        Enable(move.Checked);
        return true;
    }
    public static void Enable(bool migrate)
    {
        var acl=new RegistrySecurity();
        acl.SetAccessRuleProtection(true,false);
        foreach(var sid in new[]{WellKnownSidType.LocalSystemSid,WellKnownSidType.BuiltinAdministratorsSid})
            acl.AddAccessRule(new(new SecurityIdentifier(sid,null),RegistryRights.FullControl,
                InheritanceFlags.None,PropagationFlags.None,AccessControlType.Allow));
        Registry.LocalMachine.CreateSubKey(Config,RegistryKeyPermissionCheck.ReadWriteSubTree,RegistryOptions.None,acl).Dispose();
        using var config=Registry.LocalMachine.OpenSubKey(Config,RegistryKeyPermissionCheck.ReadWriteSubTree,
            RegistryRights.ReadKey|RegistryRights.WriteKey|RegistryRights.ChangePermissions) ?? throw new IOException("无法保存设置。");
        config.SetAccessControl(acl);
        if(config.GetValue("Enabled4") is not 1) {
            foreach(var name in new[]{"Secret","Controller","Version","Peer","Private4","Backup"}) config.DeleteValue(name,false);
        }
        config.SetValue("Migrate",migrate ? 1 : 0,RegistryValueKind.DWord);
        config.SetValue("Enabled4",1,RegistryValueKind.DWord);
    }
    public static void Clear() {
        using(var config=Registry.LocalMachine.OpenSubKey(Config,true)) {
            if(config!=null) {
                config.SetValue("Enabled4",0,RegistryValueKind.DWord);
                Transport.Clear(config);
            }
        }
        Registry.LocalMachine.DeleteSubKeyTree(Config,false);
    }
}
