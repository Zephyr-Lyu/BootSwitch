using System.Security.Cryptography;
if(args is ["--exchange"]) {
    using var fresh=ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
    File.WriteAllBytes("build/test-windows.pub",Delivery.Public(fresh));
    File.WriteAllBytes("build/test-windows.private",fresh.ExportPkcs8PrivateKey());
    return;
}
var mac=File.ReadAllBytes("build/mock-mac.bin");
var win=File.ReadAllBytes("build/mock-win.bin");
Dictionary<string,byte[]?> env=new(){
    ["BootOrder"]=[0,0,0x34,0x12], ["Boot0000"]=win, ["Boot1234"]=mac
};
int writes=0;
var digest=BootEntry.Parse(0,mac)!.Digest;
Session Make(Func<string,byte[]?> read,Action<byte[]?> write)=>new(read,write,()=>digest);
var s=Make(k=>env.GetValueOrDefault(k),id=>{writes++;env["BootNext"]=id;});
void Check(bool ok) { if(!ok) throw new Exception("check failed"); }
void Blocked(Session test) {
    try { test.Handle("prepare"); } catch (Exception e) when(e is IOException or InvalidDataException) { return; }
    throw new Exception("expected failure");
}
env["BootOrder"]=[0,0,1,0,2,0];
env["Boot0001"]=(byte[])win.Clone();
env["Boot0001"]![15]^=1;
env["Boot0002"]=mac;
Check(s.Handle("inspect").Contains("Boot0002"));
env["Boot0001"]=mac;
Blocked(s);
env["BootOrder"]=[0,0,0x34,0x12];
Blocked(new Session(k=>env.GetValueOrDefault(k),_=>throw new Exception(),()=>throw new IOException()));
Check(s.Handle("prepare")=="armed" && env["BootNext"] is [0x34,0x12]);
Blocked(s);
Check(s.Handle("undo")=="ok" && env["BootNext"]==null && writes==2);
Check(s.Handle("prepare")=="armed" && s.Handle("keep")=="ok");
Check(s.Handle("undo")=="none" && env["BootNext"] is [0x34,0x12]);
env["BootNext"]=null;
Check(s.Handle("prepare")=="armed");
env["BootNext"]=[0,0];
Check(s.Handle("undo")=="none" && env["BootNext"] is [0,0]);
env["BootNext"]=null;
env["BootOrder"]=[0x34,0x12,0,0];
Check(s.Handle("prepare")=="default" && writes==4);
env["BootOrder"]=[0,0,0x34,0x12];
Blocked(Make(k=>env.GetValueOrDefault(k),_=>{}));
Blocked(Make(k=>throw new IOException(),_=>throw new Exception()));
env["Boot1234"]=win;
Blocked(s);
env["Boot1234"]=null;
Blocked(s);
for(int i=0;i<mac.Length;i++) {
    env["Boot1234"]=mac[..i];
    Blocked(s);
}
mac[80]^=1;
env["Boot1234"]=mac;
Blocked(s);
Check(writes==4);
var bytes=File.ReadAllBytes("build/mock-bt.bin");
var secret=Enumerable.Range(1,32).Select(i=>(byte)i).ToArray();
var packet=BluetoothPacket.Open(bytes,secret);
Check(packet.Version==1234567 && packet.Devices.Count==2);
void Reject(Action action) {
    try { action(); }
    catch(Exception e) when(e is IOException or InvalidDataException or System.Security.Cryptography.CryptographicException) { return; }
    throw new Exception("expected rejection");
}
Reject(()=>BluetoothPacket.Open(bytes,new byte[32]));
for(int i=0;i<bytes.Length;i++) {
    Reject(()=>BluetoothPacket.Open(bytes[..i],secret));
    bytes[i]^=1;
    Reject(()=>BluetoothPacket.Open(bytes,secret));
    bytes[i]^=1;
}
long version=0;
var db=new Dictionary<string,byte[]> { ["0123456789ab"]=new byte[16] };
int changes=0;
string Import(long last)=>packet.Apply(last,k=>db.GetValueOrDefault(k),(k,v)=>{ db[k]=v; changes++; },v=>version=v);
Reject(()=>packet.Apply(0,_=>new byte[16],(_,_)=>{},v=>version=v));
Check(version==0);
Import(0);
Check(version==1234567 && db.Count==1 && changes==1 && Convert.ToHexString(db["0123456789ab"])=="000102030405060708090A0B0C0D0E0F");
Import(0);
Import(version);
Reject(()=>Import(version+1));
Check(changes==1);
Console.WriteLine("C# 模拟测试通过");
db["0123456789ab"]=new byte[16];
Import(version);
Check(changes==1);
packet.Apply(version,k=>db.GetValueOrDefault(k),(k,v)=>{db[k]=v;changes++;},_=>throw new Exception(),true);
Check(changes==2);
Console.WriteLine("Bluetooth 同步测试通过");
Check(packet.Ble.Count==2);
var sc=packet.Ble[0];
var legacy=packet.Ble[1];
Check(sc.Type==0 && sc.Address=="0123456789ab" && sc.ERand==0 && sc.Ediv==0);
Check(legacy.Type==1 && legacy.Address=="c0123456789a" && legacy.Ediv==0x80b4);
Check(legacy.ERand==unchecked((long)0xff07060504030201UL));
Check(legacy.Irk.SequenceEqual(secret.Take(16).Reverse()) && legacy.Ltk.SequenceEqual(db[sc.Address]));
var fields=new Dictionary<string,object> {
    ["Address"]=0xc0123456789aL, ["AddressType"]=1, ["LTK"]=new byte[16], ["KeyLength"]=16
};
int updates=0;
void SetField(string name,object? value) {
    if(value==null) fields.Remove(name);
    else fields[name]=value;
    updates++;
}
object? GetField(string name)=>fields.GetValueOrDefault(name);
Check(sc.Apply(GetField,SetField,true)==PairingResult.Skipped);
fields["AddressType"]=0;
Check(legacy.Apply(GetField,SetField,true)==PairingResult.Skipped);
fields["AddressType"]=1;
Check(legacy.Apply(GetField,SetField,false)==PairingResult.Conflict && updates==0);
Reject(()=>legacy.Apply(GetField,(name,value)=>{
    if(name=="LTK") throw new IOException();
    SetField(name,value);
},true));
Check(fields.Count==4 && ((byte[])fields["LTK"]).All(x=>x==0));
var report=packet.Apply(0,k=>db.GetValueOrDefault(k),(k,v)=>throw new Exception(),_=>{},false,
    (device,allow)=>device.Apply(GetField,SetField,allow));
Check(report.Contains("BLE 1") && report.Contains("更新 1"));
Check((int)fields["EDIV"]==0x80b4 && (long)fields["ERand"]==legacy.ERand && ((byte[])fields["IRK"]).SequenceEqual(legacy.Irk));
Check(legacy.Apply(GetField,SetField,true)==PairingResult.Same);
fields["Address"]=0x0123456789abL;
fields["AddressType"]=0;
Check(sc.Apply(GetField,SetField,true)==PairingResult.Updated);
Check((int)fields["EDIV"]==0 && (long)fields["ERand"]==0);
fields.Remove("LTK");
Check(sc.Apply(GetField,SetField,true)==PairingResult.Skipped);
Console.WriteLine("BLE 跨端字段、重复同步、地址校验、失败回滚测试通过");
Check(packet.Controller=="020000000001");
var oldPeer=new Peer("c00000000001",1,legacy.Irk);
Check(Peer.Find(packet,legacy,[oldPeer])==oldPeer.Address);
Check(Peer.Find(packet,legacy,[oldPeer,oldPeer with { Address="c00000000002" }])==null);
Check(Peer.Find(packet,legacy,[oldPeer with { Type=0 }])==null);
Check(Peer.Find(packet,legacy,[oldPeer with { Irk=new byte[16] }])==null);
Check(Peer.Find(packet,legacy,[oldPeer with { Address=sc.Address }])==null);
Check(Peer.Find(packet,sc,[oldPeer with { Type=0,Irk=sc.Irk }])==null);
Check(Peer.Find(packet with { Ble=[legacy,legacy with { Address="c00000000002" }] },legacy,[oldPeer])==null);
var order=new List<int>();
Reject(()=>new MigrationSteps().Run(steps=>{
    steps.Change(()=>order.Add(1),()=>order.Add(4));
    steps.Change(()=>order.Add(2),()=>order.Add(3));
    throw new IOException();
}));
Check(order.SequenceEqual(new[]{1,2,3,4}));
Console.WriteLine("Controller binding, identity match and rollback OK");

using var receiver=ECDiffieHellman.Create();
receiver.ImportPkcs8PrivateKey(File.ReadAllBytes("build/test-windows.private"),out _);
File.Delete("build/test-windows.private");
var one=File.ReadAllBytes("build/test-delivery-71.bin");
var two=File.ReadAllBytes("build/mock-esp/pairing.bin");
var first=Delivery.Receive(receiver,null,0,()=>one,()=>throw new Exception("unexpected ESP access"))!;
Check(first.Route=="NVRAM" && first.Packet.Version==71 && first.Packet.Ble.Count==2);
Check(first.Receipt.SequenceEqual(SHA256.HashData(one)));
var second=Delivery.Receive(receiver,first.Sender,71,()=>one,()=>two)!;
Check(second.Route=="ESP" && second.Packet.Version==72);
Check(Delivery.Receive(receiver,first.Sender,71,()=>throw new IOException(),()=>two)!.Route=="ESP");
Check(Delivery.Receive(receiver,first.Sender,71,()=>null,()=>two)!.Route=="ESP");
Reject(()=>Delivery.Receive(receiver,first.Sender,72,()=>one,()=>null));
try { Delivery.Open(two,receiver,new byte[65],"test"); throw new Exception("unexpected trust"); }
catch(PeerChanged) {}
two[^1]^=1;
Reject(()=>Delivery.Open(two,receiver,first.Sender,"test"));
using var other=ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
Reject(()=>Delivery.Open(one,other,null,"test"));
Console.WriteLine("P-256, HKDF, authenticated delivery, peer pinning and fallback OK");
