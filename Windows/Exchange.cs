using System.Security.Cryptography;

record Delivery(BluetoothPacket Packet,byte[] Sender,byte[] Receipt,string Route)
{
    public static byte[] Public(ECDiffieHellman local)
    {
        var q=local.ExportParameters(false).Q;
        return [4,..q.X!,..q.Y!];
    }
    public static Delivery Open(byte[] envelope,ECDiffieHellman local,byte[]? pinned,string route)
    {
        if(envelope.Length is <130 or >1089 || envelope[0]!=4) throw new InvalidDataException();
        var peer=envelope[..65];
        if(pinned!=null && !pinned.SequenceEqual(peer)) throw new PeerChanged();
        using var remote=ECDiffieHellman.Create(new ECParameters {
            Curve=ECCurve.NamedCurves.nistP256,
            Q=new ECPoint { X=peer[1..33], Y=peer[33..65] }
        });
        byte[] shared=local.DeriveRawSecretAgreement(remote.PublicKey);
        byte[] key=HKDF.DeriveKey(HashAlgorithmName.SHA256,shared,32,"BootSwitch/4"u8.ToArray(),[..Public(local),..peer]);
        try {
            var packet=BluetoothPacket.Open(envelope[65..],key);
            if(packet.Version<=0) throw new InvalidDataException();
            return new(packet,peer,SHA256.HashData(envelope),route);
        } finally {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(shared);
        }
    }

    // A successful firmware read may still contain the previous boot's packet.
    public static Delivery? Receive(ECDiffieHellman local,byte[]? pinned,long last,
                                    Func<byte[]?> nv,Func<byte[]?> esp)
    {
        Exception? error=null;
        Delivery? TryOpen(Func<byte[]?> read,string route) {
            try {
                if(read() is not byte[] bytes) return null;
                var d=Open(bytes,local,pinned,route);
                if(d.Packet.Version<last) throw new InvalidDataException();
                return d;
            } catch(Exception ex) { error??=ex; return null; }
        }
        var primary=TryOpen(nv,"NVRAM");
        if(primary!=null && primary.Packet.Version>last) return primary;
        var backup=TryOpen(esp,"ESP");
        if(backup!=null && (primary==null || backup.Packet.Version>primary.Packet.Version)) return backup;
        if(primary==null && error!=null) throw error;
        return primary;
    }
}
sealed class PeerChanged : Exception {}
