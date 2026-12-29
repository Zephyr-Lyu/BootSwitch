import Foundation
import CryptoKit

@main struct Tests {
    static func main() throws {
        // Synthetic EFI_LOAD_OPTION with a vendor node and end node.
        func sample(_ fill:UInt8) -> Data {
            let header = Data([1,0,0,0,84,0,65,0,0,0,1,4,80,0])
            return header + Data(repeating:fill,count:76) + Data([127,255,4,0])
        }
        let win = sample(1), mac = sample(2)
        try win.write(to:URL(fileURLWithPath:"build/mock-win.bin"))
        try mac.write(to:URL(fileURLWithPath:"build/mock-mac.bin"))
        let digest = try BootEntry(number:"1234",data:win).digest
        func session(_ read:@escaping Reader,_ write:@escaping (Data?) throws -> Void) -> Session {
            Session(read,write,selected:{digest})
        }
        let id = Data([0x34,0x12])
        var env = ["BootOrder":Data([128,0,52,18]),"Boot0080":mac,"Boot1234":win]
        let more = ["BootOrder":Data([1,0,2,0,3,0]),"Boot0001":sample(3),"Boot0002":mac,"Boot0003":win]
        let chosen = try BootList({more[$0]}).target(digest)
        precondition(chosen.number == "0003")
        var duplicate = more
        duplicate["Boot0001"] = win
        precondition((try? BootList({duplicate[$0]}).target(digest)) == nil)
        var native = [Firmware.global+"BootOrder":more["BootOrder"]!,Firmware.global+"Boot0003":win]
        let standard = try Firmware.checked("Boot0003",using:{native[$0]})
        precondition(standard == win)
        native[Firmware.prefix+"Next"] = id
        precondition((try? Firmware.checked("BootNext",using:{native[$0]})) == nil)
        var writes = 0
        let s = session({env[$0]},{ writes += 1; env["BootNext"] = $0 })
        func expect(_ result:String, _ action:String) throws {
            let value = try s.handle(action)
            precondition(value == result)
        }
        func blocked(_ x:Session) {
            do { _ = try x.handle("prepare"); fatalError("expected failure") } catch {}
        }
        blocked(Session({env[$0]},{_ in fatalError()},selected:{throw Problem("no profile")}))
        try expect("armed","prepare")
        precondition(env["BootNext"]==id)
        blocked(s)
        try expect("ok","undo")
        precondition(writes==2 && env["BootNext"]==nil)
        try expect("armed","prepare")
        try expect("ok","keep")
        try expect("none","undo")
        precondition(env["BootNext"]==id)
        env["BootNext"]=nil
        try expect("armed","prepare")
        env["BootNext"]=Data([128,0])
        try expect("none","undo")
        precondition(env["BootNext"]==Data([128,0]))
        env["BootNext"]=nil
        env["BootOrder"]=Data([52,18,128,0])
        try expect("default","prepare")
        precondition(writes==4)
        env["BootOrder"]=Data([128,0,52,18])
        blocked(session({env[$0]},{_ in}))
        blocked(session({_ in throw Problem("denied")},{_ in fatalError()}))
        env["Boot1234"]=mac
        blocked(s)
        env["Boot1234"]=nil
        blocked(s)
        for i in 0..<win.count {
            env["Boot1234"]=Data(win.prefix(i))
            blocked(s)
        }
        env["Boot1234"]=win
        env["Boot1234"]![80] ^= 1
        blocked(s)
        precondition(writes==4)
        // OpenCore's own namespace may change while the macOS alias stays absent.
        let oc = Firmware.prefix, efi = Firmware.global
        var raw = [oc+"Order":Data([128,0,0,0]),efi+"BootOrder":Data([128,0,0,0]),
                   oc+"0080":mac,efi+"Boot0080":mac,oc+"0000":win,efi+"Boot0000":win]
        let reader:Reader = { key in try Firmware.checked(key,using:{raw[$0]}) }
        let routed = session(reader,{raw[oc+"Next"]=$0})
        let result = try routed.handle("prepare")
        precondition(result == "armed" && raw[oc+"Next"] == Data([0,0]))
        let undo = try routed.handle("undo")
        precondition(undo == "ok" && raw[oc+"Next"] == nil)
        raw[efi+"BootNext"] = Data([128,0])
        blocked(routed)
        raw[efi+"BootNext"] = nil
        raw["efi-boot-next"] = Data([1])
        blocked(routed)
        raw["efi-boot-next"] = nil
        raw[oc+"Order"] = Data([0,0,128,0])
        blocked(routed)
        let good = try PropertyListSerialization.data(fromPropertyList:
            ["LinkKey":"00-01-02-03-04-05-06-07-08-09-0A-0B-0C-0D-0E-0F"],format:.xml,options:0)
        let key = try Bluetooth.linkKey(good)
        precondition(key == Data(0..<16))
        precondition((try? Bluetooth.linkKey(Data())) == nil)
        precondition((try? Bluetooth.bytes("01:02:03:04:05:GG",count:6,separator:":")) == nil)
        let address = try Bluetooth.bytes("01:23:45:67:89:AB",count:6,separator:":")
        var records = Data([0]) + address + key
        records.append(Data([0,6,5,4,3,2,1]))
        records.append(key)
        func fixture(_ fields:[String:Data],_ account:String,irk:Data?=nil) throws -> Data {
            var plist:[String:Any] = ["Remote Encryption":fields]
            if let irk { plist["Remote IRK"] = irk }
            let raw = try PropertyListSerialization.data(fromPropertyList:plist,format:.xml,options:0)
            return try Bluetooth.lowEnergy(raw,account:account)
        }
        let publicName = "Public 01:23:45:67:89:AB"
        let fields = ["Long-term Key":key,"Long-term Key Length":Data([16])]
        let sc = try fixture(fields,publicName)
        precondition(sc.count == 50 && sc[0] == 1 && sc.suffix(26) == Data(count:26))
        var legacy = fields
        legacy["Encrypted Diversifier"] = Data([0xb4,0x80])
        precondition((try? fixture(legacy,publicName)) == nil)
        legacy["Random Number"] = Data([1,2,3,4,5,6,7,0xff])
        let random = try fixture(legacy,"Random C0:12:34:56:78:9A",irk:Data(1...16))
        precondition(random.count == 50 && random[0] == 2)
        precondition((try? fixture(fields,"Unknown 01:23:45:67:89:AB")) == nil)
        precondition((try? fixture(fields,publicName,irk:Data(count:15))) == nil)
        precondition((try? fixture(["Long-term Key":Data(count:16)],publicName)) == nil)
        records.append(sc)
        records.append(random)
        let packet = try Bluetooth.seal(records,controller:Data([2,0,0,0,0,1]),key:SymmetricKey(data:Data(1...32)),version:1234567)
        try packet.write(to:URL(fileURLWithPath:"build/mock-bt.bin"))
        let peer = try Data(contentsOf:URL(fileURLWithPath:"build/test-windows.pub"))
        let local = P256.KeyAgreement.PrivateKey()
        let key4 = try Bluetooth.exchange(local,peer:peer)
        precondition((try? Bluetooth.exchange(local,peer:Data(count:65))) == nil)
        for version:UInt64 in [71,72] {
            let sealed = try Bluetooth.seal(records,controller:Data([2,0,0,0,0,1]),key:key4,version:version)
            let envelope = local.publicKey.x963Representation + sealed
            try envelope.write(to:URL(fileURLWithPath:"build/test-delivery-\(version).bin"))
        }
        var routes = [String]()
        let first = try Transport.send(preferESP:false,nv:{routes.append("nv")},esp:{routes.append("esp")})
        precondition(first=="NVRAM" && routes==["nv"])
        let fallback = try Transport.send(preferESP:false,nv:{throw Problem("fail")},esp:{routes.append("esp")})
        precondition(fallback=="ESP" && routes==["nv","esp"])
        let forced = try Transport.send(preferESP:true,nv:{fatalError()},esp:{})
        precondition(forced=="ESP")
        let dir = URL(fileURLWithPath:"build/mock-esp")
        try FileManager.default.createDirectory(at:dir,withIntermediateDirectories:true)
        try peer.write(to:dir.appendingPathComponent("windows.pub"))
        let marker = try ESP.marker(dir)
        precondition(marker==peer)
        let target = dir.appendingPathComponent("pairing.bin")
        try ESP.store(packet,to:peer,in:dir)
        let original = try Data(contentsOf:target)
        precondition(original == packet)
        do {
            try ESP.store(nil,to:local.publicKey.x963Representation,in:dir)
            fatalError("unexpected marker accepted")
        } catch {}
        let saved = try Data(contentsOf:target)
        precondition(saved == original)
        try ESP.store(nil,to:peer,in:dir)
        precondition(!FileManager.default.fileExists(atPath:target.path))
        let latest = try Data(contentsOf:URL(fileURLWithPath:"build/test-delivery-72.bin"))
        try ESP.store(latest,to:peer,in:dir)
        print("Swift 和模拟 ESP 读写测试通过")
    }
}
