import Foundation

final class Helper: NSObject, NSXPCListenerDelegate, Switching {
    let lock = NSLock()
    let session = Session(Firmware.read,Firmware.write)
    func listener(_ listener: NSXPCListener, shouldAcceptNewConnection c: NSXPCConnection) -> Bool {
        guard let uid = (try? FileManager.default.attributesOfItem(atPath:"/dev/console"))?[.ownerAccountID] as? NSNumber,
              c.effectiveUserIdentifier == uid.uint32Value, uid.uint32Value >= 501 else { return false }
        c.exportedInterface = NSXPCInterface(with:Switching.self)
        c.exportedObject = self
        c.resume()
        return true
    }
    func request(_ action:String,reply:@escaping(String)->Void) {
        lock.lock()
        defer { lock.unlock() }
        do {
            if action.hasPrefix("bt") { reply(try Transport.handle(action)) }
            else { reply(try session.handle(action)) }
        }
        catch { reply("!"+error.localizedDescription) }
    }
}
@main struct Main {
    static func main() throws {
        let args = Array(CommandLine.arguments.dropFirst())
        if args.first == "--select" {
            do {
                guard geteuid()==0, args.count==3 else { throw Problem("需要管理员权限。") }
                let routed = try Firmware.routed()
                let selected = try BootList(Firmware.read).target(args[2])
                guard selected.number == args[1], try Firmware.routed()==routed else { throw Problem("启动项已变化。") }
                let profile = BootProfile(digest:selected.digest,routed:routed)
                try JSONEncoder().encode(profile).write(to:BootProfile.file,options:.atomic)
            } catch { fputs(error.localizedDescription+"\n",stderr); exit(1) }
            return
        }
        if args.first == "--check" {
            do { print(try Session(Firmware.read,Firmware.write).handle("inspect")) }
            catch { print(error.localizedDescription); exit(1) }
            return
        }
        let helper = Helper()
        let listener = NSXPCListener(machServiceName:service)
        listener.setConnectionCodeSigningRequirement(clientRequirement)
        listener.delegate = helper
        listener.resume()
        withExtendedLifetime((listener,helper)) { dispatchMain() }
    }
}
