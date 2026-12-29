import Foundation
import Security
import CryptoKit

enum Bluetooth {
    static let aad = Data("BootSwitch/4".utf8)
    static func query(_ account:String) -> [CFString:Any] {
        [kSecClass:kSecClassGenericPassword,kSecAttrService:"local.bootswitch.bluetooth",kSecAttrAccount:account]
    }
    static func clearKeys() throws {
        for account in ["BootSwitch-v4","BootSwitch-v3"] {
            let status = SecItemDelete(query(account) as CFDictionary)
            guard status == errSecSuccess || status == errSecItemNotFound else { throw Problem("未能清除钥匙串记录。") }
        }
    }
    static func identity(_ peer:Data) throws -> P256.KeyAgreement.PrivateKey {
        _ = try P256.KeyAgreement.PublicKey(x963Representation:peer)
        var search = query("BootSwitch-v4")
        search[kSecReturnData] = true
        var item:CFTypeRef?
        let status = SecItemCopyMatching(search as CFDictionary,&item)
        if status == errSecItemNotFound {
            let key = P256.KeyAgreement.PrivateKey()
            var add = query("BootSwitch-v4")
            add[kSecValueData] = peer + key.rawRepresentation
            guard SecItemAdd(add as CFDictionary,nil) == errSecSuccess else { throw Problem("无法保存本机密钥。") }
            SecItemDelete(query("BootSwitch-v3") as CFDictionary)
            return key
        }
        guard status == errSecSuccess, let stored = item as? Data, stored.count == 97 else { throw Problem("无法读取本机密钥。") }
        guard stored.prefix(65) == peer else { throw Problem("Windows 公钥已变化。请确认系统身份后再重置绑定。") }
        return try P256.KeyAgreement.PrivateKey(rawRepresentation:stored.suffix(32))
    }
    static func exchange(_ local:P256.KeyAgreement.PrivateKey, peer:Data) throws -> SymmetricKey {
        let remote = try P256.KeyAgreement.PublicKey(x963Representation:peer)
        let shared = try local.sharedSecretFromKeyAgreement(with:remote)
        return shared.hkdfDerivedSymmetricKey(using:SHA256.self,salt:aad,
            sharedInfo:peer + local.publicKey.x963Representation,outputByteCount:32)
    }
    static func bytes(_ text:String, count:Int, separator:Character) throws -> Data {
        let parts = text.split(separator:separator,omittingEmptySubsequences:false)
        let data = Data(parts.compactMap { UInt8($0,radix:16) })
        guard parts.count == count, data.count == count,
              parts.allSatisfy({ $0.count == 2 && $0.allSatisfy { $0.isHexDigit } }),
              data.contains(where:{$0 != 0}) else { throw Problem("蓝牙地址或密钥格式异常。") }
        return data
    }
    static func linkKey(_ raw:Data) throws -> Data {
        guard let plist = try? PropertyListSerialization.propertyList(from:raw,format:nil) as? [String:Any],
              let text = plist["LinkKey"] as? String else { throw Problem("MobileBluetooth 中没有可识别的经典蓝牙 LinkKey。") }
        return try bytes(text,count:16,separator:"-")
    }
    // BLE wire format: type, address, LTK, length, EDIV, ERand, IRK (Windows order).
    static func lowEnergy(_ raw:Data, account:String) throws -> Data {
        let invalid = Problem("无法识别 BLE 配对记录。")
        let parts = account.split(separator:" ")
        guard parts.count == 2, ["Public","Random"].contains(parts[0]),
              let plist = try? PropertyListSerialization.propertyList(from:raw,format:nil) as? [String:Any],
              let remote = plist["Remote Encryption"] as? [String:Any],
              let ltk = remote["Long-term Key"] as? Data, ltk.count == 16, ltk.contains(where:{$0 != 0})
        else { throw invalid }
        func field(_ dict:[String:Any],_ name:String,_ size:Int) throws -> Data {
            guard dict[name] != nil else { return Data(count:size) }
            guard let value = dict[name] as? Data, value.count == size else { throw invalid }
            return value
        }
        let length = remote["Long-term Key Length"] == nil ? Data([16]) : try field(remote,"Long-term Key Length",1)
        guard (7...16).contains(length[0]),
              (remote["Encrypted Diversifier"] == nil) == (remote["Random Number"] == nil) else { throw invalid }
        var record = Data([parts[0] == "Public" ? 1 : 2])
        record.append(try bytes(String(parts[1]),count:6,separator:":"))
        record.append(ltk)
        record.append(length)
        record.append(try field(remote,"Encrypted Diversifier",2))
        record.append(try field(remote,"Random Number",8))
        record.append(contentsOf:try field(plist,"Remote IRK",16).reversed())
        return record
    }

    static func seal(_ records:Data, controller:Data, key:SymmetricKey, version:UInt64) throws -> Data {
        var message = withUnsafeBytes(of:version.bigEndian) { Data($0) }
        message.append(controller)
        message.append(records)
        return try AES.GCM.seal(message,using:key,authenticating:aad).combined!
    }
    static func checkController() throws -> String {
        let p = Process(), pipe = Pipe()
        p.executableURL = URL(fileURLWithPath:"/usr/sbin/system_profiler")
        p.arguments = ["-json","SPBluetoothDataType","-timeout","8"]
        p.standardOutput = pipe
        try p.run()
        let raw = pipe.fileHandleForReading.readDataToEndOfFile()
        p.waitUntilExit()
        guard let json = try? JSONSerialization.jsonObject(with:raw) as? [String:Any],
              let rows = json["SPBluetoothDataType"] as? [[String:Any]],
              rows.count == 1, let radio = rows.first?["controller_properties"] as? [String:Any],
              let address = radio["controller_address"] as? String else { throw Problem("需识别到唯一的蓝牙控制器。") }
        return address.uppercased()
    }

    // Query metadata first. Unchanged pairings require no password access.
    static func snapshot(force:Bool,peer:Data) throws -> (packet:Data,stamp:String,summary:String) {
        let controller = try checkController()
        let radio = try bytes(controller,count:6,separator:":")
        var chain:SecKeychain?
        guard SecKeychainOpen("/Library/Keychains/System.keychain",&chain) == 0, let chain else { throw Problem("无法打开系统钥匙串。") }
        var query:[CFString:Any] = [kSecClass:kSecClassGenericPassword,kSecMatchSearchList:[chain],
            kSecAttrService:"MobileBluetooth",kSecReturnAttributes:true,kSecMatchLimit:kSecMatchLimitAll]
        var result:CFTypeRef?
        var devices = [(service:String,name:String,date:Date)]()
        for service in ["MobileBluetooth","BluetoothLE"] {
            query[kSecAttrService] = service
            let status = SecItemCopyMatching(query as CFDictionary,&result)
            if status == errSecItemNotFound { continue }
            guard status == 0, let items = result as? [[String:Any]] else { throw Problem("读取蓝牙配对列表失败。") }
            for item in items {
                guard let name = item[kSecAttrAccount as String] as? String,
                      let date = item[kSecAttrModificationDate as String] as? Date else { throw Problem("蓝牙配对记录异常。") }
                devices.append((service,name,date))
            }
        }
        devices.sort { ($0.service,$0.name) < ($1.service,$1.name) }
        let local = try identity(peer)
        let sender = local.publicKey.x963Representation
        let binding = (peer+sender).base64EncodedString()
        let metadata = binding+controller+devices.map { $0.service+$0.name+String($0.date.timeIntervalSince1970) }.joined()
        let stamp = Data(SHA256.hash(data:Data(metadata.utf8))).base64EncodedString()
        let prefs = UserDefaults.standard
        if !force, stamp == prefs.string(forKey:"btStamp"), let packet = prefs.data(forKey:"btPacket"),
           let summary = prefs.string(forKey:"btSummary") { return (packet,stamp,summary) }
        query.removeValue(forKey:kSecReturnAttributes)
        query[kSecReturnData] = true
        query[kSecMatchLimit] = kSecMatchLimitOne
        var records = Data(), classic = 0, ble = 0, skipped = 0
        var seen = Set<Data>()
        for device in devices {
            query[kSecAttrService] = device.service
            query[kSecAttrAccount] = device.name
            let status = SecItemCopyMatching(query as CFDictionary,&result)
            guard status == 0, let raw = result as? Data else { throw Problem("无法读取 \(device.service)（\(status)），请在系统提示中授权。") }
            var record:Data
            if device.service == "BluetoothLE" {
                guard let value = try? lowEnergy(raw,account:device.name) else { skipped += 1; continue }
                record = value
                ble += 1
            } else {
                if let plist = try? PropertyListSerialization.propertyList(from:raw,format:nil) as? [String:Any],
                   let local = plist["LocalAddress"] as? String, local.uppercased() != controller {
                    skipped += 1
                    continue
                }
                record = Data([0])
                record.append(try bytes(device.name,count:6,separator:":"))
                record.append(try linkKey(raw))
                classic += 1
            }
            guard seen.insert(record.prefix(7)).inserted else { throw Problem("蓝牙配对记录重复。") }
            records.append(record)
        }
        guard !records.isEmpty else { throw Problem("未找到可同步的经典蓝牙或 BLE 配对记录。") }
        guard seen.count <= 24, records.count <= 982 else { throw Problem("蓝牙同步包超出容量，请检查过期配对记录。") }
        let packet = try sender + seal(records,controller:radio,key:exchange(local,peer:peer),version:UInt64(Date().timeIntervalSince1970*1000))
        return (packet,stamp,"经典蓝牙 \(classic) 条，BLE \(ble) 条，跳过 \(skipped) 条")
    }
}
