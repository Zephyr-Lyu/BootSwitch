using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

static class BleMigration
{
    const string Devices=@"SYSTEM\CurrentControlSet\Services\BTHPORT\Parameters\Devices";
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int RegRenameKey(SafeRegistryHandle parent,string oldName,string newName);

    static void Rename(RegistryKey parent,string from,string to)
    {
        if(RegRenameKey(parent.Handle,from,to)!=0) throw new IOException();
    }

    public static IEnumerable<Peer> Known(RegistryKey keys)
    {
        foreach(string name in keys.GetSubKeyNames()) {
            if(name.Length!=12 || !name.All(Uri.IsHexDigit)) continue;
            using var key=keys.OpenSubKey(name);
            if(key?.GetValue("IRK") is byte[] { Length:16 } irk)
                yield return new(name.ToLowerInvariant(),key.GetValue("AddressType") as int? ?? -1,irk);
        }
    }

    static void ReplaceAddress(MigrationSteps steps,RegistryKey parent,string name,object before,object after)
    {
        void Set(object value) {
            using var key=parent.OpenSubKey(name,true) ?? throw new IOException();
            key.SetValue("Address",value,value is long ? RegistryValueKind.QWord : RegistryValueKind.Binary);
        }
        steps.Change(()=>Set(after),()=>Set(before));
        using var check=parent.OpenSubKey(name);
        if(!System.Collections.StructuralComparisons.StructuralEqualityComparer.Equals(check?.GetValue("Address"),after))
            throw new IOException();
    }

    public static PairingResult Move(RegistryKey keys,BluetoothPacket packet,LowEnergy device,
        Func<RegistryKey,LowEnergy,bool,PairingResult> apply)
    {
        var old=Peer.Find(packet,device,Known(keys));
        var next=device.Address;
        if(old==null || keys.GetValue(old)!=null || keys.GetValue(next)!=null) return PairingResult.Skipped;
        // Devices is global across radios. Never move another radio's metadata.
        using var radios=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\BTHPORT\Parameters\Keys");
        if(radios==null) return PairingResult.Skipped;
        foreach(var radio in radios.GetSubKeyNames()) {
            if(radio.Equals(packet.Controller,StringComparison.OrdinalIgnoreCase)) continue;
            using var other=radios.OpenSubKey(radio);
            if(other==null || other.GetValue(old)!=null || other.GetSubKeyNames().Contains(old,StringComparer.OrdinalIgnoreCase))
                return PairingResult.Skipped;
        }
        using var devices=Registry.LocalMachine.OpenSubKey(Devices,true);
        if(devices==null) return PairingResult.Skipped;
        using var occupied=devices.OpenSubKey(next);
        if(occupied!=null) return PairingResult.Skipped;
        long from=Convert.ToInt64(old,16),to=Convert.ToInt64(next,16);
        object? previous,updated=null;
        using(var source=keys.OpenSubKey(old))
        using(var metadata=devices.OpenSubKey(old)) {
            if(metadata==null || source?.GetValue("Address") is not long addr || addr!=from ||
               source.GetValue("LTK") is not byte[] { Length:16 } ||
               source.GetValue("IRK") is not byte[] irk || !irk.SequenceEqual(device.Irk))
                return PairingResult.Skipped;
            previous=metadata.GetValue("Address");
            if(previous is long n && n==from) updated=to;
            else if(previous is byte[] bytes && bytes.Length is 6 or 8 &&
                    bytes.SequenceEqual(BitConverter.GetBytes(from)[..bytes.Length]))
                updated=BitConverter.GetBytes(to)[..bytes.Length];
            else if(previous!=null) return PairingResult.Skipped;
        }
        new MigrationSteps().Run(steps=>{
            steps.Change(()=>Rename(keys,old,next),()=>Rename(keys,next,old));
            steps.Change(()=>Rename(devices,old,next),()=>Rename(devices,next,old));
            ReplaceAddress(steps,keys,next,from,to);
            if(previous!=null) ReplaceAddress(steps,devices,next,previous,updated!);
            using var changed=keys.OpenSubKey(next,true) ?? throw new IOException();
            if(changed.GetValue("IRK") is not byte[] irk || !irk.SequenceEqual(device.Irk) ||
               apply(changed,device,true) is not (PairingResult.Same or PairingResult.Updated))
                throw new IOException();
        });
        return PairingResult.Moved;
    }
}
