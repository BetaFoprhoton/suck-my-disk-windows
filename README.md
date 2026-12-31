<p align="center">
  <img src="docs/images/icon.png" width="64" height="64" alt="">
</p>

<h1 align="center">SuckMyDisk for Windows</h1>

<p align="center">See how much space your projects, caches, local AI models, and large files take up.</p>

<p align="center">
  <strong>English</strong> · <a href="README.zh-Hans.md">简体中文</a>
  &nbsp; · &nbsp; <a href="#start">Get started</a>
  &nbsp; · &nbsp; <a href="docs/development.md">Developer guide</a>
</p>

![Overview of a sample folder with 96.4 GiB of files, grouped by category](docs/images/overview.en.png)

<a id="start" name="start"></a>

## Get started

To run **this fork**, install the .NET 10 SDK on Windows and open PowerShell in the repository root.

```powershell
dotnet run --project .\SuckMyDisk.Windows.csproj -c Release
```

Prefer a portable build? [Download the upstream Windows x64 ZIP](https://github.com/Arukasaeled/suck-my-disk-windows/releases/latest/download/SuckMyDisk-Windows-x64.zip), extract it, and open `SuckMyDisk.Windows.exe`. Features may differ from this fork.

## Your first scan

Open **Settings** (<kbd>Ctrl</kbd> + <kbd>,</kbd>) to choose English or Simplified Chinese, set the default map view, or change what happens after a drive scan. Language changes apply on restart.

Choose a folder and click **Start scan**, or select a drive and click **Scan drive**. Press <kbd>Esc</kbd> to stop or <kbd>F5</kbd> to scan again.

| View | What to look for |
| --- | --- |
| **Development** | Browse dependencies, build output, virtual environments and caches. Expand a project in **Dev cache** to review its `__pycache__` folders. |
| **Disk map** | Larger tiles mean larger files or folders. Double-click a folder to explore it. |
| **All results** | Search by name or path. Double-click a result to locate it in File Explorer. |
| **Timeline** | Compare daily changes in disk usage. By default, only the last successful full scan of each drive is saved each day. |

Under **Development**, search by name or path, check the folders you want to remove, then click **Clean up selected**. Review the paths before confirming. Files in the Recycle Bin still use disk space.

---

[Fork releases](https://github.com/BetaFoprhoton/suck-my-disk-windows/releases) · [MIT License](LICENSE) · [Credits](NOTICE.md) · [Original macOS project](https://github.com/kadaliao/suck-my-disk)
