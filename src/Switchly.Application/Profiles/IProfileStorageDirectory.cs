namespace Switchly.Application.Profiles;

/// <summary>Result summary of clearing disposable HTTP/GPU/shader caches for a single profile.</summary>
public sealed record ProfileCacheClearResult(long BytesFreed, int DeletedFiles, int SkippedLockedFiles);

/// <summary>Filesystem boundary for per-profile isolated browser storage directories (ADR-011).</summary>
public interface IProfileStorageDirectory
{
    string EnsureCreated(string storageRelativePath);

    void DeleteIfExists(string storageRelativePath);

    /// <summary>
    /// Deletes disposable browser HTTP/GPU/shader cache subdirectories for the profile while
    /// preserving cookies, login sessions, IndexedDB, localStorage, and preferences.
    /// </summary>
    ProfileCacheClearResult ClearCache(string storageRelativePath);

    /// <summary>Deletes any profile directories queued for deferred removal before CEF starts.</summary>
    void ProcessPendingDeletes();
}
