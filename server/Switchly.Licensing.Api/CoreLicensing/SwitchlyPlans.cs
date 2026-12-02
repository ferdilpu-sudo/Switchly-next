namespace Switchly.Core.Licensing;

public enum SwitchlyPlan
{
    Free,
    Creator
}

public sealed record SwitchlyEntitlements(
    int MaxAccountProfiles,
    int MaxServicesWithAccounts,
    int MaxWorkspaceTabs,
    bool AllowSecondaryWindows,
    bool AllowCustomServices);

public sealed class CreatorUpgradeRequiredException : InvalidOperationException
{
    public CreatorUpgradeRequiredException(string feature, string message)
        : base(message)
    {
        Feature = feature;
    }

    public string Feature { get; }
}

public static class SwitchlyPlans
{
    public const int CreatorMonthlyPriceIdr = 20_000;
    public const int CreatorAnnualPriceIdr = 150_000;
    public const int CreatorPermanentPriceIdr = 350_000;
    public const int TrialDurationDays = 7;

    public static SwitchlyEntitlements Free { get; } = new(
        MaxAccountProfiles: 3,
        MaxServicesWithAccounts: 2,
        MaxWorkspaceTabs: 2,
        AllowSecondaryWindows: false,
        AllowCustomServices: false);

    public static SwitchlyEntitlements Creator { get; } = new(
        MaxAccountProfiles: int.MaxValue,
        MaxServicesWithAccounts: int.MaxValue,
        MaxWorkspaceTabs: int.MaxValue,
        AllowSecondaryWindows: true,
        AllowCustomServices: true);

    public static SwitchlyEntitlements For(SwitchlyPlan plan) =>
        plan == SwitchlyPlan.Creator ? Creator : Free;

    public static bool CanCreateAccount(
        SwitchlyEntitlements entitlements,
        int currentAccountCount,
        int currentServicesWithAccounts,
        bool serviceAlreadyHasAccount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(currentAccountCount);
        ArgumentOutOfRangeException.ThrowIfNegative(currentServicesWithAccounts);

        if (currentAccountCount >= entitlements.MaxAccountProfiles)
        {
            return false;
        }

        return serviceAlreadyHasAccount
            || currentServicesWithAccounts < entitlements.MaxServicesWithAccounts;
    }

    public static bool CanCreateWorkspaceTab(
        SwitchlyEntitlements entitlements,
        int currentTabCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(currentTabCount);
        return currentTabCount < entitlements.MaxWorkspaceTabs;
    }
}

public static class SwitchlyLicenseRuntime
{
    private static int _plan = (int)SwitchlyPlan.Free;
    private static long _creatorExpiresAtUnixSeconds;

    public static SwitchlyPlan CurrentPlan
    {
        get
        {
            var plan = (SwitchlyPlan)Volatile.Read(ref _plan);
            if (plan != SwitchlyPlan.Creator)
                return plan;

            var expiresAt = Interlocked.Read(
                ref _creatorExpiresAtUnixSeconds);
            if (expiresAt == long.MaxValue
                || expiresAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            {
                return SwitchlyPlan.Creator;
            }

            Volatile.Write(ref _plan, (int)SwitchlyPlan.Free);
            Interlocked.Exchange(
                ref _creatorExpiresAtUnixSeconds,
                0);
            return SwitchlyPlan.Free;
        }
    }

    public static SwitchlyEntitlements Entitlements =>
        SwitchlyPlans.For(CurrentPlan);

    public static void SetValidatedPlan(
        SwitchlyPlan plan,
        long? expiresAtUnixSeconds = null)
    {
        if (!Enum.IsDefined(plan))
        {
            throw new ArgumentOutOfRangeException(nameof(plan));
        }

        if (plan == SwitchlyPlan.Creator)
        {
            var expiresAt =
                expiresAtUnixSeconds ?? long.MaxValue;
            if (expiresAt != long.MaxValue
                && expiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            {
                Interlocked.Exchange(
                    ref _creatorExpiresAtUnixSeconds,
                    0);
                Volatile.Write(
                    ref _plan,
                    (int)SwitchlyPlan.Free);
                return;
            }

            Interlocked.Exchange(
                ref _creatorExpiresAtUnixSeconds,
                expiresAt);
            Volatile.Write(
                ref _plan,
                (int)SwitchlyPlan.Creator);
            return;
        }

        Volatile.Write(ref _plan, (int)SwitchlyPlan.Free);
        Interlocked.Exchange(
            ref _creatorExpiresAtUnixSeconds,
            0);
    }
}
