# 基于雷神笔记本原厂控制中心ControlCenter改进的轻量化控制中心Thunderobot Precision Console

面向雷神（Thunderobot / 广达 Quanta 模具）游戏本的超轻量、现代化原生 WPF 硬件控制中心，灵感源自开源项目 G-Helper。

纯原生 `.NET Framework 4.8`（Windows 10/11 系统自带，无需额外安装运行库），编译产物仅约 **50 KB**，**零 WebView2 进程、零广告、零后台多余服务**，直接对接主板原厂 ACPI WMI（`root\wmi` → `RW_GMWMI`）与 `nvml.dll`。

<p align="center">
  <img src="docs/preview.png" alt="Thunderobot Precision Console 实机界面预览" width="420" />
</p>

> 实机运行效果（i9-13900HX + RTX 5070 Ti Laptop GPU）：双通道实时温度与波形、精确风扇 RPM、功耗模式一键切换、键盘背光直调与内联 5 点拖拽温控曲线。

---

## 快速下载（推荐）

无需自己编译，直接前往本仓库右侧 **[Releases](https://github.com/zhaoqiu1008-cyber/ThunderobotConsole/releases)** 下载最新版 `ThunderobotConsole-v1.0.0-win-x64.zip`：
1. 解压到任意固定目录（确保 `ThunderobotConsole.exe` 和 `ThunderobotConsole.exe.config` 在同一目录）；
2. 双击 `ThunderobotConsole.exe` 即可运行（支持 `/tray` 参数开机静默驻留托盘）。

---

## 为什么做这个项目？

原厂控制中心（`ControlCenter`）在日常使用中常遇到几个痛点：
- 界面体积大、视觉陈旧，开机或唤醒容易弹出占屏窗口；
- 后台定时调用 `nvml.dll` 时缺少 `.NET 4.x` 损坏状态异常保护，遇到显卡驱动重置或休眠唤醒容易触发 `0xc0000005` 闪退；
- 程序意外退出后，自定义风扇转速可能卡死在退出前的档位；
- 自带的旧内核驱动在启用 Secure Boot 的 Windows 11 上会频繁在系统日志刷签名校验失败（Event 7000 / CodeIntegrity 3004）。

**Thunderobot Precision Console** 针对上述问题做了彻底重构：

| 对比项 | 原厂 ControlCenter | Thunderobot Precision Console |
| :--- | :--- | :--- |
| **体积与依赖** | 数十 MB + 多个辅助程序/驱动 | 单文件约 **50 KB**（纯 .NET 4.8 WPF） |
| **窗口形态** | 大窗口固定面板 | **468px 紧凑冷石墨灰悬浮面板**，贴右下角托盘呼出 |
| **关闭 / 托盘逻辑** | 易误关或反复弹窗 | 点 `×` / `Alt+F4` 缩回托盘；托盘右键 **离开** 才真退出 |
| **防 `nvml.dll` 闪退** | 无 CSE 保护 | `[HandleProcessCorruptedStateExceptions]` + `App.config` 双重免疫 + 句柄自动重连 |
| **风扇退出安全** | 异常退出易卡死转速 | 退出时自动下发 `0xFF` 交还主板 EC 自动控温 |
| **实时监控** | 静态圆环 + 装饰雷达图 | CPU/GPU 双通道 **实时滚动温度折线** + 等宽数字 + 精确 RPM/功耗 |

---

## 核心功能

- **精密双通道实时遥测**：
  - CPU 实时频率（GHz）、占用率、核心拓扑、EC 温度与 CPU 风扇 RPM；
  - NVIDIA GPU 型号、核心频率、占用率、实时功耗（W）、温度与 GPU 风扇 RPM；
  - 双通道实时滚动温度走势波形，内存容量/频率及 C 盘剩余空间。
- **性能模式一键切换（办公 / 游戏 / 狂暴）**：
  - 同步下发主板 WMI 模式码（`0xFB00 / 0x300`）与对应的 Windows 电源方案（自动兼容原厂电源方案 GUID 与标准 Windows 回退方案）；
  - 系统托盘圆环图标自动随模式变色（办公冰青 / 游戏靛蓝 / 狂暴琥珀），右键菜单也可快捷切换。
- **键盘背光控制**：
  - 5 档亮度滑块（0%～100%）与 4 档色温快捷圆点，直接通过 WMI（`0xFB00 / 0x100`）写入。
- **交互式自定义温控曲线**：
  - 内联展开 5 点拖拽式曲线编辑器，独立配置 CPU / GPU 风扇曲线；
  - 采用线性插值 + 2% 滞回控制，比传统 10°C 跳档更平顺；配置自动持久化至 `%LOCALAPPDATA%\ThunderobotConsole\settings.xml`；
  - 切回自动或退出程序时，自动向 EC 下发 `SetFanControlStatus(0)` + `0xFF` 交还主板自动温控。
- **单实例 + 静默托盘启动**：
  - 支持 `/tray`（或 `--tray`）参数开机静默驻留托盘不弹窗；重复打开自动唤醒已有实例。

---

## 适用机型与底层协议说明

本项目已在 广达（Quanta）代工的雷神游戏本猎刃16（i9-13900HX + RTX 5070 Ti Laptop GPU，Windows 11）上实测通过。只要你的设备存在 WMI 类 `root\wmi` → `RW_GMWMI`（32 字节 `BufferBytes`），即可兼容：

| 功能 | WMI 命令 (`a0` / `a1`) | 参数 / 返回值说明 |
| :--- | :--- | :--- |
| 读取温度与双风扇 RPM | `0xFA00` / `0x200` | 返回 `a2`=CPU°C, `a3`=GPU°C, `a4`=CPU RPM, `a5`=GPU RPM |
| 切换性能模式 | `0xFB00` / `0x300` | `a2`: `0`=狂暴, `1`=游戏, `2`=办公 |
| 自定义风扇开关 | `0xFB00` / `0x206` | `a2`: `1`=启用自定义, `0`=交还自动 |
| 写入自定义风扇转速 | `0xFB00` / `0x205` | `a2`=CPU%, `a3`=GPU%, `a4`=SYS%（全传 `0xFF` 恢复 EC 自动） |
| 键盘背光控制 | `0xFB00` / `0x100` | `a2=6`, `a3=(mode<<28)\|(brightness<<24)\|RGB` |

---

## 编译与运行

### 环境要求
- Windows 10 / 11 (x64)，系统自带 `.NET Framework 4.8`
- 编译需要 Visual Studio 2019 / 2022 或 Visual Studio Build Tools（含 MSBuild）

### 一键编译
```powershell
.\build.ps1
```
编译产物位于 `bin\Release\`：
- `ThunderobotConsole.exe`
- `ThunderobotConsole.exe.config`（**务必与 `.exe` 放在同一目录**，用于启用 `.NET 4.x` 损坏状态异常保护）

### 常用运行方式
```powershell
# 正常启动（在屏幕右下角弹出控制面板）
.\ThunderobotConsole.exe

# 静默启动（直接驻留右下角托盘，不弹窗口，适合开机自启）
.\ThunderobotConsole.exe /tray
```

### 配置开机静默自启（可选）
将 `ThunderobotConsole.exe` 和 `ThunderobotConsole.exe.config` 复制到固定目录（例如 `%LOCALAPPDATA%\Programs\ThunderobotConsole\`）后，在 PowerShell 中执行：
```powershell
$exe = "$env:LOCALAPPDATA\Programs\ThunderobotConsole\ThunderobotConsole.exe"
Set-ItemProperty -Path 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run' -Name 'ThunderobotConsole' -Value "`"$exe`" /tray"
```

> **防冲突提醒**：若准备长期用本项目接管控制中心（尤其是启用自定义风扇曲线），建议先在管理员 PowerShell 中禁用原厂自启任务，避免两套程序同时争抢 EC 风扇控制权：
> ```powershell
> Disable-ScheduledTask -TaskPath '\ControlCenter\' -TaskName 'ControlCenter'
> Stop-Process -Name 'ControlCenterDaemon','ControlCenter' -Force -ErrorAction SilentlyContinue
> ```

---

## 项目结构

```text
ThunderobotConsole/
├── ThunderobotConsole.csproj       # WPF (.NET 4.8 x64) 工程配置
├── App.config                      # 启用 legacyCorruptedStateExceptionsPolicy 防崩溃
├── App.xaml / App.xaml.cs          # 单实例互斥、动态变色托盘图标、退出安全清理
├── MainWindow.xaml / .xaml.cs      # Precision 冷石墨灰控制台界面与交互式风扇曲线画布
├── Hardware/
│   ├── QuantaWmiClient.cs          # root\wmi -> RW_GMWMI 32 字节协议封装
│   ├── PowerPlanService.cs         # Windows 电源方案同步与标准方案回退
│   ├── NvmlService.cs              # 免疫 CSE 崩溃的 nvml.dll 封装与句柄自动恢复
│   └── SystemTelemetryService.cs   # CPU 频率/占用、内存频率/用量与磁盘空间读取
├── Models/
│   └── AppSettings.cs              # 本地 XML 配置持久化与线性插值温控算法
├── build.ps1                       # 一键编译脚本
├── LICENSE                         # MIT 许可证
└── README.md
```

---

## 免责声明与许可

- 本项目为社区/个人开源工具，与雷神（Thunderobot）及广达（Quanta）官方无隶属关系。
- 涉及 EC 温控和功耗切换功能，请先确认你的机型支持 `RW_GMWMI`，并在首次使用时观察风扇转速响应。
- 本项目基于 [MIT License](LICENSE) 开源。
