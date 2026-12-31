<p align="center">
  <img src="docs/images/icon.png" width="64" height="64" alt="">
</p>

<h1 align="center">SuckMyDisk for Windows</h1>

<p align="center">看看项目文件、开发缓存、本地 AI 模型和大文件各占了多少空间。</p>

<p align="center">
  <a href="README.md">English</a> · <strong>简体中文</strong>
  &nbsp; · &nbsp; <a href="#start">快速开始</a>
  &nbsp; · &nbsp; <a href="docs/development.zh-Hans.md">开发指南</a>
</p>

![示例文件夹的扫描概览，按类别显示 96.4 GiB 文件的空间分布](docs/images/overview.zh-Hans.png)

<a id="start" name="start"></a>

## 快速开始

要运行**本仓库的版本**，请在 Windows 上安装 .NET 10 SDK，然后在仓库根目录运行以下命令。

```powershell
dotnet run --project .\SuckMyDisk.Windows.csproj -c Release
```

想直接试用？[下载上游 Windows x64 便携版](https://github.com/Arukasaeled/suck-my-disk-windows/releases/latest/download/SuckMyDisk-Windows-x64.zip)，解压后双击 `SuckMyDisk.Windows.exe`。上游版本的功能可能与本仓库有所不同。

## 第一次扫描

点击左下角的**设置**（<kbd>Ctrl</kbd> + <kbd>,</kbd>），可以切换中英文、选择默认视图，或调整全盘扫描后的操作。语言更改后，重新打开程序即可生效。

选好文件夹，点击 **开始扫描**。要扫描整个卷，在右上角选择盘符，点击 **全盘扫描**。按 <kbd>Esc</kbd> 取消，按 <kbd>F5</kbd> 重新扫描。

| 页面 | 怎么看 |
| --- | --- |
| **开发环境** | 分开查看项目依赖、构建产物、虚拟环境和开发缓存。`__pycache__` 在开发缓存里，可按项目展开。 |
| **空间分布** | 图块面积按文件或文件夹的逻辑大小计算。双击文件夹可逐层查看。 |
| **全部结果** | 按名称或路径搜索。双击结果可在资源管理器中查看。 |
| **时间线** | 对比每天的空间变化。默认每个卷每天只保留最后一次成功的全盘扫描记录。 |

在**开发环境**下的分类页里，按名称或路径搜索，勾选要移走的目录，点击**清理所选**。核对路径后确认移到回收站。回收站里的文件仍占用磁盘空间。

---

[本仓库发布页](https://github.com/BetaFoprhoton/suck-my-disk-windows/releases) · [MIT 许可证](LICENSE) · [项目来源](NOTICE.md) · [macOS 原版](https://github.com/kadaliao/suck-my-disk)
