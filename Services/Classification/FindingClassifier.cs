using System.IO;
using System.Text.RegularExpressions;
using static SuckMyDisk.Windows.DiskScanner;

namespace SuckMyDisk.Windows;

internal sealed class Aggregate(FindingKind kind, string note)
{
    public FindingKind Kind => kind;
    public string? ProjectRoot { get; init; }
    public ItemStamp Stamp { get; set; }
    public bool TrackContents { get; init; } = kind is FindingKind.ProjectOutput or FindingKind.DeveloperCache;
    public bool Incomplete { get; set; }
    public FolderSummary Contents;
    public long Bytes { get; private set; }
    public long Count { get; private set; }
    public DateTime Latest { get; private set; }
    public void Add(long length, DateTime modified)
    {
        Bytes = AddSaturating(Bytes, length);
        Count = AddSaturating(Count, 1);
        if (modified > Latest) Latest = modified;
    }
    public DiskFinding Finding(string name, string path) => new(name, path, kind, Bytes, Latest, Count, true, note)
        { ProjectRoot = ProjectRoot, Stamp = Incomplete ? default : Stamp with { Contents = Contents } };
}

internal sealed class FindingClassifier
{
    private readonly Dictionary<string, Aggregate> _folders = new(StringComparer.Ordinal);
    private readonly string? _nugetPackages = ConfiguredCache("NUGET_PACKAGES");
    private readonly string? _nugetHttpCache = ConfiguredCache("NUGET_HTTP_CACHE_PATH");

    public IEnumerable<DiskFinding> FolderFindings => _folders
        .Where(pair => pair.Value.Count > 0)
        .Select(pair => pair.Value.Finding(Path.GetFileName(pair.Key), pair.Key));

    private static readonly HashSet<string> ProjectMarkerDependentFolders = new(StringComparer.OrdinalIgnoreCase)
        { "target", "obj", "bin", "dist", "build", "coverage" };

    public Aggregate? Classify(DirectoryInfo directory, bool parentHasProjectMarker, bool explicitlySelected = false,
        string? projectRoot = null)
    {
        var name = directory.Name.ToLowerInvariant();
        var parent = directory.Parent?.Name.ToLowerInvariant();
        if ((name == "models" && parent is ".ollama" or ".lmstudio") ||
            (name == "hub" && parent == "huggingface"))
            return Register(FindingKind.ModelData, Strings.ModelReason);
        if ((parent, name) is (".gradle", "caches") or (".nuget", "packages") or (".cargo", "registry") or
            ("nuget", "v3-cache") or
            ("npm-cache", "_cacache") or ("pip", "cache") || name is "npm-cache" or ".pnpm-store")
            return Register(FindingKind.DeveloperCache, Strings.CacheReason);
        // An environment variable can point at an arbitrary folder. It is useful
        // for reporting usage, but is not enough to authorize a whole-folder move.
        if (directory.FullName.Equals(_nugetPackages, StringComparison.OrdinalIgnoreCase) ||
            directory.FullName.Equals(_nugetHttpCache, StringComparison.OrdinalIgnoreCase))
            return _folders[directory.FullName] = new(FindingKind.DeveloperCache, Strings.NuGetReason) { TrackContents = false };
        if (explicitlySelected && ProjectMarkerDependentFolders.Contains(name))
            return Register(FindingKind.ProjectOutput, Strings.SelectedProjectReason);
        if (name is "node_modules" or "__pycache__" or ".venv" or ".next" or ".nuxt" or ".pytest_cache" ||
            ProjectMarkerDependentFolders.Contains(name) && parentHasProjectMarker)
            return Register(FindingKind.ProjectOutput, Strings.ProjectReason);
        return null;

        Aggregate Register(FindingKind kind, string note) =>
            _folders[directory.FullName] = new(kind, note) { ProjectRoot = kind == FindingKind.ProjectOutput ? projectRoot : null };
    }

    // Compare against directories already inside the scan. Do not open configured paths.
    private static string? ConfiguredCache(string variable)
    {
        var path = Environment.GetEnvironmentVariable(variable);
        return path is not null && Path.IsPathFullyQualified(path)
            ? Path.TrimEndingDirectorySeparator(path.Replace('/', Path.DirectorySeparatorChar)) : null;
    }

    public static bool IsProjectMarkerName(string name) =>
        name is "package.json" or "Cargo.toml" or "pyproject.toml" or "go.mod" or "CMakeLists.txt" or
            "pom.xml" or "build.gradle" or "build.gradle.kts" or "Makefile" or "Directory.Build.props" ||
        name.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase);
}

internal sealed partial class DirectoryFindings(string directory, Aggregate? owner, List<DiskFinding> findings)
{
    private Dictionary<(string Prefix, string Extension, int Digits), Aggregate>? _frames;
    public bool HasProjectMarker { get; private set; }
    public bool HasPythonMarker { get; private set; }

    public void Add(string name, long length, DateTime modified)
    {
        if (owner is null && !HasProjectMarker) HasProjectMarker = FindingClassifier.IsProjectMarkerName(name);
        // Extra markers help associate Python caches only. They must not make
        // unrelated bin/build folders eligible for cleanup.
        if (owner is null && name is "setup.py" or "setup.cfg" or "requirements.txt" or "Pipfile" or "uv.lock")
            HasPythonMarker = true;
        owner?.Add(length, modified);
        if (length >= LargeFileThreshold)
        {
            findings.Add(new(name, Path.Combine(directory, name), FindingKind.LargeFile, length, modified, 1, false,
                Strings.LargeFileReason)
                { IncludedInFolder = owner is not null });
            return;
        }
        if (owner is not null) return;
        var dot = name.LastIndexOf('.');
        if (dot < 3 || !char.IsAsciiDigit(name[dot - 1])) return;
        var match = NumberedFrame().Match(name);
        if (!match.Success) return;
        var key = (match.Groups[1].Value, match.Groups[3].Value.ToLowerInvariant(), match.Groups[2].Length);
        _frames ??= [];
        if (!_frames.TryGetValue(key, out var group))
            _frames[key] = group = new(FindingKind.FrameSequence,
                Strings.FrameReason);
        group.Add(length, modified);
    }

    public void Finish()
    {
        if (_frames is null) return;
        foreach (var (key, group) in _frames)
            if (group.Count >= 12)
                findings.Add(group.Finding(key.Prefix + new string('#', key.Digits) + key.Extension, directory));
    }

    [GeneratedRegex(@"^(.*?)([0-9]{3,8})(\.(?:png|exr|tiff?|dpx|jpe?g))$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NumberedFrame();
}
