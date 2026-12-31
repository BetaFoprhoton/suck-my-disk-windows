namespace SuckMyDisk.Windows;

internal static class DisplayText
{
    public static string Category(FindingKind kind) => kind switch
    {
        FindingKind.ProjectOutput => Strings.Projects,
        FindingKind.FrameSequence => Strings.Frames,
        FindingKind.DeveloperCache => Strings.DeveloperCache,
        FindingKind.ModelData => Strings.Models,
        FindingKind.LargeFile => Strings.LargeFiles,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    public static string JoinDetails(params string?[] parts) =>
        string.Join(Strings.DetailSeparator, parts.Where(part => !string.IsNullOrEmpty(part)));

    public static string Items(int count) => string.Format(count == 1 ? Strings.OneItem : Strings.Items, count);
    public static string Files(long count) => string.Format(count == 1 ? Strings.OneFile : Strings.Files, count);
    public static string Folders(long count) => string.Format(count == 1 ? Strings.OneFolder : Strings.Folders, count);

    // IEC unit symbols stay the same across languages. Format the number using the regional settings.
    public static readonly string[] Units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB"];

    public static (string Number, string Unit) SizeParts(long value)
    {
        double size = Math.Max(0, value);
        var unit = 0;
        while (size >= 1024 && unit < Units.Length - 1) { size /= 1024; unit++; }
        return (size.ToString(unit == 0 ? "0" : "0.0"), Units[unit]);
    }
}
