namespace SuckMyDisk.Windows;

public sealed record SpaceSnapshot(DateOnly Day, string RootPath, long UsedBytes, long FreeBytes,
    long CapacityBytes, IReadOnlyDictionary<string, long> Categories)
{
    // Old snapshots lack a reliable volume identity. Keep them unassigned.
    public VolumeIdentity? Volume { get; init; }
}
