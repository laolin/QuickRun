# Quick Run

Quick Run 是一个常驻 Windows 系统托盘的脚本启动器。右键单击托盘图标，就能运行预先配置好的一次性脚本、管理常驻服务，或在独立终端中运行需要输入的交互式脚本。

Quick Run is a Windows system tray utility for launching preconfigured scripts. Right-click the tray icon to run one-off tasks, manage long-running services, or open interactive scripts in a separate terminal.

## 快速开始

1. 启动 `QuickRun.exe`，点击「打开配置」，编辑 `%USERPROFILE%\.quick-run\config.json`。首次使用可参考下方示例，将工作目录和命令改为自己的项目路径和脚本。
2. 保存后点击「重新加载」。右键单击托盘图标，按分组选择任务。一次性任务点一下就能运行，常驻服务可在子菜单中启动、停止或重启。
3. 左键单击托盘图标打开主窗口。按名称或短名搜索，按回车运行。选中任务查看实时输出，在「运行历史」中查看日志、耗时和退出码，或重新运行任务。

**关闭窗口**会隐藏到托盘，所有任务继续运行。**从托盘退出**时，只有设置了 `"keepAliveOnExit": true` 的常驻服务会继续运行并写入日志。再次启动 Quick Run 会自动接管这些服务。

## Quick start

1. Start `QuickRun.exe` and click **打开配置** (Open configuration) to edit `%USERPROFILE%\.quick-run\config.json`. Adapt the example below to your project directories and commands.
2. Save the file and click **重新加载** (Reload). Right-click the tray icon to find tasks by group. Click a one-off task to run it, or use a service’s submenu to start, stop, or restart it.
3. Left-click the tray icon to open the main window. Search by name or ID and press Enter to run a task. Select a task to see live output. Open **运行历史** (Run history) to review logs, durations, and exit codes or rerun a task.

**Closing the window** leaves all tasks running in the tray. **Exiting Quick Run** keeps only services with `"keepAliveOnExit": true` running and logging. Quick Run reconnects to them the next time it starts.

## 配置示例 / Example configuration

| 用法 / Use case | 配置 / Settings |
| --- | --- |
| 一次性任务 / One-off task | `"mode": "once"` |
| 常驻服务 / Long-running service | `"mode": "service"` |
| 交互式脚本 / Interactive script | `"mode": "once"` + `"interactive": true` |

```json
{
  "tasks": [
    {
      "id": "build",
      "name": "Build",
      "group": "Web",
      "cwd": "D:\\Projects\\Example\\web",
      "command": ".\\build.ps1",
      "mode": "once"
    },
    {
      "id": "dev",
      "name": "Dev server",
      "group": "Web",
      "cwd": "D:\\Projects\\Example\\web",
      "command": "npm.cmd run dev",
      "mode": "service",
      "keepAliveOnExit": true
    },
    {
      "id": "deploy",
      "name": "Deploy",
      "group": "API",
      "cwd": "D:\\Projects\\Example\\api",
      "command": ".\\deploy.ps1",
      "mode": "once",
      "interactive": true
    }
  ]
}
```

默认使用 PowerShell 7（`pwsh`），也可为单个任务设置 `"shell": "cmd"`。只运行可信命令。交互日志会保存终端回显的内容，请勿在命令或输出中包含密码。

Tasks use PowerShell 7 (`pwsh`) by default. Set `"shell": "cmd"` for a task that uses Command Prompt. Run only trusted commands. Interactive logs include text echoed by the terminal, so keep passwords out of commands and output.

## 从源码运行 / Run from source

在 Windows 上安装 .NET 10 SDK 后，在仓库根目录执行以下命令。

On Windows, install the .NET 10 SDK and run this command from the repository root.

```powershell
dotnet run --project src/QuickRun -c Release
```

## 文档 / Documentation

- [快速开始与试用手册 / User guide](docs/1-使用说明/01.01-快速开始.md)
- [技术路线 / Architecture](docs/2-开发规范和文档/01.01-技术路线.md)
- [路线图 / Roadmap](ROADMAP.md)
