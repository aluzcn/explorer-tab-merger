<div align="center">

<img src="assets/icon-preview.png" width="120" alt="TabMerger">

# TabMerger

**让 Windows 11 的资源管理器真正像浏览器一样工作。**

外部打开的文件夹不再另起窗口，而是并入已有窗口的新标签；关掉所有窗口再打开，标签原样回来。

[![Platform](https://img.shields.io/badge/Windows-11-0078D4)](https://www.microsoft.com/windows)
[![Runtime](https://img.shields.io/badge/.NET%20Framework-4.x-512BD4)](https://dotnet.microsoft.com/)
[![License](https://img.shields.io/badge/license-MIT-2F6FEB)](LICENSE)
[![Release](https://img.shields.io/badge/release-v0.2.0-2F6FEB)](../../releases/latest)

**中文** · [English](README.en.md)

</div>

---

## 效果

外部打开的四个文件夹，全部落进同一个窗口的标签：

<p align="center"><img src="docs/images/02-tabbar.png" width="720" alt="标签栏"></p>

预览窗格直接看文本、图片和 Markdown，不按空格、不弹窗：

<p align="center"><img src="docs/images/01-tabs.png" width="720" alt="预览窗格"></p>

## 这是什么

Windows 11 的资源管理器终于有了标签页，但它只解决了一半问题：

- 浏览器里点"在文件夹中显示"、命令行敲 `explorer.exe 路径`、别的软件唤起目录 —— **照样弹出一个新窗口**，标签页形同虚设；
- 手滑关掉窗口，**整组标签全没了**，只能一个个重新翻回去。

TabMerger 是一个常驻托盘的小工具（单个 exe，无安装包、不注入 explorer.exe），把这两件事补上。

## 功能

| 功能 | 说明 |
|---|---|
| **外部打开自动并标签** | 监听 shell 窗口创建，把新窗口的目标路径作为新标签并入已有窗口，再关掉那个多余的空窗口 |
| **静默导航** | 通过 Shell COM 的 `Navigate2` 直接跳转，不经过地址栏、没有逐字打字动画 |
| **会话恢复（Edge 式）** | 后台记录每个窗口的标签路径；全部关掉后重新打开资源管理器，自动还原到一个窗口里 |
| **零干预快速放行** | 当前只有一个窗口且没有历史会话时完全不介入，避免任何额外延迟 |
| **失败兜底** | COM 跳转失败自动回退到"键盘 + 地址栏输入"；再失败则关掉刚建的空标签并还原窗口 |
| **explorer 重启自愈** | 监听 `TaskbarCreated` 广播并定期兜底重注册 shell 钩子，资源管理器崩溃重启后仍能工作 |
| **预览栏增强（可选）** | 托盘菜单里勾选后，图片与 Markdown 可在预览窗格直接看，且能顶掉 WPS 抢注的坏处理器 |

## 快速开始

**懒得编译**：直接到 [Releases](../../releases/latest) 下载 `TabMerger-v0.2.0.zip`，解压双击 `TabMerger.exe` 就能用。

**想自己编译**：不需要安装 .NET SDK，用 Windows 自带的 `csc.exe` 即可。

```powershell
git clone https://github.com/aluzcn/explorer-tab-merger.git
cd explorer-tab-merger

# 1) 编译主程序（输出 bin\TabMerger.exe）
powershell -NoProfile -ExecutionPolicy Bypass -File .\build\build.ps1

# 2) 可选：编译预览栏处理器（输出 bin\TabMergerPreview.dll，必须与 exe 同目录）
powershell -NoProfile -ExecutionPolicy Bypass -File .\build\build-preview.ps1
```

双击 `bin\TabMerger.exe`，右下角出现托盘图标即生效。

> 图标是脚本画出来的，需要重新生成时跑 `.\build\make-icon.ps1`。

## 托盘菜单

| 菜单项 | 作用 |
|---|---|
| 开机自启 | 勾选即在「启动」文件夹创建快捷方式，取消即删除。跟随 exe 当前位置，换目录后运行一次会自动改指向 |
| 打开日志 | 用记事本打开 `merger.log` |
| 忘记当前会话 | 清空会话快照，下次打开资源管理器就是干净窗口 |
| 预览栏增强 | 只用 HKCU 注册自己的预览处理器，取消勾选即全部删除、恢复系统原状 |
| 退出 | 停止监听（本次），行为回到原生 |

## 命令行开关

便于脚本调用，也便于排查：

```
TabMerger.exe /autostart-on            开启开机自启
TabMerger.exe /autostart-off           关闭开机自启
TabMerger.exe /autostart-status        把当前状态写进 merger.log
TabMerger.exe /preview-on|off|status   预览接线
TabMerger.exe /refresh-f5              给所有已打开窗口各按一次 F5
```

## 预览栏增强

资源管理器预览窗格里直接看图片和 Markdown，不按空格、不弹窗。全部注册在 `HKCU\Software\Classes`，不需要管理员权限，取消勾选即清理干净。

- **图片**：默认**什么都不注册**，交给系统内置预览。只有当检测到 WPS 那个坏处理器（`{d7ac9243-…}`，指向 `pdfwspv.dll`，32 位，会让预览栏一直显示"此文件可能对您的计算机有害"）仍占着位置时，才用自带的 `TabMergerPreview.dll` 顶掉它；
- **Markdown**：`.md` / `.markdown` / `.mdown` 挂系统自带 TXT 预览器，直接显示正文；
- WPS 设置中心里关掉「图片预览」之后，它会把 HKLM 里的注册项自己删干净，这时系统内置预览正常工作，本程序自动让位（`WpsStoleIt()` 判断）。

注册结构：

```
CLSID\{8F3C2A17-64D5-4B9E-9C21-5E0A7B3D6F42}      ← 仅作 WPS 占用时的备胎
  AppID = {6d2b5079-2f0b-48dd-ab7f-97cec514d30b}   ← 系统 prevhost.exe
  AutomaticallyPreviewUntrustedFiles = 1
  InprocServer32 → mscoree.dll + Assembly/Class/CodeBase/RuntimeVersion
<被占用的扩展名或 ProgID>\ShellEx\{8895b1c6-…} = 上面的 CLSID
.md\ShellEx\{8895b1c6-…} = {1531d583-…}（系统 TXT 预览器）
```

**为什么不会被 WPS 覆盖回去**：WPS 写的是 `HKLM\Software\Classes`（需要管理员权限），HKCU 在合并视图里优先。程序每次启动只要开关还勾着就重新判断一遍（`PreviewFix.SyncIfEnabled()`），被抢回去会立刻顶掉。

## 实现要点

- **监听方式**：`RegisterShellHookWindow` + `RegisterWindowMessage("SHELLHOOK")`，只处理 `HSHELL_WINDOWCREATED`（`wParam = 1`）。不注入 explorer，不做窗口子类化。
- **消息宿主**：`NativeWindow` + `ApplicationContext`。早期版本用隐藏 `Form` 当宿主，会因"窗体从未显示"导致消息循环自行退出，程序静默死掉。
- **取新窗口路径**：`Shell.Application.Windows()` 的 `Count` / `Item(i)`，读 `HWND` + `LocationURL`。注意 `ShellWindows` 不支持 `QueryInterface` 到 `IEnumVARIANT`，必须索引访问。
- **新标签识别**：`Ctrl+T` 前后对比同一 `HWND` 下的标签数量，新增的那个视为新标签。
- **路径输入**：`SendInput` + `KEYEVENTF_UNICODE` 逐字符发送。`INPUT` 结构体必须按联合体定义（x64 下 40 字节），否则 `SendInput` 直接失败。**不要用剪贴板**——别的程序锁住剪贴板时 WinForms 会重试数秒，导致合并失败。
- **用户主动 `Ctrl+N` 的判定**：`GetAsyncKeyState` 检查 Ctrl 与 N 是否物理按下。不要用"前台是不是资源管理器"来判断，会把外部打开误杀。

## 踩过的坑

### 1. "此文件夹为空" 的唯一正确解法

用**键盘 F5**（可以向窗口投递 `WM_KEYDOWN VK_F5`，不需要窗口在前台）。

绝对不要用 Shell 的 `ShellItem.Refresh` —— 实测在本机会把本来正常的列表刷成空白，而且不会自愈，必须再手动按 F5 才能恢复。会话恢复时每个标签导航完会自动补一次 F5。

### 2. WPS 会把图片预览抢走

WPS 不只是把预览处理器塞进扩展名，它还把 `.jpg` 的默认 ProgID 改成 `WPS.PIC.jpg`，再在 **ProgID 层**写一份预览映射。ProgID 层的优先级高于扩展名，所以只在 `.jpg` 上覆盖是无效的——系统照样按 `WPS.PIC.jpg` 找到那个坏组件。**两层都要覆盖。**

### 3. 会话恢复不能覆盖"指定目录打开的窗口"

只对"空白新窗口"（主文件夹 / 此电脑）生效。浏览器指定了具体目录打开的窗口不能被劫持，否则你从浏览器点"在文件夹中显示"，会被还原成上次那一堆标签。

已失效的路径（目录不存在、NAS 离线）要自动跳过，否则会卡在死路径上。

## 已知限制

- **抢焦点**：合并时会把目标资源管理器窗口提到前台。
- **极短暂闪烁**：窗口由系统先创建，只能做到创建后立刻隐藏，做不到零闪烁。
- **特殊位置不处理**：此电脑、网络、搜索、`shell:` 位置保留原生行为。
- **提升权限的程序唤起文件夹时可能抓不到**。
- **Windows 大版本更新后**，标签相关的 COM/UI 行为可能变化，需要回归测试。
- 多窗口会话目前会被拍平成一个窗口的多标签（待改进）。

## 日志

`merger.log` 与 exe 同目录，超过 2 MB 自动清空。正常一次合并长这样：

```
+ queued 0x1F0252                检测到新窗口，立即隐藏
--- process 0x1F0252
hidden immediately
url = file:///C:/Users/<you>/Downloads     拿到目标路径
merge [C:\Users\<you>\Downloads] into 0x40874
activate = True
tabs before = 5
new tab found, navigate2 silently
silent navigate result = True    跳转并校验成功
closed hidden duplicate window
```

`only window, fast pass` 表示只有一个窗口、程序主动让路，属于正常情况。

## 免责声明

本项目会操作 shell 窗口钩子、向窗口发送按键、可选地向 `HKCU` 写注册表项。代码全部开源可审阅，但**使用风险自负**：不同 Windows 版本、不同第三方外壳增强软件（如各种开始菜单/任务栏替换工具）下表现可能不同。请先在非关键环境试跑，随时可以通过托盘菜单退出，行为立即回到原生。

不使用启动项以外的持久化：自启只有一个「启动」文件夹里的快捷方式，可以在 `shell:startup` 里直接删掉。

## License

[MIT](LICENSE)
