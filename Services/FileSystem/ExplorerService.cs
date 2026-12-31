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
            if (!Directory.Exists(path)) throw new DirectoryNotFoundException(Strings.FrameFolderMissing);
            Process.Start(new ProcessStartInfo(explorer) { ArgumentList = { path } });
            return;
        }

        if (!File.Exists(path) && !Directory.Exists(path)) throw new FileNotFoundException(Strings.ItemMissing, path);
        Process.Start(new ProcessStartInfo(explorer, $"/select,\"{path}\""));
    }
}
