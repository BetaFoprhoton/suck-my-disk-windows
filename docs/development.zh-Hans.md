# 开发指南

[← 返回首页](../README.zh-Hans.md) · [English](development.md) / 简体中文

## 构建与测试

在 Windows 上安装 .NET 10 SDK，然后在仓库根目录运行以下命令。测试需要支持硬链接、稀疏文件和压缩的本地 NTFS 卷，使用临时样本和独立的历史文件。

```powershell
dotnet build .\SuckMyDisk.Windows.csproj -c Release
dotnet run --project .\SuckMyDisk.Tests -c Release
dotnet publish .\SuckMyDisk.Windows.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o .\release\portable-win-x64
```

分发时请打包整个 `release\portable-win-x64` 目录，保留两份 README 引用的图片和文档。可执行文件已包含运行时和翻译资源。首次启动时，WPF 会将原生组件解压到可写的临时目录。

## 扫描规则

### 扫描范围

支持本地固定磁盘和可移动磁盘。扫描根目录时请用“全盘扫描”。程序会跳过受保护的位置、版本控制元数据、重解析点和离线占位文件。把鼠标移到状态栏的跳过项数上，可以查看原因。

### 分类依据

程序根据名称、路径和元数据识别至少 512 MiB 的大文件、构建产物、项目依赖、开发缓存、模型目录，以及疑似渲染帧序列（至少 12 张按编号命名的图片）。扫描不读取文件内容，也不检查 Git 跟踪状态。

### 空间统计

图表按路径统计逻辑大小。计算分配空间时，同一卷上指向同一文件的多个硬链接只算一次。程序只统计主数据流，无法确认分配量的文件会单独计数。共享数据块和扫描范围外的硬链接都会影响实际能释放的空间。

### 扫描记录

快照保存在 `%LOCALAPPDATA%\SuckMyDisk.Windows\space-timeline.json`。程序按卷 GUID 和序列号匹配历史，换盘符后仍能查到原来的记录。仅有盘符的旧记录会单独保留。取消扫描后仍可查看部分结果，这次扫描不会写入时间线。

### 扫描限制

扫描期间如果文件被重命名，显示的路径可能过时，也可能漏掉文件。请勿将结果用于自动清理或系统文件审计。取消扫描时，可能需要等当前文件系统调用结束。

## 代码与翻译

`Services` 负责扫描、分类和历史记录。`Models` 和 `ViewModels` 为 `Views` 中的 WPF 界面和 `Controls` 中的空间分布图提供数据。复扫时会重新核实缓存中的目录标识。如果固定磁盘报告没有寻道开销，程序最多同时核实四个目录。

程序启动时读取 Windows 显示语言。简体中文使用 `Resources/Localization/Strings.zh-Hans.resx`，其他语言默认使用 `Strings.resx` 中的英文。数字和日期沿用系统区域格式。

新增语言时，将默认资源复制为 `Strings.<语言标记>.resx`，设置 `LanguageTag`，并在 `SuckMyDisk.Tests/LocalizationTests.cs` 中补充测试。请保留资源键和 `{1:N0}` 等格式占位符。发布多文件版本时，请一并保留各语言的资源 DLL。
