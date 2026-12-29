using System.Buffers.Binary;
using System.Security.Cryptography;

enum PairingResult { Skipped, Same, Updated, Conflict, Moved }

record LowEnergy(string Address,int Type,byte[] Ltk,int Length,int Ediv,long ERand,byte[] Irk)
{
    static bool Equal(object? a,object b)=>a is byte[] x && b is byte[] y ? x.SequenceEqual(y) : Equals(a,b);

    public PairingResult Apply(Func<string,object?> read,Action<string,object?> write,bool allow)
    {
        if(read("Address") is not long address || address!=Convert.ToInt64(Address,16) ||
           read("AddressType") is not int type || type!=Type ||
           read("LTK") is not byte[] { Length:16 }) return PairingResult.Skipped;

        var values=new Dictionary<string,object> { ["KeyLength"]=Length };
        if(Ediv!=0 || ERand!=0 || read("EDIV")!=null || read("ERand")!=null) {
            values["EDIV"]=Ediv;
            values["ERand"]=ERand;
        }
        if(Irk.Any(x=>x!=0)) values["IRK"]=Irk;
        values["LTK"]=Ltk;
        var changes=new List<(string Name,object? Old,object Value)>();
        foreach(var (name,value) in values) {
            var old=read(name);
            if(old!=null && (old.GetType()!=value.GetType() || old is byte[] { Length:not 16 }))
                return PairingResult.Skipped;
            if(!Equal(old,value)) changes.Add((name,old,value));
        }
        if(changes.Count==0) return PairingResult.Same;
        if(!allow) return PairingResult.Conflict;
        int applied=0;
        try {
            foreach(var change in changes) {
                write(change.Name,change.Value);
                applied++;
                if(!Equal(read(change.Name),change.Value)) throw new IOException();
            }
        } catch {
            // Registry values are separate writes. Restore this device on error.
            bool failed=false;
            while(applied>0) {
                var change=changes[--applied];
                try { write(change.Name,change.Old); } catch { failed=true; }
            }
            if(failed) throw new MigrationRecoveryException();
            throw;
        }
        return PairingResult.Updated;
    }
}

record BluetoothPacket(long Version,string Controller, Dictionary<string,byte[]> Devices,List<LowEnergy> Ble)
{
    public static BluetoothPacket Open(byte[] packet,byte[] secret)
    {
        if(packet.Length is <65 or >1024 || secret.Length!=16) throw new InvalidDataException();
        using var aes=new AesGcm(secret,16);
        var data=new byte[packet.Length-28];
        aes.Decrypt(packet.AsSpan(0,12),packet.AsSpan(12,data.Length),packet.AsSpan(packet.Length-16),
            data,"BootSwitch/3"u8);
        var devices=new Dictionary<string,byte[]>();
        var ble=new List<LowEnergy>();
        var controller=Convert.ToHexStringLower(data.AsSpan(8,6));
        if(controller=="000000000000") throw new InvalidDataException();
        for(int i=14;i<data.Length;) {
            int tag=data[i],size=tag==0 ? 23 : 50;
            if(tag>2 || i+size>data.Length || devices.Count+ble.Count>=24) throw new InvalidDataException();
            var record=data.AsSpan(i,size);
            var address=Convert.ToHexStringLower(record.Slice(1,6));
            var key=record.Slice(7,16).ToArray();
            if(address=="000000000000" || key.All(x=>x==0)) throw new InvalidDataException();
            if(tag==0) {
                if(!devices.TryAdd(address,key)) throw new InvalidDataException();
            } else {
                if(record[23] is <7 or >16 || ble.Any(b=>b.Address==address && b.Type==tag-1))
                    throw new InvalidDataException();
                ble.Add(new(address,tag-1,key,record[23],BinaryPrimitives.ReadUInt16LittleEndian(record[24..]),
                    BinaryPrimitives.ReadInt64LittleEndian(record[26..]),record[34..].ToArray()));
            }
            i+=size;
        }
        return new(BinaryPrimitives.ReadInt64BigEndian(data),controller,devices,ble);
    }

    public string Apply(long last,Func<string,byte[]?> read,Action<string,byte[]> write,Action<long> commit,
                        bool retry=false,Func<LowEnergy,bool,PairingResult>? applyBle=null)
    {
        if(Version<=0 || Version<last) throw new InvalidDataException();
        bool allow=Version!=last || retry;
        int classic=0,ble=0,changed=0,conflicts=0,moved=0;
        foreach(var (address,key) in Devices) {
            var old=read(address);
            if(old?.Length!=16) continue;
            classic++;
            if(old.SequenceEqual(key)) continue;
            if(!allow) { conflicts++; continue; }
            write(address,key);
            if(read(address)?.SequenceEqual(key)!=true) throw new IOException();
            changed++;
        }
        foreach(var device in Ble) {
            var result=applyBle?.Invoke(device,allow) ?? PairingResult.Skipped;
            if(result==PairingResult.Skipped) continue;
            ble++;
            if(result==PairingResult.Moved) moved++;
            if(result is PairingResult.Updated or PairingResult.Moved) changed++;
            if(result==PairingResult.Conflict) conflicts++;
        }
        if(classic+ble==0) return "未找到共同配对，请检查设备地址和类型。改址需启用迁移并唯一匹配 IRK。";
        if(Version!=last) commit(Version);
        var status=$"匹配经典蓝牙 {classic} 条，BLE {ble} 条。更新 {changed} 条（含改址 {moved} 条），跳过 {Devices.Count+Ble.Count-classic-ble} 条。";
        if(conflicts>0) return status+$"另有 {conflicts} 条 Windows 配对已变化。若 macOS 仍能连接，请选择立即重试，否则请先在 macOS 重新配对并同步。";
        return status+"若未连接，请关闭再打开 Windows 蓝牙，必要时完整重启。";
    }
}

// Identity matching is independent of display names and MAC proximity.
record Peer(string Address,int Type,byte[] Irk)
{
    public static string? Find(BluetoothPacket packet,LowEnergy target,IEnumerable<Peer> known)
    {
        if(target.Irk.Length!=16 || target.Irk.All(x=>x==0) ||
           packet.Ble.Count(b=>b.Irk.SequenceEqual(target.Irk))!=1 ||
           packet.Ble.Count(b=>b.Address==target.Address)!=1 ||
           packet.Devices.ContainsKey(target.Address)) return null;
        var matches=known.Where(p=>p.Irk.SequenceEqual(target.Irk)).Take(2).ToArray();
        if(matches.Length!=1 || matches[0].Type!=target.Type) return null;
        var old=matches[0].Address;
        if(packet.Ble.Any(b=>b.Address==old) || packet.Devices.ContainsKey(old)) return null;
        return old;
    }
}

sealed class MigrationSteps
{
    readonly Stack<Action> undo=new();
    public void Change(Action change,Action restore) {
        change();
        undo.Push(restore);
    }
    public void Run(Action<MigrationSteps> action) {
        try { action(this); }
        catch {
            bool failed=false;
            while(undo.TryPop(out var restore)) {
                try { restore(); } catch { failed=true; }
            }
            if(failed) throw new MigrationRecoveryException();
            throw;
        }
    }
}

sealed class MigrationRecoveryException : IOException {}
