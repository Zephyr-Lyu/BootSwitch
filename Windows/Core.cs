using System.Security.Cryptography;
using System.Buffers.Binary;
using System.Text;

record BootEntry(ushort Number,string Label,string Digest)
{
    public string Name=>$"Boot{Number:X4}";
    public byte[] Id=>BitConverter.GetBytes(Number);
    public override string ToString()=>$"{Name} · {Label} · {Digest[..12]}";
    public static BootEntry? Parse(ushort number,byte[]? data)
    {
        if(data==null || data.Length<12 || (data[0]&1)==0 || (data[1]&31)!=0) return null;
        int size=BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4)),i=6;
        while(i+1<data.Length && (data[i]!=0 || data[i+1]!=0)) i+=2;
        if(size<=4 || i+2+size>data.Length) return null;
        var label=new string(Encoding.Unicode.GetString(data,6,i-6).Where(c=>!char.IsControl(c)).Take(100).ToArray());
        i+=2;
        int end=i+size;
        for(int pos=i;pos<end;) {
            if(pos+4>end) return null;
            int length=BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos+2));
            if(length<4 || pos+length>end) return null;
            if(data[pos]==127 && data[pos+1]==255 && (length!=4 || pos+length!=end)) return null;
            pos+=length;
        }
        if(!data.AsSpan(end-4,4).SequenceEqual(new byte[]{127,255,4,0})) return null;
        return new(number,label,Convert.ToHexStringLower(SHA256.HashData(data.AsSpan(i,size))));
    }

    public static (byte[] Order,List<BootEntry> Entries) List(Func<string,byte[]?> read)
    {
        var order=read("BootOrder");
        if(order==null || order.Length is 0 or >256 || order.Length%2!=0)
            throw new IOException("无法读取有效的 UEFI BootOrder。");
        var entries=new List<BootEntry>();
        var seen=new HashSet<ushort>();
        for(int i=0;i<order.Length;i+=2) {
            ushort n=BinaryPrimitives.ReadUInt16LittleEndian(order.AsSpan(i));
            if(!seen.Add(n)) throw new IOException("BootOrder 编号重复。");
            if(Parse(n,read($"Boot{n:X4}")) is BootEntry item) entries.Add(item);
        }
        return (order,entries);
    }
}

sealed class Session(Func<string,byte[]?> read,Action<byte[]?> write,Func<string> selected)
{
    byte[]? pending;
    public string Handle(string action)
    {
        if(action is "inspect" or "prepare")
        {
            var digest=selected();
            if(read("BootNext")!=null) throw new IOException("已有一次性启动任务，未覆盖。");
            var (order,entries)=BootEntry.List(read);
            var matches=entries.Where(e=>e.Digest==digest).ToArray();
            if(matches.Length!=1) throw new IOException("目标路径缺失或重复，请重新选择启动项。");
            var target=matches[0];
            var id=target.Id;
            bool first=id.SequenceEqual(order[..2]);
            if(action=="inspect") return $"{target} · "+(first?"已是默认目标":"仅下次启动此项");
            pending=null;
            if(first) return "default";
            if(selected()!=digest || read("BootOrder")?.SequenceEqual(order)!=true ||
               BootEntry.Parse(target.Number,read(target.Name))?.Digest!=digest)
                throw new IOException("启动项已变化。");
            if (read("BootNext")!=null) throw new IOException("启动任务已变化。");
            try {
                write(id);
                if (read("BootNext")?.SequenceEqual(id)!=true) throw new IOException("读回值不匹配。");
            } catch(Exception e) { throw new IOException("未重启，BootNext 可能已改变，请检查。"+e.Message); }
            pending = id;
            return "armed";
        }
        if (pending==null || read("BootNext")?.SequenceEqual(pending)!=true) {
            pending=null;
            return "none";
        }
        switch (action) {
            case "pending": return "armed";
            case "undo":
                write(null);
                if (read("BootNext")!=null) throw new IOException("未能确认撤销。");
                break;
            case "keep": break;
            default: throw new IOException("未知请求。");
        }
        pending = null;
        return "ok";
    }
}
