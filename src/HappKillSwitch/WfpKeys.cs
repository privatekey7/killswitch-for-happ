namespace HappKillSwitch;

/// <summary>
/// Fixed keys of one set of WFP objects: Disable and Status find them without enumeration.
/// </summary>
public sealed record WfpKeys(Guid ProviderKey, Guid SubLayerKey, string FilterKeyPrefix, string DisplayName)
{
    /// <summary>
    /// Filter keys are the prefix plus a two-digit index 0..15. Disable deletes every one of them,
    /// so a filter outside this range would survive it.
    /// </summary>
    public const int FilterSlots = 16;

    /// <summary>The kill switch itself. Random keys of this project, never reused elsewhere.</summary>
    public static readonly WfpKeys Production = new(
        new Guid("41c7a750-409d-4361-8252-69add3a01c56"),
        new Guid("056d3fc5-d203-46fd-af1e-6d38ba536667"),
        "435ca89a-b5ea-4f34-ba6a-93f27407d6",
        "Kill Switch for Happ");

    /// <summary>A separate set for wfp-selftest: never touches the production filters.</summary>
    public static readonly WfpKeys SelfTest = new(
        new Guid("cf35d2a5-07c6-4194-a3ee-4b93110f11a8"),
        new Guid("c22a2e8b-c870-4014-bd13-154c641d50d8"),
        "19be59e1-13f7-433f-80f2-8496c814ef",
        "Kill Switch for Happ self-test");

    public Guid FilterKey(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, FilterSlots);
        return new Guid(FilterKeyPrefix + index.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
    }
}
