using Microsoft.Win32;
using System.Security.AccessControl;
using System.Security.Principal;

static class BluetoothSync
{
    const string Config=@"SOFTWARE\DualBootSwitch\Bluetooth";
    const string Keys=@"SYSTEM\CurrentControlSet\Services\BTHPORT\Parameters\Keys";
    static readonly object Gate=new();
    static string? result;

    static BluetoothPacket Receive(byte[] secret)
    {
        Native.Enable("SeSystemEnvironmentPrivilege");
        var bytes=Native.Read("BootSwitchBT","{7C436110-AB2A-4BBB-A880-FE41995C9F82}");
        if(bytes==null) throw new FileNotFoundException();
        return BluetoothPacket.Open(bytes,secret);
    }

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

    public static string Sync(bool retry,bool startup=false)
    {
        lock(Gate) {
            try {
                using var config=Registry.LocalMachine.OpenSubKey(Config,true);
                if(config?.GetValue("Secret") is not byte[] secret) return "未启用蓝牙同步。";
                if(!startup && !retry && result!=null) return result;
                var packet=Receive(secret);
                if(config.GetValue("Controller") as string!=packet.Controller)
                    return result="同步包的控制器已变化，请重新配置同步码。";
                using var keys=Registry.LocalMachine.OpenSubKey(Keys+@"\"+packet.Controller,true);
                if(keys==null) return result="找不到对应蓝牙控制器的配对记录。";
                return result=packet.Apply((long)(config.GetValue("Version")??0L),
                    name=>keys.GetValue(name) as byte[],
                    (name,key)=>keys.SetValue(name,key,RegistryValueKind.Binary),
                    version=>config.SetValue("Version",version,RegistryValueKind.QWord),retry,
                    (device,allow)=>ApplyBle(keys,device,allow,packet,config.GetValue("Migrate") is 1));
            } catch(FileNotFoundException) { return result="未找到同步包，请在 macOS 立即同步。"; }
              catch(System.Security.Cryptography.CryptographicException) { return result="同步码不匹配或数据已损坏。"; }
              catch(MigrationRecoveryException) { return result="改址回滚未完成，请停用同步并在 Windows 检查设备配对。"; }
              catch(InvalidDataException) { return result="同步包已过期或无效。"; }
              catch(Exception) { return result="读取固件或更新蓝牙注册表失败，请重试。"; }
        }
    }

    public static bool Configure()
    {
        using var form=new Form { Text="蓝牙配对同步",ClientSize=new(470,168),StartPosition=FormStartPosition.CenterScreen,
            FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false };
        var entry=new TextBox { Left=15,Top=40,Width=400,UseSystemPasswordChar=true };
        var save=new Button { Text="启用同步",Left=215,Top=124,Width=95,DialogResult=DialogResult.OK };
        var remove=new Button { Text="停用并清除",Left=320,Top=124,Width=95,DialogResult=DialogResult.No };
        form.Controls.AddRange([new Label { Left=15,Top=12,AutoSize=true,Text="输入 macOS 显示的 32 位同步码，仅更新已有经典蓝牙和 BLE 设备。" },entry,save,remove]);
        using var previous=Registry.LocalMachine.OpenSubKey(Config);
        var move=new CheckBox { Left=15,Top=77,AutoSize=true,Checked=previous?.GetValue("Migrate") is 1,
            Text="自动迁移唯一匹配 IRK 的改址 BLE 设备（实验性，会重命名注册表项）" };
        form.Controls.Add(move);
        form.AcceptButton=save;
        var choice=form.ShowDialog();
        if(choice==DialogResult.No) { Clear(); return true; }
        if(choice!=DialogResult.OK) return false;
        byte[] secret;
        BluetoothPacket packet;
        try {
            secret=Convert.FromHexString(entry.Text.Trim());
            packet=Receive(secret);
        } catch(Exception) { throw new IOException("无法校验同步码，请检查输入并确认 macOS 已成功发送同步包。"); }
        var acl=new RegistrySecurity();
        acl.SetAccessRuleProtection(true,false);
        foreach(var sid in new[]{WellKnownSidType.LocalSystemSid,WellKnownSidType.BuiltinAdministratorsSid})
            acl.AddAccessRule(new(new SecurityIdentifier(sid,null),RegistryRights.FullControl,
                InheritanceFlags.None,PropagationFlags.None,AccessControlType.Allow));
        Registry.LocalMachine.CreateSubKey(Config,RegistryKeyPermissionCheck.ReadWriteSubTree,RegistryOptions.None,acl).Dispose();
        using var config=Registry.LocalMachine.OpenSubKey(Config,RegistryKeyPermissionCheck.ReadWriteSubTree,
            RegistryRights.ReadKey|RegistryRights.WriteKey|RegistryRights.ChangePermissions) ?? throw new IOException("无法保存设置。");
        config.SetAccessControl(acl);
        if(config.GetValue("Controller") as string!=packet.Controller || config.GetValue("Secret") is not byte[] old || !old.SequenceEqual(secret))
            config.DeleteValue("Version",false);
        config.SetValue("Controller",packet.Controller);
        config.SetValue("Migrate",move.Checked ? 1 : 0,RegistryValueKind.DWord);
        config.SetValue("Secret",secret,RegistryValueKind.Binary);
        return true;
    }
    public static void Clear()=>Registry.LocalMachine.DeleteSubKeyTree(Config,false);
}
