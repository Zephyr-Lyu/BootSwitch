import Foundation
import CryptoKit

struct Problem: LocalizedError {
    let errorDescription: String?
    init(_ reason: String) { errorDescription = reason }
}
let service = "local.bootswitch.helper"
@objc protocol Switching {
    func request(_ action: String, reply: @escaping (String) -> Void)
}

typealias Reader = (String) throws -> Data?
struct BootEntry: Codable {
    let number:String
    let label:String
    let digest:String
    var id:Data {
        let n = UInt16(number,radix:16)!
        return Data([UInt8(truncatingIfNeeded:n),UInt8(n>>8)])
    }
    init(number:String,data:Data) throws {
        let b = Array(data)
        let invalid = Problem("启动项格式无效。")
        guard b.count >= 12, b[0] & 1 == 1, b[1] & 31 == 0 else { throw invalid }
        let size = Int(b[4]) + 256 * Int(b[5])
        var i = 6
        while i+1 < b.count && (b[i] != 0 || b[i+1] != 0) { i += 2 }
        guard i+2+size <= b.count, size > 4 else { throw invalid }
        let description = String(data:Data(b[6..<i]),encoding:.utf16LittleEndian) ?? ""
        label = String(description.unicodeScalars.filter { !CharacterSet.controlCharacters.contains($0) }.prefix(100))
        self.number = number
        i += 2
        let end = i+size
        var pos = i
        while pos < end {
            guard pos+4 <= end else { throw invalid }
            let length = Int(b[pos+2])+256*Int(b[pos+3])
            guard length >= 4, pos+length <= end else { throw invalid }
            if b[pos]==0x7f && b[pos+1]==0xff && (length != 4 || pos+length != end) { throw invalid }
            pos += length
        }
        guard b[end-4..<end].elementsEqual([127,255,4,0]) else { throw invalid }
        digest = SHA256.hash(data:Data(b[i..<end])).map { String(format:"%02x",$0) }.joined()
    }
}
struct BootList {
    let order:Data
    var entries = [BootEntry]()
    init(_ read:Reader) throws {
        guard let data = try read("BootOrder"), !data.isEmpty, data.count%2==0, data.count<=256 else { throw Problem("无法读取有效的 UEFI BootOrder。") }
        order = data
        var seen = Set<String>()
        for offset in stride(from:0,to:data.count,by:2) {
            let number = String(format:"%02X%02X",data[offset+1],data[offset])
            guard seen.insert(number).inserted else { throw Problem("BootOrder 编号重复。") }
            if let raw = try read("Boot"+number), let item = try? BootEntry(number:number,data:raw) {
                entries.append(item)
            }
        }
    }
    func target(_ digest:String) throws -> BootEntry {
        let matches = entries.filter { $0.digest == digest }
        guard matches.count == 1 else { throw Problem("目标路径缺失或重复，请重新选择启动项。") }
        return matches[0]
    }
}
struct BootProfile: Codable {
    static let file = URL(fileURLWithPath:"/var/db/local.bootswitch.target")
    let digest:String
    let routed:Bool
    static func load() throws -> String {
        guard let profile = try? JSONDecoder().decode(Self.self,from:Data(contentsOf:file)) else { throw Problem("请先从菜单选择 Windows 启动项。") }
        guard try Firmware.routed() == profile.routed else { throw Problem("UEFI 路由已变化，请重新选择启动项。") }
        return profile.digest
    }
}

enum Firmware {
    // OpenRuntime maps Boot* to OCBt*. macOS may cache the two names independently.
    static let global = "8BE4DF61-93CA-11D2-AA0D-00E098032B8C:"
    static let prefix = "4D1FDA02-38C7-4A6A-9CC6-4BCCA8B30102:OCBt"
    static func run(_ args: [String], missingOK: Bool = false) throws -> Data? {
        let p = Process(), out = Pipe(), err = Pipe()
        p.executableURL = URL(fileURLWithPath:"/usr/sbin/nvram")
        p.arguments = args
        p.standardOutput = out
        p.standardError = err
        try p.run()
        let data = out.fileHandleForReading.readDataToEndOfFile()
        let message = String(decoding:err.fileHandleForReading.readDataToEndOfFile(),as:UTF8.self)
        p.waitUntilExit()
        if p.terminationStatus == 0 { return data }
        if missingOK && p.terminationStatus == 1 && message.contains("(iokit/common) data was not found") { return nil }
        throw Problem("NVRAM 操作失败。\(message)")
    }
    static func value(_ name: String) throws -> Data? {
        guard let data = try run(["-x",name],missingOK:true) else { return nil }
        let dict = try PropertyListDecoder().decode([String:Data].self,from:data)
        guard let value = dict[name] else { throw Problem("无法解析 "+name) }
        return value
    }
    static func routed(using fetch:Reader = value) throws -> Bool {
        guard let oc = try fetch(prefix+"Order") else { return false }
        guard try fetch(global+"BootOrder") == oc else { throw Problem("OpenCore 与系统启动顺序不一致。") }
        return true
    }
    static func checked(_ key:String, using fetch:Reader) throws -> Data? {
        guard key.hasPrefix("Boot") else { throw Problem("无效启动变量") }
        let oc = try fetch(prefix+key.dropFirst(4))
        let standard = try fetch(global+key)
        let routed = try routed(using:fetch)
        if key == "BootNext" {
            if try fetch("efi-boot-next") != nil || (!routed && oc != nil) || (routed && standard != nil && standard != oc) {
                throw Problem("另有系统启动任务，未更改。")
            }
        } else if routed && oc != standard {
            throw Problem("OpenCore 与系统的启动项不一致，请检查启动配置。")
        }
        return routed ? oc : standard
    }
    static func read(_ key:String) throws -> Data? {
        try checked(key,using:value)
    }
    static func write(_ id: Data?) throws {
        let variable = try routed() ? prefix+"Next" : global+"BootNext"
        if let id {
            guard id.count == 2, try read("BootNext") == nil else { throw Problem("启动状态已变化。") }
            _ = try run([variable+"="+id.map { String(format:"%%%02x",$0) }.joined()])
        } else {
            _ = try run(["-d",variable])
        }
    }
}

// A pending entry belongs only to this daemon instance, never to a later boot.
final class Session {
    private let read: Reader
    private let write: (Data?) throws -> Void
    private var pending: Data?
    private let selected:() throws -> String
    init(_ read: @escaping Reader, _ write: @escaping (Data?) throws -> Void, selected:@escaping () throws -> String = BootProfile.load) {
        self.selected = selected
        self.read = read
        self.write = write
    }
    func handle(_ action: String) throws -> String {
        if action == "list" {
            return String(decoding:try JSONEncoder().encode(BootList(read).entries),as:UTF8.self)
        }
        if action == "inspect" || action == "prepare" {
            let digest = try selected()
            guard try read("BootNext") == nil else { throw Problem("已有一次性启动任务，未覆盖。") }
            let list = try BootList(read)
            let entry = try list.target(digest)
            let id = entry.id
            let isDefault = id == list.order.prefix(2)
            if action == "inspect" {
                return "Boot"+entry.number+" · "+entry.label+"\n"+(isDefault ? "已是默认目标" : "仅下次启动此项")
            }
            guard !isDefault else { pending = nil; return "default" }
            guard try selected() == digest, try read("BootOrder") == list.order,
                  let raw = try read("Boot"+entry.number),
                  try BootEntry(number:entry.number,data:raw).digest == digest else { throw Problem("启动项已变化。") }
            guard try read("BootNext") == nil else { throw Problem("启动任务已变化。") }
            pending = nil
            do {
                try write(id)
                guard try read("BootNext") == id else { throw Problem("读回值不匹配。") }
            } catch {
                let failure = error.localizedDescription
                let result: String
                do {
                    let actual = try read("BootNext")
                    result = actual == nil ? "没有残留一次性启动任务。" : "仍有启动任务，请检查启动状态。"
                } catch { result = "无法确认一次性启动状态。" }
                throw Problem("未重启。"+result+"\n"+failure)
            }
            pending = id
            return "armed"
        }
        guard let id = pending, try read("BootNext") == id else {
            pending = nil
            return "none"
        }
        switch action {
        case "pending": return "armed"
        case "keep": pending = nil
        case "undo":
            try write(nil)
            guard try read("BootNext") == nil else { throw Problem("未能确认撤销，请检查启动项。") }
            pending = nil
        default: throw Problem("未知请求")
        }
        return "ok"
    }
}
