import AppKit
import Carbon
import CryptoKit

final class App: NSObject, NSApplicationDelegate {
    let item = NSStatusBar.system.statusItem(withLength:NSStatusItem.squareLength)
    var busy = false
    var generation = 0
    let defaults = UserDefaults.standard
    let menu = NSMenu()
    func applicationDidFinishLaunching(_ notification:Notification) {
        let button = item.button!
        button.image = NSImage(systemSymbolName:"arrow.triangle.2.circlepath", accessibilityDescription:"双系统切换")
        button.target = self
        button.action = #selector(clicked)
        button.sendAction(on:[.leftMouseUp,.rightMouseUp])
        refresh()
    }
    func refresh() {
        let direct = defaults.bool(forKey:"direct")
        item.button?.toolTip = direct ? "切换到 Windows · 右键打开菜单" : "双系统切换"
        item.button?.title = defaults.bool(forKey:"label") ? " Windows" : ""
        item.button?.imagePosition = .imageLeading
        menu.removeAllItems()
        menu.autoenablesItems = false
        func add(_ title:String,_ symbol:String,_ selector:Selector?,to parent:NSMenu) -> NSMenuItem {
            let row = parent.addItem(withTitle:title,action:selector,keyEquivalent:"")
            row.target = self
            row.image = NSImage(systemSymbolName:symbol,accessibilityDescription:nil)
            row.isEnabled = selector != nil
            return row
        }
        _ = add("当前系统 · macOS","desktopcomputer",nil,to:menu)
        _ = add("重启到 Windows…","arrow.triangle.2.circlepath",#selector(switchOS),to:menu)
        _ = add("关机后切换到 Windows…","power",#selector(coldSwitch),to:menu)
        _ = add("选择 Windows 启动项…","externaldrive",#selector(selectBoot),to:menu)
        _ = add("检查启动状态…","checkmark.shield",#selector(status),to:menu)
        _ = add("蓝牙配对同步…","wave.3.right",#selector(bluetooth),to:menu)
        menu.addItem(.separator())
        let settings = NSMenu()
        let row = add("设置","gearshape",nil,to:menu)
        row.isEnabled = true
        row.submenu = settings
        for (name,key) in [("左键直接打开确认框","direct"),("左键快捷操作使用关机切换","coldDirect"),("图标旁显示 Windows","label"),("确认时显示启动详情","details")] {
            let choice = settings.addItem(withTitle:name,action:#selector(toggle(_:)),keyEquivalent:"")
            choice.target = self
            choice.representedObject = key
            choice.state = defaults.bool(forKey:key) ? .on : .off
        }
        _ = add("关于双系统切换","info.circle",#selector(about),to:menu)
        menu.addItem(.separator())
        _ = add("退出菜单栏","power",#selector(quit),to:menu)
    }
    @objc func toggle(_ sender:NSMenuItem) {
        guard let key = sender.representedObject as? String else { return }
        defaults.set(!defaults.bool(forKey:key),forKey:key)
        refresh()
    }
    @objc func quit() { if !busy { NSApp.terminate(nil) } }
    @objc func about() {
        _ = alert("BootSwitch 1.6.0","支持 UEFI 和 OpenCore 启动项。\n只设置下次启动，保留默认顺序。\n右键始终打开菜单。")
    }
    @objc func status() {
        guard !busy else { return }
        busy = true
        checkPending(status:true)
    }
    @objc func clicked() {
        guard !busy, let b = item.button else { return }
        if defaults.bool(forKey:"direct") && NSApp.currentEvent?.type == .leftMouseUp { beginSwitch(powerOff:defaults.bool(forKey:"coldDirect")) }
        else { menu.popUp(positioning:nil,at:NSPoint(x:0,y:b.bounds.minY-3),in:b) }
    }
    @objc func selectBoot() {
        guard !busy else { return }
        busy = true
        call("list") { reply in
            defer { self.busy = false }
            guard let entries = try? JSONDecoder().decode([BootEntry].self,from:Data(reply.utf8)), !entries.isEmpty else {
                _ = self.alert("没有可选启动项","请检查 UEFI BootOrder 和 OpenCore 变量路由。")
                return
            }
            let alert = NSAlert()
            alert.messageText = "选择 Windows 启动项"
            alert.informativeText = "请核对固件编号和路径指纹。仅保存目标，不会重启。"
            let picker = NSPopUpButton(frame:NSRect(x:0,y:0,width:420,height:28))
            picker.addItem(withTitle:"请选择…")
            for item in entries { picker.addItem(withTitle:"Boot"+item.number+" · "+item.label+" · "+item.digest.prefix(12)) }
            alert.accessoryView = picker
            alert.addButton(withTitle:"授权保存")
            alert.addButton(withTitle:"取消")
            guard alert.runModal() == .alertFirstButtonReturn, picker.indexOfSelectedItem > 0 else { return }
            let item = entries[picker.indexOfSelectedItem-1]
            guard item.number.count == 4, item.digest.count == 64,
                  (item.number+item.digest).allSatisfy({ $0.isASCII && $0.isHexDigit }) else { return }
            let command = "'/Library/Application Support/BootSwitch/helper' --select "+item.number+" "+item.digest
            var error:NSDictionary?
            let script = NSAppleScript(source:"do shell script \""+command+"\" with administrator privileges")
            guard script?.executeAndReturnError(&error) != nil, error == nil else {
                _ = self.alert("未能保存目标",error?[NSAppleScript.errorMessage] as? String ?? "请重新检查启动项。")
                return
            }
            _ = self.alert("已保存 Windows 启动项","Boot"+item.number+" · "+item.label)
        }
    }
    @objc func switchOS() { beginSwitch(powerOff:false) }
    @objc func coldSwitch() { beginSwitch(powerOff:true) }
    func beginSwitch(powerOff:Bool) {
        guard !busy else { return }
        busy = true
        if defaults.bool(forKey:"details") { call("inspect") { self.confirm($0+"\n\n",powerOff:powerOff) } }
        else { confirm("",powerOff:powerOff) }
    }
    func confirm(_ detail:String,powerOff:Bool) {
        let title = powerOff ? "关机，下次启动 Windows？" : "重启到 Windows？"
        let note = powerOff ? "请先保存工作。完全关机后需手动按电源键开机。\n\n关机可让部分设备重新初始化，无法保证所有设备断电。默认启动顺序保持不变。" : "请先保存工作。本次切换不会更改默认系统。"
        guard alert(title,detail+note,[powerOff ? "确认关机" : "确认重启","取消"]) else { busy = false; return }
        if defaults.bool(forKey:"btEnabled4") {
            syncBluetooth(force:false) { _ in self.prepare(powerOff) }
        } else { prepare(powerOff) }
    }
    @objc func bluetooth() {
        guard !busy else { return }
        busy = true
        let a = NSAlert()
        a.messageText = defaults.bool(forKey:"btEnabled4") ? "蓝牙自动同步已开启" : "开启蓝牙自动同步？"
        a.informativeText = "请先在 Windows 启用同步并配对，再在本机配对。首次自动信任 Windows 公钥。所有可识别的蓝牙配对记录均加密发送，优先使用 NVRAM，失败时临时访问 Windows EFI 分区。"
        a.addButton(withTitle:"立即同步")
        a.addButton(withTitle:"取消")
        a.addButton(withTitle:"停用并清除绑定")
        let choice = a.runModal()
        if choice == .alertThirdButtonReturn {
            for key in ["btEnabled4","btEnabled","btPacket","btStamp","btSummary","btSent","btEspOnly"] { defaults.removeObject(forKey:key) }
            do { try Bluetooth.clearKeys() }
            catch { _ = alert("蓝牙自动同步已停用",error.localizedDescription) }
            call("btClear") { _ in self.busy = false }
            return
        }
        guard choice == .alertFirstButtonReturn else { busy = false; return }
        syncBluetooth(force:true) { summary in
            _ = self.alert("已开启自动同步",summary+"\nWindows 启动后会自动接收，无需输入同步码。")
            self.busy = false
        }
    }
    func syncBluetooth(force:Bool, done:@escaping(String)->Void) {
        call("btPeer") { response in
            do {
                let parts = response.components(separatedBy:"|")
                guard parts.count == 3, let peer = Data(base64Encoded:parts[1]), peer.count == 65 else {
                    throw Problem("Windows 公钥不可用。")
                }
                let snapshot = try Bluetooth.snapshot(force:force,peer:peer)
                let previous = self.defaults.data(forKey:"btPacket")
                // Local readback does not prove that the other OS can see the variable.
                let last = self.defaults.double(forKey:"btSent")
                let rebooted = last > 0 && last < Date().timeIntervalSince1970 - ProcessInfo.processInfo.systemUptime - 5
                let unconfirmed = rebooted && previous.map { Data(SHA256.hash(data:$0)).base64EncodedString() != parts[2] } == true
                let preferBackup = unconfirmed || self.defaults.bool(forKey:"btEspOnly")
                let op = parts[0] == "esp" || preferBackup ? "btEsp:" : "bt:"
                self.call(op+parts[1]+":"+snapshot.packet.base64EncodedString()) { route in
                    self.defaults.set(preferBackup && route == "ESP",forKey:"btEspOnly")
                    self.defaults.set(snapshot.packet,forKey:"btPacket")
                    self.defaults.set(snapshot.stamp,forKey:"btStamp")
                    self.defaults.set(true,forKey:"btEnabled4")
                    self.defaults.set(snapshot.summary,forKey:"btSummary")
                    self.defaults.set(Date().timeIntervalSince1970,forKey:"btSent")
                    done(snapshot.summary+"\n传输方式 · "+route)
                }
            } catch {
                _ = self.alert("蓝牙同步未完成",error.localizedDescription+"\n可在蓝牙配对同步菜单停用后再切换。")
                self.busy = false
            }
        }
    }
    func prepare(_ powerOff:Bool) {
        call("prepare") { state in
            guard ["armed","default"].contains(state) else { self.busy = false; return }
            self.requestPower(armed:state == "armed",powerOff:powerOff)
        }
    }
    func alert(_ title:String,_ detail:String,_ labels:[String] = ["好"]) -> Bool {
        NSApp.activate(ignoringOtherApps:true)
        let a = NSAlert()
        a.messageText = title
        a.informativeText = detail
        labels.forEach { a.addButton(withTitle:$0) }
        if labels.count == 2 { a.buttons[1].keyEquivalent = "\u{1b}" }
        return a.runModal() == .alertFirstButtonReturn
    }
    func call(_ verb:String, _ next:@escaping(String)->Void) {
        let c = NSXPCConnection(machServiceName:service,options:.privileged)
        c.remoteObjectInterface = NSXPCInterface(with:Switching.self)
        var finished = false
        let complete: (String) -> Void = { value in
            DispatchQueue.main.async {
                if finished { return }
                finished = true
                c.invalidate()
                if value.hasPrefix("!") {
                    _ = self.alert("未能完成操作",String(value.dropFirst()))
                    self.busy = false
                } else { next(value) }
            }
        }
        c.resume()
        let proxy = c.remoteObjectProxyWithErrorHandler { _ in complete("!请检查后台服务或重新安装。") } as! Switching
        proxy.request(verb,reply:complete)
        DispatchQueue.main.asyncAfter(deadline:.now()+60) { complete("!服务超时，请检查一次性启动项。") }
    }
    func requestPower(armed:Bool,powerOff:Bool) {
        generation += 1
        let token = generation
        DispatchQueue.global().async {
            var psn = ProcessSerialNumber(highLongOfPSN:0,lowLongOfPSN:UInt32(kSystemProcess))
            let target = NSAppleEventDescriptor(descriptorType:typeProcessSerialNumber,bytes:&psn,length:MemoryLayout<ProcessSerialNumber>.size)
            let event = NSAppleEventDescriptor(eventClass:AEEventClass(kCoreEventClass),eventID:AEEventID(powerOff ? kAEShutDown : kAERestart),targetDescriptor:target,returnID:Int16(kAutoGenerateReturnID),transactionID:Int32(kAnyTransactionID))
            var reason = ""
            do {
                let response = try event.sendEvent(options:[.waitForReply,.canInteract],timeout:45)
                if let code = response.paramDescriptor(forKeyword:keyErrorNumber)?.int32Value, code != 0 {
                    reason = "系统返回 \(code)"
                }
            } catch { reason = error.localizedDescription }
            let detail = reason
            // Some loginwindow versions acknowledge before another app cancels.
            DispatchQueue.main.asyncAfter(deadline:.now() + (detail.isEmpty ? 45 : 0)) {
                guard token == self.generation else { return }
                if armed { self.checkPending(reason:detail) }
                else {
                    if !detail.isEmpty { _ = self.alert(powerOff ? "未能确认关机":"未能确认重启",detail) }
                    self.busy = false
                }
            }
        }
    }
    func checkPending(status:Bool = false,reason:String = "") {
        call("pending") { state in
            if state == "armed" {
                let undo = self.alert("仍有一次性启动任务","\(reason)\n若已取消关机或重启，下次开机仍将进入 Windows。是否撤销这次切换？",["撤销切换","保留到下次启动"])
                self.call(undo ? "undo":"keep") { result in
                    if result != "ok" { _ = self.alert("启动项已变化","未修改其他启动任务。") }
                    self.busy = false
                }
            } else if status {
                self.call("inspect") { message in
                    _ = self.alert("双系统切换",message)
                    self.busy = false
                }
            } else { self.busy = false }
        }
    }
}
@main struct Main {
    static func main() {
        if CommandLine.arguments.dropFirst().first == "--status" {
            let c = NSXPCConnection(machServiceName:service,options:.privileged)
            c.remoteObjectInterface = NSXPCInterface(with:Switching.self)
            c.resume()
            let proxy = c.remoteObjectProxyWithErrorHandler { error in
                print(error.localizedDescription)
                exit(1)
            } as! Switching
            proxy.request("inspect") { result in
                print(result)
                exit(result.hasPrefix("!") ? 1 : 0)
            }
            DispatchQueue.main.asyncAfter(deadline:.now()+10) { exit(2) }
            withExtendedLifetime(c) { dispatchMain() }
        }
        let app = NSApplication.shared
        let delegate = App()
        app.delegate = delegate
        withExtendedLifetime(delegate) { app.run() }
    }
}
