# BootSwitch 1.5.0

macOS 菜单栏和 Windows 托盘里的双系统切换工具。可以正常重启到另一系统，也可以关机后手动开机。选装的蓝牙同步功能将经典蓝牙和 BLE 配对记录从 macOS 发送到 Windows。

<img src="docs/images/macos-menu.png" alt="BootSwitch 的 macOS 菜单，包含重启、关机后切换、启动项选择和蓝牙配对同步" width="320">

**实验性版本。** 适合在同一台 Intel x86-64 电脑上使用 macOS 13+ 和 Windows x64 的用户。启动项由用户在本机选择，源码和安装包不预置特定电脑的地址或启动路径。已完成模拟测试和一台 OpenCore 机器上的只读枚举，跨系统切换、Windows 注册表迁移和外设回连仍需实机验证。请先准备可用的启动菜单、恢复途径和有线键鼠。

## 兼容范围

| 功能 | 使用条件 |
|---|---|
| 切换系统 | 两端固件能读写 UEFI 变量，所选目标是 BootOrder 中可独立启动的活动 Boot#### 项 |
| macOS 变量路由 | 支持标准 UEFI 和 OpenCore 的 OCBt 路由。发现 OCBtOrder 时要求对应别名一致 |
| 蓝牙同步 | 同一蓝牙控制器，两端共享可读写的 Apple 命名空间 NVRAM。macOS 系统钥匙串和 Windows BTHPORT 需有相应配对记录 |
| 改址 BLE | Windows 10 及以上，可选实验功能。要求配对前后有相同且唯一的非零 Remote IRK、相同地址类型，且无注册表冲突 |

不支持 Legacy BIOS、Apple Silicon、仅存在于引导器内部菜单的单独系统项。若 OpenCore 自己仍会显示选择器，应选择确实能进入所需系统的引导项。程序不会调整 BootOrder、挂载 EFI、安装引导器或关闭系统保护。厂商固件可能拒绝、忽略或缓存一次性启动请求。

## 安装与首次选择

1. 从同一版发布文件取得 `macOS.pkg` 和 `Windows.exe`，对照 SHA256SUMS 核验。两端为本地构建，未公证或使用发行证书签名。建议自行审阅源码并构建。Windows 升级前先卸载旧版。
2. macOS 打开安装包，允许后台运行。从菜单栏选择「选择 Windows 启动项」，核对编号、说明和指纹后授权保存。
3. Windows 运行安装程序并接受 UAC。从托盘选择「选择 macOS 启动项」，保存实际能引导 macOS 的选项。两端独立设置，无需复制配置文件。
4. 两端先用「检查启动状态」确认目标。首次测试先取消确认框，保存所有工作后再执行切换。系统可能要求自动化权限。右键可随时打开菜单。

保存时只记录所选 UEFI 设备路径的 SHA-256 指纹。编号变化时重新匹配。支持最多 128 个顺序项，缺失、禁用或格式不符的项不参与选择。若匹配结果缺失或不唯一，或 macOS 路由变化，请重新核对配置。系统更新也可能改变路径。指纹只识别路径，不验证目标文件内容。程序无法判断用户选择的路径最终会启动哪个操作系统。

目标已是首项时无需写变量。否则写一次性 BootNext 或 OCBtNext 并读回确认。已有启动任务时停止。关机后切换需手动开机。若重启被阻止，可在提示或检查状态时撤销本次服务记录且值仍一致的任务。退出应用、卸载或重启服务不会清除固件任务。操作期间避免同时运行其他启动工具。

## 蓝牙配对同步

同步默认关闭，可独立于启动配置使用。使用 1.4 或更早版本的用户需要两端升级并重新配置同步码。旧版加密包无法直接导入。建议升级前在旧版两端停用并清除同步码。

1. 先在 Windows 配对，最后在 macOS 配对。若两端已有记录且 macOS 仍能连接，无需主动重新配对。
2. macOS 选择「蓝牙配对同步」→「立即同步并查看同步码」，按系统提示授权读取 MobileBluetooth 和 BluetoothLE。该操作涉及系统钥匙串中所有匹配的配对记录，可能包括其他用户的设备。请勿分享同步码。
3. 进入 Windows，在「蓝牙配对同步」→「设置同步码或停用」中输入 32 位同步码。需要自动识别改址设备时，勾选「自动迁移唯一匹配 IRK 的改址 BLE 设备」。Windows 仅接受配置时绑定的控制器。
4. 查看同步状态中的匹配、更新、改址和跳过数量。若 Windows 缓存旧密钥，可关闭再开启蓝牙，必要时完整重启。两端均验证回连后即可日常使用。

启用后，macOS 在确认重启或关机切换时检测钥匙串修改时间，变更时可能需要再次授权。Windows 服务启动时自动检查。手动使用引导菜单前请先在 macOS 立即同步。发送与设置启动任务独立，取消重启不会撤回已发送的加密包。发送失败可停用同步后再切换。若只在 Windows 重新配对，已处理过的相同版本不会自动覆盖变化。仅在确认 macOS 仍能连接时使用「立即重试」，它会重新应用当前同步包。

### 改址与匹配边界

同地址记录优先。若目标地址在 Windows 中没有配对，程序可按设备的 Remote IRK 在本控制器中查找原配对。两端均需唯一匹配，原地址不得仍在同步包中，目标不能被占用。检测到经典蓝牙共享地址、其他控制器共用旧记录、字段不符等冲突时会跳过。不会按设备名、型号、地址前缀或尾号猜测。此功能针对配对记录的身份地址变化，日常广播隐私地址轮换由系统蓝牙栈处理。

启用迁移后，服务会重命名 BTHPORT 下 Keys 和 Devices 的相应子项，更新地址与密钥并读回。写入错误会尝试逆序恢复。**这不是跨注册表项的原子事务**，断电、权限变化、系统缓存或驱动差异都可能造成部分更新。若出现恢复失败，请停用同步并检查 Windows 配对。IRK 同时变化、缺失或重复时，无法可靠确认身份，需要手动处理。某些设备还依赖系统维护的其他缓存或本地身份，不能保证所有型号回连。

经典蓝牙使用 Link Key。BLE 使用 Remote Encryption 的 LTK、KeyLength、EDIV、ERand 和可选的 Remote IRK。EDIV 与 ERand 按小端整数解析，两者同时缺省时按零处理。Remote IRK 字节反序后对应 Windows IRK。不会写控制器 MasterIRK。参考 [BLE 配对字段实例](https://github.com/digitalbirdo/BT-LinkkeySync/issues/12) 和 [Windows RegRenameKey](https://learn.microsoft.com/windows/win32/api/winreg/nf-winreg-regrenamekey)。

### 存储与卸载

同步包使用 AES-128-GCM，包含控制器地址、设备地址、密钥和毫秒时间戳。密文缓存在用户偏好及 NVRAM 的 BootSwitchBT 中，未变化时不重复写固件。最多 24 条记录且密文包不超过 1024 字节，纯 BLE 最多 19 条。同步码保存在 macOS 钥匙串和 Windows 受限注册表中。系统时间回拨后请校准时间再重新发送。详见 [SECURITY.md](SECURITY.md)。

卸载前先在 Windows 和 macOS 的蓝牙菜单依次停用并清除同步码。停用不会回滚已导入的配对或已完成的改址。Windows 从已安装的应用中卸载。macOS 执行以下命令。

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
(cd Release && shasum -a 256 Windows.exe macOS.pkg BootSwitch-1.5.0-source.zip > SHA256SUMS)
```

第一组测试生成合成 UEFI 与蓝牙样本，跨 Swift 和 C# 验证。XPC 测试需登录的 macOS 图形会话，临时注册仅允许枚举的用户服务，退出时移除。测试不写真实固件或配对数据。发布时请附同版本完整源码、LICENSE 和随运行时提供的第三方声明。请勿上传开发目录、真实固件或钥匙串导出。

欢迎提交带合成样本和回归测试的修改。提交问题时请说明系统版本、引导方式、设备类别、操作步骤与脱敏结果。遵循 [GNU GPL v3.0 only](LICENSE)，不提供任何担保。
