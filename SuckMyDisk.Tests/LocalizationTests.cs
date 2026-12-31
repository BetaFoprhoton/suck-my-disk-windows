using System.Collections;
using System.Globalization;
using System.IO;
using System.Resources;
using System.Text;
using System.Text.RegularExpressions;
using SuckMyDisk.Windows;

internal static partial class Program
{
    private static void InCulture(string language, string region, Action action)
    {
        var ui = CultureInfo.CurrentUICulture;
        var format = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(region);
            action();
        }
        finally
        {
            CultureInfo.CurrentUICulture = ui;
            CultureInfo.CurrentCulture = format;
        }
    }

    private static void TranslationCoverage()
    {
        // Load each assembly directly so missing translations cannot pass via fallback.
        var manager = new ResourceManager(Strings.ResourceManager.BaseName, typeof(Strings).Assembly);
        Dictionary<string, string> Catalog(CultureInfo culture)
        {
            var set = manager.GetResourceSet(culture, createIfNotExists: true, tryParents: false)
                ?? throw new Exception($"Missing resources for {culture.Name}");
            return set.Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
        }

        static IEnumerable<string> Placeholders(string text)
        {
            _ = CompositeFormat.Parse(text);
            return Regex.Matches(text, @"\{\d+[^}]*\}").Select(match => match.Value).Order(StringComparer.Ordinal);
        }

        var english = Catalog(CultureInfo.InvariantCulture);
        var chinese = Catalog(CultureInfo.GetCultureInfo("zh-Hans"));
        Check(english.Keys.ToHashSet().SetEquals(chinese.Keys), "different language keys");
        foreach (var (key, value) in english)
        {
            Check(!string.IsNullOrWhiteSpace(value) && !string.IsNullOrWhiteSpace(chinese[key]), $"empty {key}");
            Check(Placeholders(value).SequenceEqual(Placeholders(chinese[key])), $"format placeholders for {key}");
        }
    }

    private static void RegionalFormatting()
    {
        InCulture("en-US", "en-US", () =>
        {
            Check(Strings.StartScan == "Start scan", "English resource");
            Check(DisplayText.Items(1) == "1 item" && DisplayText.Items(2) == "2 items", "item plural");
            Check(DisplayText.Files(1) == "1 file" && DisplayText.Folders(0) == "0 folders", "file and folder counts");
        });
        InCulture("zh-SG", "zh-SG", () => Check(Strings.StartScan == "开始扫描", "Simplified Chinese parent"));
        InCulture("fr-FR", "fr-FR", () => Check(Strings.StartScan == "Start scan", "fallback language"));
        InCulture("zh-CN", "de-DE", () =>
        {
            Check(Strings.StartScan == "开始扫描" && DiskScanner.FormatBytes(1536) == "1,5 KiB", "independent regional settings");
            Check(DisplayText.Files(1234) == "1.234 个文件", "thousands separator");
            var time = new DateTime(2026, 3, 27, 13, 45, 0, DateTimeKind.Local);
            var item = new DiskFinding("a", "a", FindingKind.LargeFile, 1, time, 1, false, "");
            Check(item.ModifiedLabel == time.ToString("g"), "regional timestamp");
            try
            {
                DiskScanner.ScanAsync("relative", null, default).GetAwaiter().GetResult();
                throw new Exception("Expected a path validation error");
            }
            catch (IOException ex) { Check(ex.Message == Strings.FullPathRequired, "localized worker error"); }
        });
    }
}
