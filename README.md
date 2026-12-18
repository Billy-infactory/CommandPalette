# 命令面板 · Command Palette

![Version](https://img.shields.io/badge/version-1.10.0-6f4ea9)
![Platform](https://img.shields.io/badge/platform-Windows%2010%20%2F%2011-blue)
![License](https://img.shields.io/badge/license-MIT-green)

一款面向 Windows 的轻量级桌面辅助工具，将常用的命令面板、窗口置顶、定时任务管理器以及查找鼠标集成到一个便携式 EXE 中。

项目使用 C#、WPF 和 Windows 原生 API 编写。图标已经嵌入程序，下载可执行文件即可使用，无需安装额外的应用组件。

## 下载与运行

- 前往 [GitHub Releases](https://github.com/Billy-infactory/CommandPalette/releases/latest) 下载 CommandPalette-1.10.exe（[当前仓库内的 EXE](dist/CommandPalette-1.10.exe)），适用于安装有 .NET Framework 4.8 的 Windows 10/11。
- 双击运行后，程序驻留在任务栏右侧的通知区域。若图标被折叠，点击小三角箭头即可找到。
- 双击托盘图标打开设置。右键菜单可打开命令面板、设置、定时任务管理器或退出。
- 更新时，从托盘退出旧版本，再运行新版本。设置默认保留在当前 Windows 用户目录中。
- 可在设置中启用登录时运行。也可以执行 `CommandPalette.exe --settings` 直接打开设置。

## 默认快捷键

| 功能 | 操作 |
| --- | --- |
| 唤出命令面板 | **Alt + Space** |
| 选择候选结果 | ↑ / ↓ |
| 执行、打开或复制结果 | Enter / 双击结果 |
| 收起命令面板 | Esc |
| 切换当前窗口置顶 | **Ctrl + Shift + P** |
| 查找鼠标 | 快速按两次同一个左 Ctrl 或右 Ctrl |
| 退出鼠标聚光 | 任意键 |

命令面板与窗口置顶快捷键分别支持在设置中重新绑定。如果命令面板默认快捷键被其他软件占用，会尝试使用可用的备用组合，优先 Ctrl + Alt + Space。默认组合释放后会自动接回。

## 功能概览

### 1. 命令面板

按 Alt + Space 唤出搜索框。输入内容后，程序同时推荐应用、本地文件和文件夹、计算、翻译及 PowerShell 操作，并根据输入特征调整排序。

| 示例输入 | 结果 |
| --- | --- |
| `记事本` / `notepad` | 搜索并打开应用 |
| `? 报告` | 查找已索引的本地文件和目录 |
| `C:\Windows` | 打开本地路径 |
| `6+2` / `6x2` | 自动识别算式并计算 |
| `= (5 + 3) * 2` | 指定计算模式 |
| `tr hello world` / `译 你好` | 指定在线翻译 |
| `> Get-Date` | 预览并执行 PowerShell 命令 |

支持应用启动、索引目录自定义、计算结果复制、在线翻译及命令预览确认。详细操作见 [功能与使用说明](docs/USER_GUIDE.md)。

### 2. 窗口置顶

激活目标窗口并按 Ctrl + Shift + P。置顶期间窗口外侧显示 Windows 当前系统强调色的边框，切换状态时播放系统提示音。再次按快捷键可解除置顶。

### 3. 定时任务管理器

从设置左侧或托盘右键打开「定时任务管理器」。支持搜索当前会话中有主窗口的应用，立即关闭、定时关闭、挂起和恢复选中的进程，以及安排定时关机或系统休眠。待执行任务可取消。

### 4. 查找鼠标

快速按两次同一个 Ctrl，屏幕逐渐变暗，较亮的无白边聚光圆收拢至鼠标指针并实时跟随。任意按键触发反向动画。完整进入和退出各约 0.5 秒，均先快后慢。优先由 Direct3D 11 和 Windows DirectComposition 实现硬件加速，必要时回退至 WPF 绘制。

## 从源码构建

环境要求为 Windows、.NET Framework 4.8 以及 Windows PowerShell 5.1。使用系统自带的 .NET Framework C# 编译器即可，无需 NuGet、Visual Studio 或下载额外依赖包。

在仓库根目录打开 PowerShell，执行：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\src\Build.ps1
```

生成的单文件程序位于 `src/bin/CommandPalette.exe`。脚本会生成并嵌入托盘图标和应用清单。

## 仓库结构

```text
.
├── README.md
├── LICENSE
├── .gitignore
├── .gitattributes
├── CHANGELOG.md
├── docs/
│   └── USER_GUIDE.md
├── src/
│   ├── Build.ps1
│   ├── CommandPalette.manifest
│   └── *.cs
└── dist/
    ├── CommandPalette-1.10.exe
    └── SHA256SUMS.txt
```

`src/` 保存完整源码，`dist/` 保存本版本便携式程序及 SHA-256 校验值。可通过 PowerShell 的 `Get-FileHash -Algorithm SHA256 .\dist\CommandPalette-1.10.exe` 核对下载文件。

## 隐私与依赖

本地搜索、计算、窗口置顶、任务管理和鼠标聚光在本机运行。在线翻译使用 MyMemory API，确认翻译时会向该服务发送原文和语言设置。请勿将敏感内容提交至在线翻译服务。应用设置位于 `%LOCALAPPDATA%\CommandPalette\settings.json`。

## 贡献与许可证

欢迎通过 GitHub Issues 反馈问题或提出功能建议，也欢迎提交 Pull Request。请附上 Windows 版本、使用的程序版本和复现步骤。

本项目采用 [MIT License](LICENSE)。允许使用、修改和分发，保留原版权及许可声明即可。命令面板是独立项目，未集成 Microsoft PowerToys 的源码。
