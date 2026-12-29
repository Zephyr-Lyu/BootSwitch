using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.ServiceProcess;
using Microsoft.Win32;

static class Program
{
    public const string Name = "DualBootSwitch";
    public static readonly string[] Verbs = ["inspect","prepare","pending","keep","undo","btStatus","btRetry"];
    static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Name);
    static readonly string Exe = Path.Combine(Folder,"BootSwitch.exe");
    public static bool Installed(string? path)=>string.Equals(path,Exe,StringComparison.OrdinalIgnoreCase);
    const string RunKey=@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    const string UninstallKey=@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\DualBootSwitch";

    [STAThread]
    static void Main(string[] args)
    {
        try {
            if (args is ["--service"] && !Environment.UserInteractive && Installed(Environment.ProcessPath)) {
                ServiceBase.Run(new BootService()); return;
            }
            ApplicationConfiguration.Initialize();
            if (args is ["--install"] or ["--uninstall"] || (args is ["--bluetooth"] or ["--select"] && Installed(Environment.ProcessPath))) {
                using var id=WindowsIdentity.GetCurrent();
                if(!new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator)) {
                    Elevate(args[0]); return;
                }
                if(args[0]=="--select") SelectBoot();
                else if(args[0]=="--bluetooth") { if(!BluetoothSync.Configure()) Environment.ExitCode=2; } else if(args[0]=="--install") Install(); else Remove();
                return;
            }
            if (!Installed(Environment.ProcessPath)) {
                if(MessageBox.Show("安装双系统切换服务并启用登录自启动？",Name,MessageBoxButtons.OKCancel)!=DialogResult.OK) return;
                if(Elevate("--install")==0 && File.Exists(Exe)) Process.Start(Exe);
                return;
            }
            using var mutex=new Mutex(true,@"Local\DualBootSwitch.Tray",out bool first);
            if(!first) return;
            using var form=new Tray();
            Application.Run(form);
        } catch(Exception e) { MessageBox.Show(e.Message,Name); Environment.ExitCode=1; }
    }
    public static int Elevate(string arg) {
        using var child=Process.Start(new ProcessStartInfo(Environment.ProcessPath!,arg){UseShellExecute=true,Verb="runas"})!;
        child.WaitForExit();
        return child.ExitCode;
    }
    static void Sc(params string[] args) {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"sc.exe")){UseShellExecute=false,CreateNoWindow=true};
        foreach(var arg in args) info.ArgumentList.Add(arg);
        using var p=Process.Start(info)!;
        p.WaitForExit();
        if(p.ExitCode!=0) throw new Win32Exception(p.ExitCode);
    }
    internal static string Selected() {
        using var config=Registry.LocalMachine.OpenSubKey(UninstallKey);
        return config?.GetValue("BootTarget") as string ?? throw new IOException("请先从托盘选择 macOS 启动项。");
    }
    static void SelectBoot()
    {
        Native.Enable("SeSystemEnvironmentPrivilege");
        byte[]? Read(string name)=>Native.Read(name);
        var entries=BootEntry.List(Read).Entries;
        if(entries.Count==0) throw new IOException("没有可选的 UEFI 启动项。");
        using var dialog=new Form { Text="选择 macOS 启动项",ClientSize=new(560,140),
            StartPosition=FormStartPosition.CenterScreen,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false };
        var picker=new ComboBox { Left=16,Top=44,Width=528,DropDownStyle=ComboBoxStyle.DropDownList };
        picker.Items.AddRange(entries.ToArray());
        var save=new Button { Left=430,Top=89,Width=114,Text="保存启动项",Enabled=false,DialogResult=DialogResult.OK };
        picker.SelectedIndexChanged+=(_,_)=>save.Enabled=picker.SelectedIndex>=0;
        dialog.Controls.AddRange([new Label { Left=16,Top=14,AutoSize=true,Text="请核对固件编号与路径指纹。仅保存目标，不会重启。" },picker,save]);
        if(dialog.ShowDialog()!=DialogResult.OK || picker.SelectedItem is not BootEntry item) return;
        var matches=BootEntry.List(Read).Entries.Where(e=>e.Digest==item.Digest).ToList();
        if(matches.Count!=1 || matches[0]!=item) throw new IOException("目标已变化或有重复路径。");
        using var config=Registry.LocalMachine.OpenSubKey(UninstallKey,true) ?? throw new IOException("安装信息缺失。");
        config.SetValue("BootTarget",item.Digest);
        MessageBox.Show("已保存 "+item,Name);
    }
    static void Install() {
        if(Directory.Exists(Folder)) throw new IOException("安装目录已存在，请先从已安装的应用中卸载旧版本。");
        Directory.CreateDirectory(Folder);
        File.Copy(Environment.ProcessPath!,Exe);
        using var key=Registry.LocalMachine.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName","双系统切换 BootSwitch");
        key.SetValue("UninstallString",$"\"{Exe}\" --uninstall");
        Sc("create",Name,"binPath=",$"\"{Exe}\" --service","start=","auto");
        if(MessageBox.Show("同时启用蓝牙自动同步？首次自动信任 macOS 公钥。会在 NVRAM 和系统 EFI 分区发布 Windows 公钥。可稍后在托盘开启。",Name,
            MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes)
            BluetoothSync.Enable(false);
        Sc("start",Name);
        using var run=Registry.LocalMachine.CreateSubKey(RunKey);
        run.SetValue(Name,$"\"{Exe}\"");
    }
    static void Remove() {
        if(MessageBox.Show("卸载双系统切换？不会修改启动项。",Name,MessageBoxButtons.YesNo)!=DialogResult.Yes) return;
        using var run=Registry.LocalMachine.CreateSubKey(RunKey);
        run.DeleteValue(Name,false);
        using(var svc = new ServiceController(Name)) {
            try {
                if(svc.Status!=ServiceControllerStatus.Stopped) {
                    svc.Stop();
                    svc.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(15));
                }
                Sc("delete",Name);
            } catch(InvalidOperationException ex) when(ex.InnerException is Win32Exception {NativeErrorCode:1060}) {}
        }
        foreach(var proc in Process.GetProcessesByName("BootSwitch")) {
            using(proc) {
                if(proc.Id!=Environment.ProcessId && !proc.HasExited && Installed(proc.MainModule?.FileName)) {
                    proc.Kill(); proc.WaitForExit(5000);
                }
            }
        }
        BluetoothSync.Clear();
        Registry.LocalMachine.DeleteSubKeyTree(UninstallKey,false);
        // Remove the running uninstaller after it releases its executable.
        var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"cmd.exe")){
            UseShellExecute=false,CreateNoWindow=true, WorkingDirectory=Environment.SystemDirectory,
            Arguments=$"/d /c ping.exe -n 3 127.0.0.1 >nul & del /q \"{Exe}\" & rmdir \"{Folder}\""
        };
        Process.Start(info);
    }

    public static async Task<string> Call(string action)
    {
        using var pipe=new NamedPipeClientStream(".",Name,PipeAccessRights.ReadWrite,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification,HandleInheritability.None);
        await pipe.ConnectAsync(4000);
        if(!Native.GetNamedPipeServerProcessId(pipe.SafePipeHandle,out var pid)) throw new IOException("无法验证服务。");
        using var server=Process.GetProcessById(pid);
        if(server.SessionId!=0) throw new IOException("服务身份不符。");
        await pipe.WriteAsync(new byte[]{checked((byte)Array.IndexOf(Verbs,action))});
        using var reader=new StreamReader(pipe);
        using var timeout=new CancellationTokenSource(action.StartsWith("bt") ? 45000 : 10000);
        var result=await reader.ReadLineAsync(timeout.Token) ?? throw new IOException("服务未响应，请检查启动状态。");
        if(result.StartsWith('!')) throw new IOException(result[1..]);
        return result;
    }
}

sealed class Tray : Form
{
    readonly NotifyIcon icon = new(){Text="切换到 macOS · 右键查看状态",Icon=MakeIcon(),Visible=true};
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr handle);

    static Icon MakeIcon()
    {
        using var bitmap=new Bitmap(64,64);
        using var g=Graphics.FromImage(bitmap);
        g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var bg=new SolidBrush(Color.FromArgb(0,101,199));
        g.FillEllipse(bg,1,1,62,62);
        using var pen=new Pen(Color.White,5){LineJoin=System.Drawing.Drawing2D.LineJoin.Round};
        g.DrawLines(pen,new Point[]{new(13,24),new(48,24),new(38,14)});
        g.DrawLines(pen,new Point[]{new(51,40),new(16,40),new(26,50)});
        var handle=bitmap.GetHicon();
        try { return (Icon)Icon.FromHandle(handle).Clone(); }
        finally { DestroyIcon(handle); }
    }

    bool busy, armed;
    readonly System.Windows.Forms.Timer watchdog = new(){Interval=45000};
    const string Prefs=@"Software\DualBootSwitch";
    static bool Option(string key) => Registry.GetValue(@"HKEY_CURRENT_USER\"+Prefs,key,0) is int value && value==1;
    readonly ContextMenuStrip menu=new();
    public Tray() {
        ShowInTaskbar=false;
        _=Handle;
        menu.Items.Add("当前系统 · Windows").Enabled=false;
        menu.Items.Add("重启到 macOS…",null,async (_,_)=>await Clicked(MouseButtons.Left));
        menu.Items.Add("关机后切换到 macOS…",null,async (_,_)=>await Clicked(MouseButtons.Left,true));
        menu.Items.Add("选择 macOS 启动项…",null,(_,_)=>{
            try { Program.Elevate("--select"); } catch(Exception e) { Notice(e.Message); }
        });
        menu.Items.Add("检查启动状态…",null,async (_,_)=>await Clicked(MouseButtons.Right));
        menu.Items.Add(new ToolStripSeparator());
        var settings=new ToolStripMenuItem("设置");
        menu.Items.Add(settings);
        foreach(var (name,key) in new[]{("左键直接打开确认框","direct"),("左键快捷操作使用关机切换","coldDirect"),("确认时显示启动详情","details"),("悬停时显示操作提示","hint")}) {
            var option=new ToolStripMenuItem(name){Checked=Option(key),CheckOnClick=true};
            option.CheckedChanged+=(_,_)=>{
                using var prefs=Registry.CurrentUser.CreateSubKey(Prefs);
                prefs.SetValue(key,option.Checked?1:0);
                RefreshHint();
            };
            settings.DropDownItems.Add(option);
        }
        var bt=new ToolStripMenuItem("蓝牙配对同步");
        bt.DropDownItems.Add("查看同步状态…",null,async (_,_)=>await Bluetooth("btStatus"));
        bt.DropDownItems.Add("立即重试…",null,async (_,_)=>await Bluetooth("btRetry"));
        bt.DropDownItems.Add("启用、设置或停用…",null,async (_,_)=>await Bluetooth("configure"));
        menu.Items.Add(bt);
        menu.Items.Add("关于双系统切换",null,(_,_)=>Notice("BootSwitch 1.6.0\n支持 UEFI 和 OpenCore 启动项。\n右键始终打开菜单。"));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出托盘",null,(_,_)=>Application.Exit());
        menu.Opening+=(_,e)=>e.Cancel=busy;
        icon.ContextMenuStrip=menu;
        RefreshHint();
        icon.MouseClick+=async (_,e)=>{
            if(e.Button!=MouseButtons.Left || busy) return;
            if(Option("direct")) await Clicked(MouseButtons.Left,Option("coldDirect"));
            else menu.Show(Cursor.Position);
        };
        watchdog.Tick+=async (_,_)=>await Check();
    }
    async Task Bluetooth(string action) {
        if(busy) return;
        busy=true;
        try {
            if(action=="configure") {
                if(Program.Elevate("--bluetooth")!=0) return;
                action="btRetry";
            }
            Notice(await Program.Call(action));
        } catch(Exception e) { Notice(e.Message); }
        finally { busy=false; }
    }
    void RefreshHint() {
        icon.Text=Option("hint") ? (Option("direct")?"左键切换到 macOS · 右键打开菜单":"点击打开双系统切换菜单") : "双系统切换";
    }
    protected override void SetVisibleCore(bool value)=>base.SetVisibleCore(false);
    protected override void Dispose(bool disposing) {
        if(disposing) { icon.Dispose(); menu.Dispose(); watchdog.Dispose(); }
        base.Dispose(disposing);
    }
    protected override void WndProc(ref Message m) {
        if(m.Msg==0x16 && m.WParam==IntPtr.Zero && armed) BeginInvoke(new Action(async ()=>await Check()));
        base.WndProc(ref m);
    }
    static void Notice(string text)=>MessageBox.Show(text,"双系统切换");
    async Task Check() {
        watchdog.Stop();
        if(!armed) { busy=false; return; }
        armed=false;
        try {
            if(await Program.Call("pending")!="armed") return;
            var undo=MessageBox.Show("若已取消关机或重启，下次开机仍将进入 macOS。\n是否撤销这次切换？","仍有一次性启动任务",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
            if(await Program.Call(undo?"undo":"keep")!="ok") Notice("启动项已变化，未修改其他任务。");
        } catch(Exception e) { Notice(e.Message); }
        finally { busy=false; }
    }
    async Task Clicked(MouseButtons button,bool powerOff=false) {
        if(busy) return;
        busy=true;
        try {
            if(button==MouseButtons.Right) {
                armed=await Program.Call("pending")=="armed";
                if(armed) await Check(); else Notice(await Program.Call("inspect"));
                return;
            }
            var info=Option("details") ? (await Program.Call("inspect"))+"\n\n" : "";
            var title=powerOff ? "确认关机，下次启动 macOS？" : "确认重启到 macOS？";
            var note=powerOff ? "请先保存工作。完全关机后需手动按电源键开机。\n\n本次不使用混合关机。部分设备仍可能有待机供电，默认启动顺序保持不变。" : "请先保存工作。本次切换不会更改默认系统。";
            if(button!=MouseButtons.Left || MessageBox.Show(info+note,title,MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK) return;
            Native.Enable("SeShutdownPrivilege");
            var state=await Program.Call("prepare");
            if(state is not ("armed" or "default")) throw new IOException("未确认启动目标。");
            armed=state=="armed";
            // Never combine the power-off request with hybrid shutdown or force flags.
            const uint EWX_POWEROFF=0x08, EWX_REBOOT=0x02;
            if(!Native.ExitWindowsEx(powerOff ? EWX_POWEROFF : EWX_REBOOT,0x80040001)) throw new Win32Exception();
            watchdog.Start();
        } catch(Exception e) {
            Notice(e.Message);
            if(armed) await Check();
        } finally { if(!watchdog.Enabled) busy=false; }
    }
}
