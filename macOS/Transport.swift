import Foundation
import CryptoKit

enum ESP {
    static let missing = Problem("未找到唯一可用的 Windows 公钥。请在 Windows 启用自动同步，确认两端使用同一版 BootSwitch。")
    static func run(_ args:[String]) throws -> Data {
        let p = Process(), pipe = Pipe()
        p.executableURL = URL(fileURLWithPath:"/usr/sbin/diskutil")
        p.arguments = args
        p.standardOutput = pipe
        p.standardError = FileHandle.nullDevice
        try p.run()
        let output = pipe.fileHandleForReading.readDataToEndOfFile()
        p.waitUntilExit()
        guard p.terminationStatus == 0 else { throw Problem("无法访问 EFI 分区。") }
        return output
    }
    static func info(_ args:[String]) throws -> [String:Any] {
        guard let dict = try PropertyListSerialization.propertyList(from:run(args),format:nil) as? [String:Any] else { throw missing }
        return dict
    }
    static func candidates() throws -> [String] {
        let list = try info(["list","-plist","internal","physical"])
        let disks = list["AllDisksAndPartitions"] as? [[String:Any]] ?? []
        return disks.flatMap { $0["Partitions"] as? [[String:Any]] ?? [] }.compactMap {
            guard $0["Content"] as? String == "EFI",let id = $0["DeviceIdentifier"] as? String,
                  id.range(of:"^disk[0-9]+s[0-9]+$",options:.regularExpression) != nil else { return nil }
            return id
        }
    }
    static func withDirectory<T>(_ id:String,_ body:(URL)throws->T) throws -> T {
        func mountPoint() throws -> String {
            let d = try info(["info","-plist",id])
            guard d["Internal"] as? Bool == true, d["Content"] as? String == "EFI",
                  d["FilesystemType"] as? String == "msdos", d["DeviceIdentifier"] as? String == id else { throw missing }
            return d["MountPoint"] as? String ?? ""
        }
        let original = try mountPoint()
        if original.isEmpty { _ = try run(["mount","nobrowse",id]) }
        defer { if original.isEmpty { _ = try? run(["unmount",id]) } }
        let path = try mountPoint()
        guard !path.isEmpty, original.isEmpty || original == path else { throw missing }
        var fs = statfs()
        guard statfs(path,&fs) == 0 else { throw missing }
        let source = withUnsafeBytes(of:fs.f_mntfromname) { String(decoding:$0.prefix(while:{$0 != 0}),as:UTF8.self) }
        guard source == "/dev/"+id else { throw missing }
        return try body(URL(fileURLWithPath:path).appendingPathComponent("EFI/BootSwitch",isDirectory:true))
    }
    static func marker(_ dir:URL) throws -> Data {
        let file = dir.appendingPathComponent("windows.pub")
        guard try file.resourceValues(forKeys:[.fileSizeKey]).fileSize == 65 else { throw missing }
        let key = try Data(contentsOf:file)
        guard Transport.valid(key) else { throw missing }
        return key
    }
    static func locate(_ expected:Data? = nil) throws -> (String,Data) {
        var matches = [(String,Data)]()
        for id in try candidates() {
            if let key = try? withDirectory(id,marker), expected == nil || expected == key { matches.append((id,key)) }
        }
        guard matches.count == 1 else { throw missing }
        return matches[0]
    }
    static func send(_ packet:Data?,to peer:Data) throws {
        let (id,_) = try locate(peer)
        try withDirectory(id) { try store(packet,to:peer,in:$0) }
    }
    static func store(_ packet:Data?,to peer:Data,in dir:URL) throws {
        guard try marker(dir) == peer else { throw missing }
        let file = dir.appendingPathComponent("pairing.bin")
        guard let packet else {
            if FileManager.default.fileExists(atPath:file.path) { try FileManager.default.removeItem(at:file) }
            return
        }
        if (try? file.resourceValues(forKeys:[.fileSizeKey]).fileSize) == packet.count,
           (try? Data(contentsOf:file)) == packet { return }
        try packet.write(to:file,options:.atomic)
        guard try Data(contentsOf:file) == packet else { throw Problem("ESP 同步包校验失败。") }
    }
}

enum Transport {
    static let win = "BootSwitchWin4", mac = "BootSwitchMac4", ack = "BootSwitchAck4"
    static func valid(_ data:Data) -> Bool {
        data.count == 65 && (try? P256.KeyAgreement.PublicKey(x963Representation:data)) != nil
    }
    static func send(preferESP:Bool,nv:() throws -> Void,esp:() throws -> Void) throws -> String {
        if preferESP {
            do { try esp(); return "ESP" }
            catch { try nv(); return "NVRAM" }
        }
        do { try nv(); return "NVRAM" } catch {}
        try esp()
        return "ESP"
    }
    static func handle(_ action:String) throws -> String {
        if action == "btClear" {
            for name in [mac,"BootSwitchBT"] where (try? Firmware.value(name)) != nil {
                _ = try Firmware.run(["-d",name])
            }
            if let (_,peer) = try? ESP.locate() { try ESP.send(nil,to:peer) }
            return "ok"
        }
        if action == "btPeer" {
            let receipt = (try? Firmware.value(ack))?.base64EncodedString() ?? ""
            if let key = try? Firmware.value(win), valid(key) { return "nv|"+key.base64EncodedString()+"|"+receipt }
            return try "esp|"+ESP.locate().1.base64EncodedString()+"|"+receipt
        }
        let fields = action.components(separatedBy:":")
        guard fields.count == 3, ["bt","btEsp"].contains(fields[0]),
              fields[1].count == 88, let peer = Data(base64Encoded:fields[1]), valid(peer),
              fields[2].count <= 1452, let data = Data(base64Encoded:fields[2]),
              (130...1089).contains(data.count), valid(data.prefix(65)) else { throw Problem("同步包格式异常。") }
        return try send(preferESP:fields[0]=="btEsp",nv:{
            guard try Firmware.value(win) == peer else { throw ESP.missing }
            if try Firmware.value(mac) != data {
                _ = try Firmware.run([mac+"="+data.map { String(format:"%%%02x",$0) }.joined()])
                guard try Firmware.value(mac) == data else { throw Problem("NVRAM 同步包校验失败。") }
            }
        },esp:{ try ESP.send(data,to:peer) })
    }
}
