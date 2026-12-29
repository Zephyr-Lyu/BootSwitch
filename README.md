# BootSwitch 1.6.0

macOS 菜单栏和 Windows 托盘里的双系统切换工具。可以正常重启到另一系统，也可以关机后手动开机。选装的蓝牙同步功能将经典蓝牙和 BLE 配对记录从 macOS 发送到 Windows。

<img src="docs/images/macos-menu.png" alt="BootSwitch 的 macOS 菜单，包含重启、关机后切换、启动项选择和蓝牙配对同步" width="320">

**实验性版本。** 适合在同一台 Intel x86-64 电脑上使用 macOS 13+ 和 Windows x64 的用户。启动项由用户在本机选择，源码和安装包不预置特定电脑的地址或启动路径。已完成模拟测试和一台 OpenCore 机器上的只读枚举，跨系统切换、Windows 注册表迁移和外设回连仍需实机验证。请先准备可用的启动菜单、恢复途径和有线键鼠。

## 兼容范围

| 功能 | 使用条件 |
|---|---|
| 切换系统 | 两端固件能读写 UEFI 变量，所选目标是 BootOrder 中可独立启动的活动 Boot#### 项 |
| macOS 变量路由 | 支持标准 UEFI 和 OpenCore 的 OCBt 路由。发现 OCBtOrder 时要求对应别名一致 |
| 蓝牙同步 | 同一蓝牙控制器，两端能共享 NVRAM 或访问内置磁盘上的 Windows EFI 系统分区（ESP）。macOS 系统钥匙串和 Windows BTHPORT 需有相应配对记录 |
| 改址 BLE | Windows 10 及以上，可选实验功能。要求配对前后有相同且唯一的非零 Remote IRK、相同地址类型，且无注册表冲突 |

不支持 Legacy BIOS、Apple Silicon、仅存在于引导器内部菜单的单独系统项。若 OpenCore 自己仍会显示选择器，应选择确实能进入所需系统的引导项。程序不会调整 BootOrder、安装引导器或关闭系统保护。厂商固件可能拒绝、忽略或缓存一次性启动请求。

## 安装与首次选择

1. 从同一版发布文件取得 `macOS.pkg` 和 `Windows.exe`，对照 SHA256SUMS 核验。两端为本地构建，未公证或使用发行证书签名。建议自行审阅源码并构建。Windows 升级前先卸载旧版。
2. macOS 打开安装包，允许后台运行。从菜单栏选择「选择 Windows 启动项」，核对编号、说明和指纹后授权保存。
3. Windows 运行安装程序并接受 UAC。从托盘选择「选择 macOS 启动项」，保存实际能引导 macOS 的选项。两端独立设置，无需复制配置文件。
4. 两端先用「检查启动状态」确认目标。首次测试先取消确认框，保存所有工作后再执行切换。系统可能要求自动化权限。右键可随时打开菜单。

保存时只记录所选 UEFI 设备路径的 SHA-256 指纹。编号变化时重新匹配。支持最多 128 个顺序项，缺失、禁用或格式不符的项不参与选择。若匹配结果缺失或不唯一，或 macOS 路由变化，请重新核对配置。系统更新也可能改变路径。指纹只识别路径，不验证目标文件内容。程序无法判断用户选择的路径最终会启动哪个操作系统。

目标已是首项时无需写变量。否则写一次性 BootNext 或 OCBtNext 并读回确认。已有启动任务时停止。关机后切换需手动开机。若重启被阻止，可在提示或检查状态时撤销本次服务记录且值仍一致的任务。退出应用、卸载或重启服务不会清除固件任务。操作期间避免同时运行其他启动工具。

## 蓝牙配对同步

### 1.6.0 首次设置

**无需查看、复制或输入同步码。** 两端分别启用一次后自动交换公钥。蓝牙同步可独立于启动配置使用。首次绑定只应在可信的两套系统和磁盘上进行。

1. 先在 Windows 安装 1.6.0。安装时可选择启用蓝牙同步，也可以稍后在托盘「蓝牙配对同步 → 启用、设置或停用」开启。在 Windows 完成设备配对，通过「查看同步状态」确认公钥已经发布。需要自动迁移改址设备时，在设置中另行勾选相应选项。
2. 最后在 macOS 配对，打开「蓝牙配对同步 → 立即同步」。按系统提示授权读取 MobileBluetooth 和 BluetoothLE。该操作涉及系统钥匙串中所有匹配的配对记录，可能包括其他用户的设备。若两端已有记录且 macOS 能正常使用设备，可直接同步。
3. 回 Windows 后服务会自动接收和校验。托盘可查看通道、匹配、更新、改址和跳过数量。若系统仍缓存旧密钥，可关闭再开启蓝牙，必要时完整重启。
4. 日常用 BootSwitch 确认重启或关机切换时，macOS 检查配对记录变化并自动发送。钥匙串记录变化时系统可能再次要求授权。若直接用启动菜单切换，请在 macOS 先点「立即同步」。取消重启不会撤回已发送的包。「立即重试」会重新应用当前版本的配对记录，请先确认 macOS 仍能连接。

**从 1.5 或更早版本升级**时，建议先在旧版两端停用并清除同步码，再卸载 Windows 旧版。两端都要升级并重新启用。新版使用全新密钥，不导入旧同步码或旧包。Windows 重新安装后需重新选择启动项。重装、清除密钥或更换控制器后如提示身份变化，请先核实原因，再在两端停用并按上述顺序重新启用。

### 传输与故障恢复

- Windows 先发布 NVRAM 公钥，同时尝试在 Windows ESP 的 `EFI/BootSwitch/windows.pub` 留一份公钥，供 macOS 看不到固件变量时发现对端。Windows 可能用 mountvol 临时分配空闲盘符，在操作结束后移除。
- 配对数据优先走 NVRAM。macOS 找不到公钥或写入、读回校验失败时，自动尝试 ESP。若本机写入成功但 Windows 看不到，macOS 在下次启动后的同步中检测到缺少接收回执时改走 ESP，可能需要多切换一次。备用通道不可用时仍会尝试固件。
- macOS 只检查内部物理磁盘的 FAT EFI 分区，必要时临时挂载，结束后尝试卸载自己挂载的分区。仅在唯一匹配的公钥目录中更新 `pairing.bin`，不修改 EFI 引导文件。多块系统盘有重复标记时会停止。两条通道均失败时请查看两端状态，必要时先停用同步再切换。
- ESP 只用于蓝牙交换。设置一次性启动项仍需要可用的固件变量。

### 改址与匹配边界

同地址记录优先。若目标地址在 Windows 中没有配对，程序可按设备的 Remote IRK 在本控制器中查找原配对。两端均需唯一匹配，原地址不得仍在同步包中，目标不能被占用。检测到经典蓝牙共享地址、其他控制器共用旧记录、字段不符等冲突时会跳过。不会按设备名、型号、地址前缀或尾号猜测。此功能针对配对记录的身份地址变化，日常广播隐私地址轮换由系统蓝牙栈处理。

启用迁移后，服务会重命名 BTHPORT 下 Keys 和 Devices 的相应子项，更新地址与密钥并读回。写入错误会尝试逆序恢复。**这不是跨注册表项的原子事务**，断电、权限变化、系统缓存或驱动差异都可能造成部分更新。若出现恢复失败，请停用同步并检查 Windows 配对。IRK 同时变化、缺失或重复时，无法可靠确认身份，需要手动处理。某些设备还依赖系统维护的其他缓存或本地身份，不能保证所有型号回连。

经典蓝牙使用 Link Key。BLE 使用 Remote Encryption 的 LTK、KeyLength、EDIV、ERand 和可选的 Remote IRK。EDIV 与 ERand 按小端整数解析，两者同时缺省时按零处理。Remote IRK 字节反序后对应 Windows IRK。不会写控制器 MasterIRK。参考 [BLE 配对字段实例](https://github.com/digitalbirdo/BT-LinkkeySync/issues/12) 和 [Windows RegRenameKey](https://learn.microsoft.com/windows/win32/api/winreg/nf-winreg-regrenamekey)。

### 存储与卸载

使用 P-256 ECDH、HKDF-SHA256 和 AES-256-GCM。两端只交换公钥，私钥保存在本系统。NVRAM 使用 Apple 命名空间中的 BootSwitchWin4、BootSwitchMac4 和 BootSwitchAck4，分别存公钥、带发送方公钥的加密包和接收摘要。未变化的内容跳过重复写入。最多 24 条记录，含公钥的包最多 1089 字节，纯 BLE 最多 19 条。系统时间回拨后请校准时间再重新发送。详见 [SECURITY.md](SECURITY.md)。

卸载前先在 macOS 和 Windows 的蓝牙菜单依次停用并清除绑定。停用不会回滚已导入的配对或已完成的改址。Windows 从已安装的应用中卸载。macOS 执行以下命令。

```sh
sudo "/Library/Application Support/BootSwitch/uninstall"
```

## 构建与测试

在 macOS 安装 Swift 命令行工具、pkgbuild、zip 和 .NET 10 SDK。Windows 发布需要还原 NuGet 包。源码包根目录执行以下命令。

```sh
bash Tests/run.sh
bash Tests/xpc.sh
bash Installer/mac.sh
bash Installer/windows.sh
bash Installer/source.sh
(cd Release && shasum -a 256 Windows.exe macOS.pkg BootSwitch-1.6.0-source.zip > SHA256SUMS)
```

第一组测试生成合成 UEFI 与蓝牙样本，跨 Swift 和 C# 验证密钥协商、加密解密、公钥绑定、回退和模拟 ESP 读写。XPC 测试需登录的 macOS 图形会话，临时注册仅允许枚举的用户服务，退出时移除。测试不写真实固件或配对数据。发布时请附同版本完整源码、LICENSE 和随运行时提供的第三方声明。请勿上传开发目录、真实固件或钥匙串导出。

欢迎提交带合成样本和回归测试的修改。提交问题时请说明系统版本、引导方式、设备类别、操作步骤与脱敏结果。遵循 [GNU GPL v3.0 only](LICENSE)，不提供任何担保。
