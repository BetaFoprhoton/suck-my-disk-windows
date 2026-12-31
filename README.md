# SuckMyDisk Windows

用 SuckMyDisk 扫描 Windows 上的文件夹或整个卷，识别大文件、项目构建产物、开发缓存和模型的空间大小，供用户自行管理、清理。

**[下载 Windows x64 便携版](https://github.com/Arukasaeled/suck-my-disk-windows/releases/latest/download/SuckMyDisk-Windows-x64.zip)** · [版本说明](https://github.com/Arukasaeled/suck-my-disk-windows/releases) · [反馈 Windows 问题](https://github.com/Arukasaeled/suck-my-disk-windows/issues)

本项目从 [kadaliao/suck-my-disk](https://github.com/kadaliao/suck-my-disk) 派生，Windows 版采用 C# 和 WPF 独立实现与维护。macOS 用户请前往上游仓库。

## 直接运行（Windows x64）

解压 `SuckMyDisk-Windows-x64.zip`，双击 `SuckMyDisk.Windows.exe`。发布包自带 .NET 运行时，首次启动时会将 WPF 原生组件提取到当前用户可写的临时目录。无需安装 SDK 或以管理员身份运行。

打开程序后，扫描不会自动开始。

- 要扫描文件夹，在“概览”中选择文件夹或输入路径，点击“开始扫描”。
- 要扫描整个卷，在右上角选择盘符，点击“全盘扫描”，也可以直接点击侧栏盘符旁的“全盘”。

按 Esc 可以取消扫描。取消前找到的结果仍然可以查看，这次扫描不会记入时间线。

## 界面语言

程序启动时会读取 Windows 的显示语言。简体中文环境（如 `zh-CN`、`zh-SG`）下，界面显示简体中文，其他环境下显示英文。更改显示语言后，请重新打开程序。日期、时间、小数点和千位分隔符沿用系统的区域格式。文件夹选择窗口和系统错误详情由 Windows 提供。

## 目前包含

- 支持扫描本地固定磁盘和可移动磁盘。你可以按类别筛选结果，按名称或路径搜索，也可以按大小排序。双击结果或点击“在资源管理器中查看”，就能找到对应的文件或文件夹。
- “空间分布”用图块显示当前目录下的文件和文件夹。逻辑大小越大，图块面积就越大。双击文件夹可进入下一层，双击文件可在资源管理器中查看。也可以按 Tab 选中图块，再按 Enter 或空格键打开。
- “时间线”按卷保存快照，每天只保留最后一次成功的全盘扫描记录。堆叠柱状图显示各类别的逻辑大小和合计，折线图显示卷可用空间的变化。快照保存在 %LOCALAPPDATA%\\SuckMyDisk.Windows\\space-timeline.json。
- 程序根据卷 GUID 和序列号匹配历史记录。同一个卷换了盘符，仍能查到之前的记录。不同的卷即使用过同一个盘符，记录也会分开保存。旧版快照只记录了盘符，程序会单独保留这些快照，并在“时间线”中显示未合并的条数。如果无法确认卷标识，或扫描结束后盘符指向了另一个卷，程序就不会保存这次快照。
- “概览”显示文件数、逻辑大小、磁盘为文件分配的空间和扫描结果。把鼠标移到状态栏的跳过项数上，可以查看各类原因对应的数量，包括权限不足、受保护、链接或离线、读取失败。
- 扫描结果包括大文件（≥512 MiB）、项目中常见的依赖或构建目录、直接选中的 `bin`/`obj` 等项目输出目录、少数名称明确的开发缓存和模型目录，以及同一文件夹里按编号命名的疑似渲染帧序列。
- 程序根据名称、路径等信息判断文件可能属于哪一类。文件出现在结果里，并不表示可以安全删除。扫描只读取目录项和文件元数据，不读取文件内容。程序不会自动选中、移动或删除这些文件。

## 保护边界与限制

- “开始扫描”只扫描你选中的本地文件夹，不能直接选择磁盘根目录。要扫描整个卷，可以点击侧栏中盘符旁的“全盘”。两种扫描方式都会避开 Windows/Program Files/ProgramData 等受保护的目录、版本控制元数据，以及经过目录联接（junction）或符号链接等重解析点的路径。
- 对根目录、每个待处理子目录和子目录条目读取句柄身份及最终路径，并限制在选定范围内；待处理目录还会与入栈时的文件身份比较。普通文件的属性、逻辑长度、分配量、文件 ID 和修改时间取自已验证目录句柄的批量枚举。压缩和稀疏文件额外打开只读属性句柄，核对路径、身份、大小和时间后查询分配量。遇到重解析点与离线云文件占位会跳过；普通访问错误会计入跳过数。
- 目录项和文件元数据来自已验证的父目录句柄，父目录路径被替换不会重定向枚举。子目录会按路径重新打开以检查最终路径。并发改名或文件变化仍可能让显示路径与枚举元数据不一致，或造成条目遗漏和跳过；这不是无竞态的安全边界。请勿把它用于系统文件审计或自动清理。
- 程序在遍历目录和逐项读取文件信息时都会检查取消请求。如果 Windows 正在执行同步文件系统调用，扫描要等这次调用结束后才能停止。
- 容量条、分类、“空间分布”和“时间线”都按路径统计逻辑大小。同一卷上，多个硬链接指向同一个文件时，程序按文件 ID 只计算一次分配空间。程序只统计扫描范围内能确认的主数据流分配量，无法核实的文件会单独计数。目录元数据、其他数据流、共享数据块和范围外的链接都可能影响磁盘使用量，因此无法根据分配量预测删除文件后能释放多少空间。
- 此版本没有安装应用/AppData 归属分析、浏览器缓存处理、后台实时索引、CLI 或管理员权限功能。规则不能识别所有缓存或渲染格式。

## 扫描和交互性能

- 对报告无寻道惩罚的固定卷，按批次并发校验子目录元数据，最多 4 路。机械盘、可移动盘和无法识别的设备使用串行校验。目录内容枚举、归类和汇总保持顺序处理。
- 使用“重新扫描”或 F5 时，程序只复用内存中与根身份、路径和本次枚举的完整文件 ID 都匹配的目录身份。缓存有容量上限。目录仍需重新打开、验证和枚举，文件内容变化会重新计入。没有常驻索引。
- 分类切换复用同一组结果行。搜索停止输入约 200 毫秒后刷新，清空搜索即时生效。树图复用大小前缀和及绘图内容，连续调整窗口大小时合并重绘。

## 从源码构建

在安装了 .NET 10 SDK 的 Windows 开发机上运行以下命令。发布目录为 `release\portable-win-x64`，包含程序、说明和许可证。

```powershell
dotnet build .\SuckMyDisk.Windows.csproj -c Release
dotnet run --project .\SuckMyDisk.Windows.csproj
dotnet publish .\SuckMyDisk.Windows.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o .\release\portable-win-x64
```

## 运行回归测试

测试项目使用 .NET 10 和内置断言，无需额外测试包。请在支持硬链接、稀疏文件和压缩的本地 NTFS 卷上运行。

```powershell
dotnet run --project .\SuckMyDisk.Tests -c Release
```

测试在测试项目的输出目录中生成独立样本并在运行后清理。覆盖硬链接、压缩和稀疏文件、串并行一致性、复扫、分类、取消、跳过计数、换盘和历史兼容、搜索以及 WPF 离屏渲染。还会核对中英文资源键与格式占位符，运行两种语言的窗口和扫描流程，并验证语言回退与区域格式。测试使用独立历史文件，不会启动整盘扫描。失败时返回非零退出码。

## 源码结构

- `Models` 定义扫描结果和时间线快照。
- `Services` 下的 `FileSystem`、`Scanning`、`Classification`、`History` 分别处理 Windows 元数据、扫描、规则和历史存储。
- `ViewModels` 提供导航、概览统计、分类索引和列表过滤排序。界面和树图分别位于 `Views` 和 `Controls`，调色板与样式位于 `Resources`。Windows 版用 WPF 实现浅色侧栏界面，页面布局参考了上游 macOS 版。空间分布图由程序自行绘制。

## 维护翻译

- 在 `Resources/Localization/Strings.resx` 维护英文默认文案，在 `Strings.zh-Hans.resx` 维护对应的简体中文文案。两份文件使用相同的资源键。翻译可以调整参数顺序，请保留 `{0}`、`{1:N0}` 等占位符及其格式。
- 构建时由 .NET SDK 自动生成 `Strings` 类。XAML 使用 `Text="{x:Static local:Strings.Overview}"`，C# 使用 `Strings.Overview` 或 `string.Format(Strings.ScanScope, path)`。数量、分类和容量格式化集中在 `DisplayText.cs`。
- 新增语言时复制默认资源为 `Strings.<语言标记>.resx`，翻译各项并更新 `LanguageTag`，补充 `SuckMyDisk.Tests/LocalizationTests.cs` 的覆盖。保留历史文件中的类别键、磁盘标识和识别规则使用的原始名称。
- 以多文件形式分发时，请同时保留 `zh-Hans/SuckMyDisk.Windows.resources.dll`。单文件发布会将语言资源打包进程序。

## 上游同步

本次对照上游仓库的 `v0.13.0`（commit `6b2e570cccd0c0a77d921b58cae94759d07af07d`）。该版本加入 .NET `bin` / `obj` 产物和 NuGet 缓存识别。Windows 版本相应识别 `.csproj`、`.fsproj`、`.vbproj` 项目标记，并补充常见的 `NuGet\v3-cache` 路径；`.nuget\packages` 已由现有规则覆盖。

上游的 NuGet 清理会查询 `dotnet` 当前配置的目录，并检查 Git 忽略和跟踪状态。Windows 版仅以只读方式扫描。程序会识别当前进程环境中的 `NUGET_PACKAGES` 和 `NUGET_HTTP_CACHE_PATH`，同时按常见路径和名称提示候选项，不判断文件是否由 Git 跟踪，也不会认定候选项可安全删除。上游其余原生扫描、SwiftUI、APFS、FSEvents、应用/浏览器管理和清理执行功能依赖 macOS，不能直接合入这个独立 Windows 实现。

详见 [NOTICE.md](NOTICE.md)。
