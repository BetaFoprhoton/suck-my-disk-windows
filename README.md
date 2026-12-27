# SuckMyDisk Windows

Windows 上的只读磁盘空间分析工具。按文件夹或整卷扫描，查看大文件、项目产物、开发缓存和模型占用。程序不会移动或删除扫描对象。

**[下载 Windows x64 便携版](https://github.com/Arukasaeled/suck-my-disk-windows/releases/latest/download/SuckMyDisk-Windows-x64.zip)** · [版本说明](https://github.com/Arukasaeled/suck-my-disk-windows/releases) · [反馈 Windows 问题](https://github.com/Arukasaeled/suck-my-disk-windows/issues)

本项目从 [kadaliao/suck-my-disk](https://github.com/kadaliao/suck-my-disk) 派生，Windows 版采用 C# 和 WPF 独立实现与维护。macOS 用户请前往上游仓库。

## 直接运行（Windows x64）

解压 `SuckMyDisk-Windows-x64.zip`，双击 `SuckMyDisk.Windows.exe`。发布包自带 .NET 运行时，首次启动时会将 WPF 原生组件提取到当前用户可写的临时目录。无需安装 SDK 或以管理员身份运行。

启动后不会自动扫描。建议先在“概览”选择一个文件夹，点击“开始扫描”。“全盘扫描”会扫描右上角所选的整个卷。按 Esc 可以取消扫描，已读取的部分结果可以继续查看，取消不会写入时间线。

## 目前包含

- WPF 浅色侧栏界面：选择本地固定/可移动磁盘上的具体文件夹后手动扫描；支持取消、按类别筛选、按名称/路径搜索、按大小排序、双击或按钮在资源管理器中定位。界面信息架构参考上游 macOS 版本，Windows 版保留独立实现。
- 侧栏的“全盘”按钮允许明确选择一个固定/可移动卷，执行只读的全卷扫描并显示直接子项的分层空间地图。双击目录可继续进入，双击文件可在资源管理器中查看。它使用逻辑文件大小，不能代表 NTFS 实际分配量。
- “时间线”保存成功全盘扫描的每日快照，显示类别堆叠柱、扫描逻辑大小和卷可用空间变化。每个卷每天最多一条记录，数据保存在 %LOCALAPPDATA%\\SuckMyDisk.Windows\\space-timeline.json。它是手动采样，不是 macOS FSEvents 实时索引。
- 扫描结果展示扫描到的文件数、逻辑字节总量、识别结果、跳过项目数，以及候选项的路径/更新时间/说明。
- 候选类型：单个大文件（≥512 MiB）、项目目录中的常见依赖或构建目录、直接选择的 `bin`/`obj` 等项目输出目录、少数明确命名的开发缓存与模型目录、同目录下按编号命名的疑似渲染帧序列。
- 识别只是名称/路径启发式，不等于“可安全清理”。程序只读取目录项及文件元数据，不读取文件内容；此版本不移动、不删除任何内容，也不自动选中候选项。

## 保护边界与限制

- 普通“开始扫描”只扫描用户显式选定的一个本地文件夹，继续拒绝整盘根。侧栏“全盘”是单独的卷扫描入口，仍拒绝 Windows/Program Files/ProgramData 等保护目录、版本控制元数据，以及经过 junction/符号链接等重解析点的路径。
- 对根目录、每个待处理子目录和子目录条目读取句柄身份及最终路径，并限制在选定范围内；待处理目录还会与入栈时的文件身份比较。文件属性、逻辑长度和修改时间直接来自已验证目录句柄的原生批量枚举，避免为每个文件另开句柄。遇到重解析点与离线云文件占位会跳过；普通访问错误会计入跳过数。
- 目录项和文件元数据来自已验证的父目录句柄，父目录路径被替换不会重定向枚举。子目录会按路径重新打开以检查最终路径。并发改名或文件变化仍可能让显示路径与枚举元数据不一致，或造成条目遗漏和跳过；这不是无竞态的安全边界。请勿把它用于系统文件审计或自动清理。
- 取消在扫描循环及条目间检查；正在等待的同步文件系统调用本身不能由取消令牌中断，取消会在该调用结束后生效。
- 只读计算使用文件逻辑长度，不声称是 NTFS 实际分配量或可释放空间；硬链接、压缩、稀疏文件、云占位和共享数据都会使两者不同。候选项目可能包含仍在使用或需要保留的文件，须由用户自行审阅。
- 此版本没有安装应用/AppData 归属分析、浏览器缓存处理、后台实时索引、CLI 或管理员权限功能。规则不能识别所有缓存或渲染格式。

## 从源码构建

在安装了 .NET 10 SDK 的 Windows 开发机上运行以下命令。发布目录为 `release\portable-win-x64`，包含程序、说明和许可证。

```powershell
dotnet build .\SuckMyDisk.Windows.csproj -c Release
dotnet run --project .\SuckMyDisk.Windows.csproj
dotnet publish .\SuckMyDisk.Windows.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o .\release\portable-win-x64
```

## 上游同步

本次对照上游仓库的 `v0.13.0`（commit `6b2e570cccd0c0a77d921b58cae94759d07af07d`）。该版本加入 .NET `bin` / `obj` 产物和 NuGet 缓存识别。Windows 版本相应识别 `.csproj`、`.fsproj`、`.vbproj` 项目标记，并补充常见的 `NuGet\v3-cache` 路径；`.nuget\packages` 已由现有规则覆盖。

上游的 NuGet 清理会查询 `dotnet` 当前配置的目录，并检查 Git 忽略和跟踪状态。本程序仍是只读审阅器，会识别当前进程环境中的 `NUGET_PACKAGES` 和 `NUGET_HTTP_CACHE_PATH`，同时按常见路径和名称提示候选项，不判断文件是否由 Git 跟踪，也不会认定候选项可安全删除。上游其余原生扫描、SwiftUI、APFS、FSEvents、应用/浏览器管理和清理执行功能依赖 macOS，不能直接合入这个独立 Windows 实现。

详见 [NOTICE.md](NOTICE.md)。
