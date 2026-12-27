using System.Diagnostics;
using System.IO;

namespace SuckMyDisk.Windows;

internal static class ExplorerService
{
    public static void Reveal(DiskFinding finding)
    {
        var path = Path.GetFullPath(finding.Path);
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        if (finding.Kind == FindingKind.FrameSequence)
        {
            if (!Directory.Exists(path)) throw new DirectoryNotFoundException("此帧序列所在的文件夹已不存在。");
            Process.Start(new ProcessStartInfo(explorer) { ArgumentList = { path } });
            return;
        }

        if (!File.Exists(path) && !Directory.Exists(path)) throw new FileNotFoundException("此项目已不存在。", path);
        Process.Start(new ProcessStartInfo(explorer, $"/select,\"{path}\""));
    }
}
