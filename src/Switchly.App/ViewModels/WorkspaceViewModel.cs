using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Switchly.App.Common;
using Switchly.App.Navigation;
using Switchly.Application.Browser;
using Switchly.Application.Diagnostics;
using Switchly.Application.Groups;
using Switchly.Application.Profiles;
using Switchly.Domain.Diagnostics;
using Switchly.Domain.Groups;
using Switchly.Domain.Profiles;

namespace Switchly.App.ViewModels;

public enum WorkspaceSection
{
    AllProfiles,
    Favorites,
    Archived,
    Group,
}

public enum ProfileStatusFilter
{
    All = 0,
    Running = 1,
    Inactive = 2,
}

public enum ProfileSortOrder
{
    NameAsc = 0,
    StatusActiveFirst = 1,
    RecentlyUsed = 2,
    NewestCreated = 3,
    GroupAsc = 4,
}

public sealed record ActiveWorkspaceItemViewModel(
    Guid ProfileId,
    Guid? WorkspaceGroupId,
    string ProfileName,
    string? WorkspaceGroupName,
    string ColorHex,
    bool IsCurrent,
    bool IsPopOut = false,
    Guid? PopOutWindowId = null)
{
    public string InitialLetter => string.IsNullOrWhiteSpace(ProfileName)
        ? "?"
        : ProfileName.Trim()[0].ToString().ToUpperInvariant();

    public string DisplayTitle => IsPopOut
        ? $"{ProfileName} (Jendela Baru)"
        : string.IsNullOrWhiteSpace(WorkspaceGroupName)
            ? ProfileName
            : $"{WorkspaceGroupName}  •  {ProfileName}";

    public string Subtitle => IsPopOut
        ? "Jendela Terpisah"
        : string.IsNullOrWhiteSpace(WorkspaceGroupName)
            ? "Browser Umum"
            : $"Profil: {ProfileName}";
}

public sealed record ActiveWorkspaceGroupViewModel(
    string GroupTitle,
    IReadOnlyList<ActiveWorkspaceItemViewModel> Items)
{
    public string HeaderLabel => $"{GroupTitle} ({Items.Count})";
}

public sealed class ManualGroupItemViewModel : ViewModelBase
{
    private bool _isSelected;
    private ImageSource? _favicon;

    public ManualGroupItemViewModel(ProfileGroup group, int memberCount, bool isSelected)
    {
        Group = group;
        MemberCount = memberCount;
        _isSelected = isSelected;

        if (!string.IsNullOrWhiteSpace(group.DefaultUrl))
        {
            _ = LoadFaviconAsync(group.DefaultUrl);
        }
    }

    public ProfileGroup Group { get; }

    public Guid GroupId => Group.GroupId;

    public string Name => Group.Name;

    public string? DefaultUrl => Group.DefaultUrl;

    public bool IsWebWorkspace => !string.IsNullOrWhiteSpace(Group.DefaultUrl);

    public int MemberCount { get; }

    public ImageSource? Favicon
    {
        get => _favicon;
        private set
        {
            if (SetProperty(ref _favicon, value))
            {
                OnPropertyChanged(nameof(HasFavicon));
            }
        }
    }

    public bool HasFavicon => _favicon is not null;

    private async Task LoadFaviconAsync(string url)
    {
        try
        {
            var icon = await FaviconCacheService.GetFaviconForUrlAsync(url);
            if (icon is null)
            {
                return;
            }

            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is not null)
            {
                _ = dispatcher.BeginInvoke(() => Favicon = icon);
            }
        }
        catch
        {
            // Non-critical favicon fetch failure; fallback vector icon remains visible.
        }
    }

    public string DomainSubtitle
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Group.DefaultUrl))
            {
                return "Folder Grup";
            }

            if (Uri.TryCreate(Group.DefaultUrl, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
            {
                return uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
                    ? uri.Host[4..]
                    : uri.Host;
            }

            return Group.DefaultUrl;
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

/// <summary>Coordinates Main Workspace state: profiles, manual/auto groups, search/filter, and live status (UI-001).</summary>
public sealed class WorkspaceViewModel : ViewModelBase
{
    private static readonly TimeSpan IdleAutoSleepThreshold = TimeSpan.FromMinutes(30);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IProfileSessionManager _sessionManager;
    private readonly BrowserWindowCoordinator _windowCoordinator;
    private readonly IResourceMonitor _resourceMonitor;
    private readonly ILogger<WorkspaceViewModel> _logger;
    private readonly Dictionary<Guid, DateTimeOffset> _profileLastActiveUtc = [];
    private readonly string _autoSleepPreferencePath;
    private bool _autoSleepEnabled = true;
    private bool _autoSleepSweepRunning;

    private List<BrowserProfile> _allProfiles = [];
    private Dictionary<Guid, string> _profileManualGroupMap = [];
    private Dictionary<Guid, string> _profileFullGroupTooltipMap = [];
    private WorkspaceSection _activeSection = WorkspaceSection.AllProfiles;
    private ProfileStatusFilter _statusFilter = ProfileStatusFilter.All;
    private ProfileSortOrder _sortOrder = ProfileStatusFilterToDefaultSort();
    private ProfileGroup? _selectedGroup;
    private Guid? _activeDockedProfileId;
    private Guid? _lastFocusedProfileId;
    private int _filterVersion;
    private string _searchText = string.Empty;
    private string? _errorMessage;
    private string? _memoryWarningMessage;
    private string _resourceStatusText = "Profil tersimpan: 0  •  Aktif: 0";
    private string _footerProfileSummary = "Profil: 0  •  Aktif: 0";
    private string _footerRamSummary = "RAM: —";
    private bool _memoryWarningDismissed;
    private string _sectionTitle = "Semua Profil";
    private string _sectionSubtitle = "Klik baris profil untuk membuka sesi browser terisolasi.";

    private static ProfileSortOrder ProfileStatusFilterToDefaultSort() => ProfileSortOrder.NameAsc;

    public IReadOnlyCollection<string> GetUsedProfileColors()
        => _allProfiles
            .Where(p => !p.IsArchived && !string.IsNullOrWhiteSpace(p.ColorHex))
            .Select(p => p.ColorHex!)
            .ToList();
    private int _totalSavedCount;
    private int _activeProfileCount;
    private bool _isEmpty;
    private readonly Switchly.Application.Entitlements.IFeatureEntitlementService _entitlementService;

    public event Action<string?>? UpgradePromptRequested;

    public WorkspaceViewModel(
        IServiceScopeFactory scopeFactory,
        IProfileSessionManager sessionManager,
        BrowserWindowCoordinator windowCoordinator,
        IResourceMonitor resourceMonitor,
        Switchly.Application.Entitlements.IFeatureEntitlementService entitlementService,
        ILogger<WorkspaceViewModel> logger)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _sessionManager = sessionManager ?? throw new ArgumentNullException(nameof(sessionManager));
        _windowCoordinator = windowCoordinator ?? throw new ArgumentNullException(nameof(windowCoordinator));
        _resourceMonitor = resourceMonitor ?? throw new ArgumentNullException(nameof(resourceMonitor));
        _entitlementService = entitlementService ?? throw new ArgumentNullException(nameof(entitlementService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _sessionManager.StateChanged += OnSessionStateChanged;
        _windowCoordinator.DockedWorkspacesChanged += RefreshActiveWorkspaces;

        var dataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SwitchlyNext",
            "Data");
        _autoSleepPreferencePath = Path.Combine(dataDir, "ui-autosleep.txt");
        LoadAutoSleepPreference();
    }

    public ObservableCollection<ProfileListItemViewModel> VisibleProfiles { get; } = [];

    public ObservableCollection<ActiveWorkspaceItemViewModel> ActiveWorkspaces { get; } = [];

    public ObservableCollection<ActiveWorkspaceGroupViewModel> ActiveWorkspaceGroups { get; } = [];

    public bool HasActiveWorkspaces => ActiveWorkspaces.Count > 0;

    public ProfileStatusFilter StatusFilter
    {
        get => _statusFilter;
        set
        {
            if (SetProperty(ref _statusFilter, value))
            {
                _ = ApplyFilterAsync();
            }
        }
    }

    public ProfileSortOrder SortOrder
    {
        get => _sortOrder;
        set
        {
            if (SetProperty(ref _sortOrder, value))
            {
                _ = ApplyFilterAsync();
            }
        }
    }

    public string VisibleProfileCountLabel =>
        $"Menampilkan {VisibleProfiles.Count} dari {_totalSavedCount} profil";

    public int SelectedProfileCount => VisibleProfiles.Count(p => p.IsSelected);

    public bool HasSelectedProfiles => SelectedProfileCount > 0;

    public string SelectionSummary => $"{SelectedProfileCount} profil dipilih";

    public void NotifySelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedProfileCount));
        OnPropertyChanged(nameof(HasSelectedProfiles));
        OnPropertyChanged(nameof(SelectionSummary));
    }

    public void SetAllVisibleSelected(bool isSelected)
    {
        foreach (var item in VisibleProfiles)
        {
            item.IsSelected = isSelected;
        }

        NotifySelectionChanged();
    }

    public async Task CloseSelectedSessionsAsync()
    {
        ErrorMessage = null;
        var selectedActiveIds = VisibleProfiles
            .Where(p => p.IsSelected && p.IsActive)
            .Select(p => p.ProfileId)
            .ToList();

        foreach (var id in selectedActiveIds)
        {
            await _windowCoordinator.CloseProfileWindowsAsync(id);
            _profileLastActiveUtc.Remove(id);
        }

        SetAllVisibleSelected(false);
        RefreshResourceUsage();
    }

    public async Task ArchiveSelectedProfilesAsync()
    {
        ErrorMessage = null;
        var selected = VisibleProfiles.Where(p => p.IsSelected).ToList();
        if (selected.Count == 0)
        {
            return;
        }

        using var scope = _scopeFactory.CreateScope();
        var profileService = scope.ServiceProvider.GetRequiredService<IProfileService>();
        var runningActiveCount = _totalSavedCount;

        foreach (var item in selected)
        {
            if (item.IsArchived)
            {
                var decision = _entitlementService.CanCreateProfile(runningActiveCount);
                if (!decision.IsAllowed)
                {
                    UpgradePromptRequested?.Invoke(decision.Reason);
                    break;
                }

                runningActiveCount++;
            }
            else if (_sessionManager.GetState(item.ProfileId) == ProfileRuntimeState.Active)
            {
                await _windowCoordinator.CloseProfileWindowsAsync(item.ProfileId);
                runningActiveCount = Math.Max(0, runningActiveCount - 1);
            }
            else
            {
                runningActiveCount = Math.Max(0, runningActiveCount - 1);
            }

            await profileService.SetArchivedAsync(item.ProfileId, !item.IsArchived);
        }

        await LoadAsync();
    }

    public async Task DeleteSelectedProfilesAsync()
    {
        ErrorMessage = null;
        var selected = VisibleProfiles.Where(p => p.IsSelected).ToList();
        if (selected.Count == 0)
        {
            return;
        }

        var skippedActive = 0;
        using var scope = _scopeFactory.CreateScope();
        var profileService = scope.ServiceProvider.GetRequiredService<IProfileService>();

        foreach (var item in selected)
        {
            var isActive = _sessionManager.GetState(item.ProfileId) == ProfileRuntimeState.Active;
            if (isActive)
            {
                skippedActive++;
                continue;
            }

            await profileService.DeleteAsync(item.ProfileId, isProfileActive: false);
        }

        await LoadAsync();
        if (skippedActive > 0)
        {
            ErrorMessage = $"{skippedActive} profil dilewati karena sesinya masih berjalan. Tutup sesinya dulu sebelum menghapus.";
        }
    }

    /// <summary>
    /// Returns ranked profile candidates for the Ctrl+Shift+K Profile Switcher Command Palette (D14):
    /// Running/Current profiles first, then Favorites, then alphabetical, filtered by name/group/URL.
    /// </summary>
    public IReadOnlyList<ProfileListItemViewModel> GetSwitcherCandidates(string? query)
    {
        var trimmed = (query ?? string.Empty).Trim();
        var activeSessions = _sessionManager.GetActiveSessions()
            .ToDictionary(s => s.ProfileId);

        IEnumerable<BrowserProfile> source = _allProfiles.Where(p => !p.IsArchived);
        if (!string.IsNullOrEmpty(trimmed))
        {
            source = source.Where(p =>
                p.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(p.StartupUrl) && p.StartupUrl.Contains(trimmed, StringComparison.OrdinalIgnoreCase)) ||
                (_profileManualGroupMap.TryGetValue(p.ProfileId, out var groupName) &&
                 groupName.Contains(trimmed, StringComparison.OrdinalIgnoreCase)));
        }

        return source
            .Select(p =>
            {
                var hasSession = activeSessions.TryGetValue(p.ProfileId, out var session);
                var state = hasSession ? session!.State : ProfileRuntimeState.Closed;
                var windowCount = hasSession ? session!.OpenWindowCount : 0;
                var isDocked = _activeDockedProfileId.HasValue && _activeDockedProfileId.Value == p.ProfileId;
                _profileManualGroupMap.TryGetValue(p.ProfileId, out var manualGroupName);
                return new ProfileListItemViewModel(p, state, windowCount, isDocked, manualGroupName);
            })
            .OrderByDescending(i => i.IsCurrentlyDocked)
            .ThenByDescending(i => i.IsActive)
            .ThenByDescending(i => i.IsFavorite)
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .Take(25)
            .ToList();
    }

    public void FocusActiveWorkspace(ActiveWorkspaceItemViewModel item)
    {
        if (item.IsPopOut)
        {
            _windowCoordinator.FocusPopoutWindow(item.ProfileId, item.PopOutWindowId);
            return;
        }

        _windowCoordinator.FocusDockedWorkspace(item.ProfileId, item.WorkspaceGroupId);
    }

    public async Task CloseActiveWorkspaceAsync(ActiveWorkspaceItemViewModel item)
    {
        if (item.IsPopOut)
        {
            _windowCoordinator.ClosePopoutWindow(item.ProfileId, item.PopOutWindowId);
            RefreshResourceUsage();
            return;
        }

        await _windowCoordinator.CloseDockedWorkspaceAsync(item.ProfileId, item.WorkspaceGroupId);
        RefreshResourceUsage();
    }

    private void RefreshActiveWorkspaces()
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            return;
        }

        dispatcher.Invoke(() =>
        {
            ActiveWorkspaces.Clear();
            ActiveWorkspaceGroups.Clear();

            var items = _windowCoordinator.GetOpenDockedWorkspaces()
                .Select(info => new ActiveWorkspaceItemViewModel(
                    info.ProfileId,
                    info.WorkspaceGroupId,
                    info.ProfileName,
                    info.WorkspaceGroupName,
                    info.ColorHex,
                    info.IsCurrent,
                    info.IsPopOut,
                    info.PopOutWindowId))
                .ToList();

            foreach (var item in items)
            {
                ActiveWorkspaces.Add(item);
            }

            foreach (var bucket in items.GroupBy(i => string.IsNullOrWhiteSpace(i.WorkspaceGroupName) ? "Browser Umum" : i.WorkspaceGroupName!))
            {
                ActiveWorkspaceGroups.Add(new ActiveWorkspaceGroupViewModel(bucket.Key, bucket.ToList()));
            }

            OnPropertyChanged(nameof(HasActiveWorkspaces));
        });
    }

    public ObservableCollection<ProfileGroup> ManualGroups { get; } = [];

    public ObservableCollection<ManualGroupItemViewModel> ManualGroupItems { get; } = [];

    public ProfileGroup? SelectedGroup => _activeSection == WorkspaceSection.Group ? _selectedGroup : null;

    public ObservableCollection<ProfileGroup> WebsiteGroups { get; } = [];

    public bool HasWebsiteGroups => WebsiteGroups.Count > 0;

    public bool HasManualGroups => ManualGroups.Count > 0;

    public bool HasActiveSessions => _activeProfileCount > 0;

    public bool HasSingleActiveSession => _activeProfileCount == 1;

    public bool HasBackgroundSessions =>
        _activeProfileCount > 1 && (_activeDockedProfileId.HasValue || _lastFocusedProfileId.HasValue);

    public bool IsGroupSectionSelected => _activeSection == WorkspaceSection.Group && _selectedGroup is not null;

    public string EmptyStateTitle => _activeSection switch
    {
        WorkspaceSection.Group when _selectedGroup is not null => $"Belum ada profil di grup '{_selectedGroup.Name}'.",
        WorkspaceSection.Favorites => "Belum ada profil favorit.",
        WorkspaceSection.Archived => "Belum ada profil di arsip.",
        _ => "Belum ada profil di tampilan ini.",
    };

    public string EmptyStateDescription => _activeSection switch
    {
        WorkspaceSection.Group when _selectedGroup is not null =>
            "Tambahkan profil baru langsung ke grup ini, atau hubungkan profil yang sudah ada melalui menu Ubah Profil.",
        _ => "Buat profil baru atau ubah filter pencarian untuk melihat profil lainnya.",
    };

    public string EmptyStatePrimaryButtonLabel => _activeSection == WorkspaceSection.Group && _selectedGroup is not null
        ? "Tambahkan Profil ke Grup Ini"
        : "Buat Profil Baru";

    public int ActiveProfileCount => _activeProfileCount;

    public int TotalSavedProfileCount => _totalSavedCount;

    public string AppVersion { get; } = ResolveAppVersion();

    public string AppVersionDisplay => $"v{AppVersion}";

    public bool IsPreReleaseBuild => AppVersion.Contains('-', StringComparison.Ordinal);

    public string AboutVersionLine => IsPreReleaseBuild
        ? $"• Versi: Switchly v{AppVersion} (Prarilis Beta)"
        : $"• Versi: Switchly v{AppVersion}";

    private static string ResolveAppVersion()
    {
        var raw = System.Reflection.CustomAttributeExtensions
            .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(WorkspaceViewModel).Assembly)
            ?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return typeof(WorkspaceViewModel).Assembly.GetName().Version?.ToString(3) ?? "2.0.0";
        }

        var plusIdx = raw.IndexOf('+');
        return plusIdx > 0 ? raw[..plusIdx] : raw;
    }

    public bool AutoSleepEnabled
    {
        get => _autoSleepEnabled;
        private set
        {
            if (SetProperty(ref _autoSleepEnabled, value))
            {
                OnPropertyChanged(nameof(AutoSleepLabel));
            }
        }
    }

    public string AutoSleepLabel => AutoSleepEnabled ? "Tidur Otomatis (30 mnt): Aktif" : "Tidur Otomatis: Nonaktif";

    public void ToggleAutoSleep()
    {
        AutoSleepEnabled = !AutoSleepEnabled;
        try
        {
            var dir = Path.GetDirectoryName(_autoSleepPreferencePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(_autoSleepPreferencePath, AutoSleepEnabled ? "ON" : "OFF");
        }
        catch
        {
            // Ignore non-critical UI preference write failures.
        }
    }

    public void SetActiveDockedProfile(Guid? profileId)
    {
        var now = DateTimeOffset.UtcNow;
        if (_activeDockedProfileId.HasValue)
        {
            _profileLastActiveUtc[_activeDockedProfileId.Value] = now;
        }

        _activeDockedProfileId = profileId;
        if (profileId.HasValue)
        {
            _lastFocusedProfileId = profileId.Value;
            _profileLastActiveUtc[profileId.Value] = now;
        }

        foreach (var item in VisibleProfiles)
        {
            item.IsCurrentlyDocked = profileId.HasValue && item.ProfileId == profileId.Value;
        }

        OnPropertyChanged(nameof(HasBackgroundSessions));
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                _ = ApplyFilterAsync();
            }
        }
    }

    public string SectionTitle
    {
        get => _sectionTitle;
        private set => SetProperty(ref _sectionTitle, value);
    }

    public string SectionSubtitle
    {
        get => _sectionSubtitle;
        private set => SetProperty(ref _sectionSubtitle, value);
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public bool IsEmpty
    {
        get => _isEmpty;
        private set => SetProperty(ref _isEmpty, value);
    }

    public string? MemoryWarningMessage
    {
        get => _memoryWarningMessage;
        private set
        {
            if (SetProperty(ref _memoryWarningMessage, value))
            {
                OnPropertyChanged(nameof(HasMemoryWarning));
            }
        }
    }

    public bool HasMemoryWarning => !_memoryWarningDismissed && !string.IsNullOrWhiteSpace(MemoryWarningMessage);

    public void DismissMemoryWarning()
    {
        _memoryWarningDismissed = true;
        OnPropertyChanged(nameof(HasMemoryWarning));
    }

    public string ResourceStatusText
    {
        get => _resourceStatusText;
        private set => SetProperty(ref _resourceStatusText, value);
    }

    public string FooterProfileSummary
    {
        get => _footerProfileSummary;
        private set => SetProperty(ref _footerProfileSummary, value);
    }

    public string FooterRamSummary
    {
        get => _footerRamSummary;
        private set => SetProperty(ref _footerRamSummary, value);
    }

    private int _resourceRefreshInFlight;

    public void RefreshResourceUsage()
    {
        var activeSessions = _sessionManager.GetActiveSessions();
        _activeProfileCount = activeSessions.Count;
        var now = DateTimeOffset.UtcNow;
        foreach (var session in activeSessions)
        {
            if (!_profileLastActiveUtc.ContainsKey(session.ProfileId) || session.ProfileId == _activeDockedProfileId)
            {
                _profileLastActiveUtc[session.ProfileId] = now;
            }
        }

        FooterProfileSummary = $"Profil: {_totalSavedCount}  •  Aktif: {_activeProfileCount}";
        OnPropertyChanged(nameof(HasActiveSessions));
        OnPropertyChanged(nameof(HasSingleActiveSession));
        OnPropertyChanged(nameof(HasBackgroundSessions));

        if (Interlocked.CompareExchange(ref _resourceRefreshInFlight, 1, 0) == 0)
        {
            var totalSaved = _totalSavedCount;
            var activeCount = _activeProfileCount;
            _ = Task.Run(() =>
            {
                try
                {
                    var snapshot = _resourceMonitor.CaptureSnapshot(totalSaved, activeCount);
                    var assessment = ResourcePressureEvaluator.Evaluate(snapshot);
                    var dispatcher = System.Windows.Application.Current?.Dispatcher;
                    if (dispatcher is not null && !dispatcher.HasShutdownStarted)
                    {
                        dispatcher.BeginInvoke(() => ApplyResourceSnapshot(snapshot, assessment));
                    }
                    else
                    {
                        ApplyResourceSnapshot(snapshot, assessment);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Background resource usage capture failed.");
                }
                finally
                {
                    Interlocked.Exchange(ref _resourceRefreshInFlight, 0);
                }
            });
        }

        if (AutoSleepEnabled && !_autoSleepSweepRunning)
        {
            _ = TryAutoSleepIdleProfilesAsync();
        }
    }

    private void ApplyResourceSnapshot(
        Switchly.Domain.Diagnostics.ResourceSnapshot snapshot,
        Switchly.Domain.Diagnostics.ResourceAssessment assessment)
    {
        var appMb = Math.Max(0, snapshot.AppWorkingSetBytes) / (1024.0 * 1024.0);
        ResourceStatusText = assessment.StatusSummary;
        FooterRamSummary = $"RAM App: {appMb:F0} MB  •  Sistem: {snapshot.SystemMemoryLoadPercent}%";

        if (string.IsNullOrWhiteSpace(assessment.NonModalWarningMessage))
        {
            _memoryWarningDismissed = false;
        }

        MemoryWarningMessage = assessment.NonModalWarningMessage;
        OnPropertyChanged(nameof(HasMemoryWarning));
    }

    public async Task CloseBackgroundSessionsAsync()
    {
        ErrorMessage = null;
        var keepProfileId = _activeDockedProfileId ?? _lastFocusedProfileId;
        if (!keepProfileId.HasValue)
        {
            return;
        }

        var activeIds = _sessionManager.GetActiveSessions()
            .Select(s => s.ProfileId)
            .Where(id => id != keepProfileId.Value)
            .ToList();

        foreach (var id in activeIds)
        {
            await _windowCoordinator.CloseProfileWindowsAsync(id);
            _profileLastActiveUtc.Remove(id);
        }

        RefreshResourceUsage();
    }

    public async Task CloseAllSessionsAsync()
    {
        ErrorMessage = null;
        var activeIds = _sessionManager.GetActiveSessions()
            .Select(s => s.ProfileId)
            .ToList();

        foreach (var id in activeIds)
        {
            await _windowCoordinator.CloseProfileWindowsAsync(id);
            _profileLastActiveUtc.Remove(id);
        }

        RefreshResourceUsage();
    }

    private async Task TryAutoSleepIdleProfilesAsync()
    {
        _autoSleepSweepRunning = true;
        try
        {
            var now = DateTimeOffset.UtcNow;
            var idleCandidates = _sessionManager.GetActiveSessions()
                .Select(s => s.ProfileId)
                .Where(id =>
                    (!_activeDockedProfileId.HasValue || id != _activeDockedProfileId.Value) &&
                    !_windowCoordinator.HasOpenPopoutWindow(id) &&
                    _profileLastActiveUtc.TryGetValue(id, out var lastUtc) &&
                    now - lastUtc >= IdleAutoSleepThreshold)
                .ToList();

            foreach (var id in idleCandidates)
            {
                _logger.LogInformation("Auto-sleeping idle background profile {ProfileId} after {Minutes} minutes.", id, IdleAutoSleepThreshold.TotalMinutes);
                await _windowCoordinator.CloseProfileWindowsAsync(id);
                _profileLastActiveUtc.Remove(id);
            }

            if (idleCandidates.Count > 0)
            {
                RefreshResourceUsage();
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Auto-sleep sweep encountered an error.");
        }
        finally
        {
            _autoSleepSweepRunning = false;
        }
    }

    private void LoadAutoSleepPreference()
    {
        try
        {
            if (File.Exists(_autoSleepPreferencePath))
            {
                var raw = File.ReadAllText(_autoSleepPreferencePath).Trim();
                _autoSleepEnabled = !string.Equals(raw, "OFF", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch
        {
            _autoSleepEnabled = true;
        }
    }

    public async Task LoadAsync()
    {
        ErrorMessage = null;
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var profileService = scope.ServiceProvider.GetRequiredService<IProfileService>();
            var groupService = scope.ServiceProvider.GetRequiredService<IGroupService>();

            _allProfiles = [.. await profileService.ListAsync(includeArchived: true)];
            _totalSavedCount = _allProfiles.Count(p => !p.IsArchived);
            RefreshResourceUsage();

            await ReloadGroupCollectionsAsync(groupService);
            await ApplyFilterAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load workspace data.");
            ErrorMessage = $"Gagal memuat workspace: {ex.Message}";
        }
    }

    public async Task SelectSectionAsync(WorkspaceSection section, ProfileGroup? group = null)
    {
        _activeSection = section;
        _selectedGroup = group;
        SectionTitle = section switch
        {
            WorkspaceSection.Favorites => "Favorit",
            WorkspaceSection.Archived => "Arsip",
            WorkspaceSection.Group when group is not null => $"Grup: {group.Name}",
            _ => "Semua Profil",
        };

        SectionSubtitle = section switch
        {
            WorkspaceSection.Favorites => "Profil favorit Anda untuk akses cepat.",
            WorkspaceSection.Archived => "Profil yang diarsipkan. Klik kanan untuk memulihkan.",
            WorkspaceSection.Group when group is not null && !string.IsNullOrWhiteSpace(group.DefaultUrl) =>
                $"Menampilkan profil di grup '{group.Name}' — klik baris profil untuk membuka {group.DefaultUrl}.",
            WorkspaceSection.Group when group is not null =>
                $"Menampilkan profil yang tergabung dalam grup '{group.Name}'.",
            _ => "Klik baris profil untuk membuka sesi browser terisolasi.",
        };

        foreach (var item in ManualGroupItems)
        {
            item.IsSelected = section == WorkspaceSection.Group && group is not null && item.GroupId == group.GroupId;
        }

        OnPropertyChanged(nameof(SelectedGroup));
        OnPropertyChanged(nameof(IsGroupSectionSelected));
        OnPropertyChanged(nameof(EmptyStateTitle));
        OnPropertyChanged(nameof(EmptyStateDescription));
        OnPropertyChanged(nameof(EmptyStatePrimaryButtonLabel));
        await ApplyFilterAsync();
    }

    public async Task CreateProfileAsync(CreateProfileCommand command, IReadOnlyList<Guid>? manualGroupIds = null)
    {
        ErrorMessage = null;
        using var scope = _scopeFactory.CreateScope();
        var profileService = scope.ServiceProvider.GetRequiredService<IProfileService>();
        var created = await profileService.CreateAsync(command);

        if (manualGroupIds is { Count: > 0 })
        {
            var groupService = scope.ServiceProvider.GetRequiredService<IGroupService>();
            foreach (var groupId in manualGroupIds.Distinct())
            {
                await groupService.AssignProfileToManualGroupAsync(created.ProfileId, groupId);
            }
        }

        await LoadAsync();
    }

    public async Task UpdateProfileAsync(UpdateProfileCommand command, IReadOnlyList<Guid>? manualGroupIds = null)
    {
        ErrorMessage = null;
        using var scope = _scopeFactory.CreateScope();
        var profileService = scope.ServiceProvider.GetRequiredService<IProfileService>();
        var updated = await profileService.UpdateAsync(command);
        var groupService = scope.ServiceProvider.GetRequiredService<IGroupService>();

        var desiredSet = manualGroupIds?.ToHashSet() ?? [];
        var existingGroups = await groupService.GetGroupsForProfileAsync(updated.ProfileId, includeHidden: true);
        var existingManualIds = existingGroups
            .Where(g => g.Kind == GroupKind.Manual)
            .Select(g => g.GroupId)
            .ToHashSet();

        foreach (var toRemove in existingManualIds.Except(desiredSet))
        {
            await groupService.RemoveProfileFromManualGroupAsync(updated.ProfileId, toRemove);
        }

        foreach (var toAdd in desiredSet.Except(existingManualIds))
        {
            await groupService.AssignProfileToManualGroupAsync(updated.ProfileId, toAdd);
        }

        await LoadAsync();
    }

    public async Task<IReadOnlyList<Guid>> GetManualGroupIdsForProfileAsync(Guid profileId)
    {
        using var scope = _scopeFactory.CreateScope();
        var groupService = scope.ServiceProvider.GetRequiredService<IGroupService>();
        var groups = await groupService.GetGroupsForProfileAsync(profileId, includeHidden: false);
        return groups.Where(g => g.Kind == GroupKind.Manual).Select(g => g.GroupId).ToList();
    }

    public async Task DuplicateProfileAsync(Guid profileId)
    {
        ErrorMessage = null;
        var decision = _entitlementService.CanCreateProfile(_totalSavedCount);
        if (!decision.IsAllowed)
        {
            UpgradePromptRequested?.Invoke(decision.Reason);
            return;
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var profileService = scope.ServiceProvider.GetRequiredService<IProfileService>();
            await profileService.DuplicateConfigurationAsync(new DuplicateProfileCommand(profileId));
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to duplicate profile {ProfileId}.", profileId);
            ErrorMessage = $"Gagal menduplikat profil: {ex.Message}";
        }
    }

    public async Task ToggleFavoriteAsync(BrowserProfile profile)
    {
        ErrorMessage = null;
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var profileService = scope.ServiceProvider.GetRequiredService<IProfileService>();
            await profileService.SetFavoriteAsync(profile.ProfileId, !profile.IsFavorite);
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to toggle favorite on profile {ProfileId}.", profile.ProfileId);
            ErrorMessage = $"Gagal mengubah status favorit: {ex.Message}";
        }
    }

    public async Task ToggleArchiveAsync(BrowserProfile profile)
    {
        ErrorMessage = null;
        if (profile.IsArchived)
        {
            var decision = _entitlementService.CanCreateProfile(_totalSavedCount);
            if (!decision.IsAllowed)
            {
                UpgradePromptRequested?.Invoke(decision.Reason);
                return;
            }
        }

        try
        {
            if (!profile.IsArchived && _sessionManager.GetState(profile.ProfileId) == ProfileRuntimeState.Active)
            {
                await _windowCoordinator.CloseProfileWindowsAsync(profile.ProfileId);
            }

            using var scope = _scopeFactory.CreateScope();
            var profileService = scope.ServiceProvider.GetRequiredService<IProfileService>();
            await profileService.SetArchivedAsync(profile.ProfileId, !profile.IsArchived);
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to toggle archive on profile {ProfileId}.", profile.ProfileId);
            ErrorMessage = $"Gagal mengarsipkan/memulihkan profil: {ex.Message}";
        }
    }

    public Switchly.Domain.Entitlements.FeatureEntitlementDecision EvaluateCanOpenProfile(Guid profileId)
    {
        var orderedActiveIds = _allProfiles
            .Where(p => !p.IsArchived)
            .OrderBy(p => p.CreatedAtUtc)
            .ThenBy(p => p.ProfileId)
            .Select(p => p.ProfileId)
            .ToList();
        return _entitlementService.CanOpenProfile(profileId, orderedActiveIds);
    }

    public async Task DeleteProfileAsync(BrowserProfile profile)
    {
        ErrorMessage = null;
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var profileService = scope.ServiceProvider.GetRequiredService<IProfileService>();
            var isActive = _sessionManager.GetState(profile.ProfileId) == ProfileRuntimeState.Active;
            await profileService.DeleteAsync(profile.ProfileId, isActive);
            await LoadAsync();
        }
        catch (ProfileInUseException)
        {
            ErrorMessage = $"Profil '{profile.Name}' sedang aktif. Tutup sesinya terlebih dahulu sebelum menghapus.";
        }
    }

    public bool IsProfileSessionActive(Guid profileId)
        => _sessionManager.GetState(profileId) == ProfileRuntimeState.Active;

    public async Task<ProfileCacheClearResult?> ClearProfileCacheAsync(BrowserProfile profile, bool reopenIfActive = false)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ErrorMessage = null;

        try
        {
            var wasActive = IsProfileSessionActive(profile.ProfileId);
            if (wasActive)
            {
                await _windowCoordinator.CloseProfileWindowsAsync(profile.ProfileId);
                // Allow Chromium network/storage utility processes a brief window to release disk cache handles.
                await Task.Delay(250);
            }

            ProfileCacheClearResult result;
            using (var scope = _scopeFactory.CreateScope())
            {
                var profileService = scope.ServiceProvider.GetRequiredService<IProfileService>();
                result = await Task.Run(() =>
                    profileService.ClearCacheAsync(profile.ProfileId, isProfileActive: false));
            }

            RefreshResourceUsage();

            if (wasActive && reopenIfActive)
            {
                await OpenOrFocusProfileAsync(profile);
            }

            return result;
        }
        catch (ProfileInUseException)
        {
            ErrorMessage = $"Profil '{profile.Name}' masih menahan kunci sesi. Tutup sesi terlebih dahulu lalu ulangi.";
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to clear cache for profile {ProfileId}.", profile.ProfileId);
            ErrorMessage = $"Gagal membersihkan cache profil '{profile.Name}': {ex.Message}";
            return null;
        }
    }

    public async Task OpenOrFocusProfileAsync(BrowserProfile profile)
    {
        ErrorMessage = null;
        var openDecision = EvaluateCanOpenProfile(profile.ProfileId);
        if (!openDecision.IsAllowed)
        {
            UpgradePromptRequested?.Invoke(openDecision.Reason);
            return;
        }

        try
        {
            var activeGroup = _activeSection == WorkspaceSection.Group ? _selectedGroup : null;
            await _windowCoordinator.OpenOrFocusProfileAsync(
                profile,
                workspaceGroupId: activeGroup?.GroupId,
                workspaceGroupName: activeGroup?.Name,
                targetUrl: activeGroup?.DefaultUrl);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to open profile {ProfileId}.", profile.ProfileId);
            ErrorMessage = $"Gagal membuka profil '{profile.Name}': {ex.Message}";
        }
    }

    public async Task OpenNewWindowAsync(BrowserProfile profile)
    {
        ErrorMessage = null;
        var openDecision = EvaluateCanOpenProfile(profile.ProfileId);
        if (!openDecision.IsAllowed)
        {
            UpgradePromptRequested?.Invoke(openDecision.Reason);
            return;
        }

        try
        {
            var targetUrl = _activeSection == WorkspaceSection.Group ? _selectedGroup?.DefaultUrl : null;
            await _windowCoordinator.OpenNewWindowForProfileAsync(profile, targetUrl);
            _lastFocusedProfileId ??= profile.ProfileId;
            RefreshResourceUsage();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to open new window for profile {ProfileId}.", profile.ProfileId);
            ErrorMessage = $"Gagal membuka jendela baru: {ex.Message}";
        }
    }

    public async Task CloseProfileSessionAsync(Guid profileId)
    {
        ErrorMessage = null;
        await _windowCoordinator.CloseProfileWindowsAsync(profileId);
    }

    public async Task CreateManualGroupAsync(string name, string? defaultUrl = null)
    {
        ErrorMessage = null;
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var groupService = scope.ServiceProvider.GetRequiredService<IGroupService>();
            await groupService.CreateManualGroupAsync(name, defaultUrl);
            await RefreshGroupsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to create manual group.");
            ErrorMessage = $"Gagal membuat grup: {ex.Message}";
        }
    }

    public async Task RenameManualGroupAsync(ProfileGroup group, string newName)
    {
        await UpdateManualGroupAsync(group, newName, group.DefaultUrl);
    }

    public async Task UpdateManualGroupAsync(ProfileGroup group, string newName, string? defaultUrl)
    {
        ErrorMessage = null;
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var groupService = scope.ServiceProvider.GetRequiredService<IGroupService>();
            var updated = await groupService.UpdateManualGroupAsync(group.GroupId, newName, defaultUrl);
            if (_selectedGroup?.GroupId == group.GroupId)
            {
                await SelectSectionAsync(WorkspaceSection.Group, updated);
            }

            await LoadAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to update manual group {GroupId}.", group.GroupId);
            ErrorMessage = $"Gagal memperbarui grup: {ex.Message}";
        }
    }

    public async Task CloseGroupWorkspacesAsync(ProfileGroup group)
    {
        ErrorMessage = null;
        var matching = ActiveWorkspaces
            .Where(w => w.WorkspaceGroupId == group.GroupId)
            .ToList();

        foreach (var item in matching)
        {
            await _windowCoordinator.CloseDockedWorkspaceAsync(item.ProfileId, item.WorkspaceGroupId);
        }

        RefreshResourceUsage();
    }

    public async Task DeleteManualGroupAsync(ProfileGroup group)
    {
        ErrorMessage = null;
        using var scope = _scopeFactory.CreateScope();
        var groupService = scope.ServiceProvider.GetRequiredService<IGroupService>();
        await groupService.DeleteManualGroupAsync(group.GroupId);
        if (_selectedGroup?.GroupId == group.GroupId)
        {
            await SelectSectionAsync(WorkspaceSection.AllProfiles);
        }

        await LoadAsync();
    }

    public async Task HideGroupAsync(ProfileGroup group)
    {
        ErrorMessage = null;
        using var scope = _scopeFactory.CreateScope();
        var groupService = scope.ServiceProvider.GetRequiredService<IGroupService>();
        await groupService.SetGroupHiddenAsync(group.GroupId, true);
        if (_selectedGroup?.GroupId == group.GroupId)
        {
            await SelectSectionAsync(WorkspaceSection.AllProfiles);
        }

        await RefreshGroupsAsync();
    }

    private async Task RefreshGroupsAsync()
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var groupService = scope.ServiceProvider.GetRequiredService<IGroupService>();
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.HasShutdownStarted)
            {
                return;
            }

            var op = dispatcher.InvokeAsync(
                () => ReloadGroupCollectionsAsync(groupService));
            await await op;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to refresh groups.");
        }
    }

    private async Task ReloadGroupCollectionsAsync(IGroupService groupService)
    {
        var groups = await groupService.ListGroupsAsync(includeHidden: false);
        ManualGroups.Clear();
        ManualGroupItems.Clear();
        WebsiteGroups.Clear();
        var groupNamesByProfile = new Dictionary<Guid, List<string>>();

        foreach (var group in groups)
        {
            if (group.Kind == GroupKind.Manual)
            {
                ManualGroups.Add(group);
                var memberIds = await groupService.GetProfileIdsInGroupAsync(group.GroupId);
                var isSelected = _activeSection == WorkspaceSection.Group && _selectedGroup?.GroupId == group.GroupId;
                ManualGroupItems.Add(new ManualGroupItemViewModel(group, memberIds.Count, isSelected));
                foreach (var profileId in memberIds)
                {
                    if (!groupNamesByProfile.TryGetValue(profileId, out var list))
                    {
                        list = [];
                        groupNamesByProfile[profileId] = list;
                    }

                    list.Add(group.Name);
                }
            }
            else
            {
                WebsiteGroups.Add(group);
            }
        }

        _profileFullGroupTooltipMap = groupNamesByProfile.ToDictionary(
            kvp => kvp.Key,
            kvp => string.Join(", ", kvp.Value));
        _profileManualGroupMap = groupNamesByProfile.ToDictionary(
            kvp => kvp.Key,
            kvp => kvp.Value.Count == 1
                ? kvp.Value[0]
                : $"{kvp.Value[0]} +{kvp.Value.Count - 1}");
        OnPropertyChanged(nameof(HasWebsiteGroups));
        OnPropertyChanged(nameof(HasManualGroups));
    }

    private async Task ApplyFilterAsync()
    {
        var version = ++_filterVersion;
        try
        {
            IReadOnlySet<Guid>? allowedIds = null;
            if (_activeSection == WorkspaceSection.Group && _selectedGroup is not null)
            {
                using var scope = _scopeFactory.CreateScope();
                var groupService = scope.ServiceProvider.GetRequiredService<IGroupService>();
                var ids = await groupService.GetProfileIdsInGroupAsync(_selectedGroup.GroupId);

                // Abort if a newer filter change arrived while awaiting SQLite (F-04).
                if (version != _filterVersion)
                {
                    return;
                }

                // D15: Strict Group Filter — always filter strictly to profiles assigned to this group
                // so the displayed rows match the sidebar member count badge 1:1.
                allowedIds = ids.ToHashSet();
            }

            var criteria = new ProfileFilterCriteria(
                SearchText: _searchText,
                FavoritesOnly: _activeSection == WorkspaceSection.Favorites,
                ArchivedOnly: _activeSection == WorkspaceSection.Archived,
                AllowedProfileIds: allowedIds);

            var filtered = ProfileFilter.Apply(_allProfiles, criteria);
            var activeMap = _sessionManager.GetActiveSessions().ToDictionary(s => s.ProfileId, s => s.OpenWindowCount);

            var items = filtered.Select(profile =>
            {
                var state = _sessionManager.GetState(profile.ProfileId);
                var windowCount = activeMap.TryGetValue(profile.ProfileId, out var c) ? c : 0;
                var isDocked = _activeDockedProfileId.HasValue && profile.ProfileId == _activeDockedProfileId.Value;
                _profileManualGroupMap.TryGetValue(profile.ProfileId, out var groupName);
                _profileFullGroupTooltipMap.TryGetValue(profile.ProfileId, out var fullGroupsTooltip);
                return new ProfileListItemViewModel(profile, state, windowCount, isDocked, groupName, fullGroupsTooltip);
            });

            items = _statusFilter switch
            {
                ProfileStatusFilter.Running => items.Where(i => i.IsActive),
                ProfileStatusFilter.Inactive => items.Where(i => !i.IsActive),
                _ => items,
            };

            items = _sortOrder switch
            {
                ProfileSortOrder.NameAsc => items.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase),
                ProfileSortOrder.RecentlyUsed => items
                    .OrderByDescending(i => i.LastOpenedUtc ?? DateTimeOffset.MinValue)
                    .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase),
                ProfileSortOrder.NewestCreated => items
                    .OrderByDescending(i => i.CreatedUtc)
                    .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase),
                ProfileSortOrder.GroupAsc => items
                    .OrderBy(i => i.HasManualGroup ? 0 : 1)
                    .ThenBy(i => i.GroupBadgeLabel, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase),
                _ => items
                    .OrderByDescending(i => i.IsCurrentlyDocked)
                    .ThenByDescending(i => i.IsActive)
                    .ThenByDescending(i => i.IsFavorite)
                    .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase),
            };

            VisibleProfiles.Clear();
            foreach (var item in items)
            {
                VisibleProfiles.Add(item);
            }

            IsEmpty = VisibleProfiles.Count == 0;
            OnPropertyChanged(nameof(VisibleProfileCountLabel));
            NotifySelectionChanged();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to apply profile filter.");
        }
    }

    private void OnSessionStateChanged(ProfileSessionSnapshot snapshot)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            return;
        }

        void Apply()
        {
            var item = VisibleProfiles.FirstOrDefault(p => p.ProfileId == snapshot.ProfileId);
            if (item is not null)
            {
                item.RuntimeState = snapshot.State;
                item.OpenWindowCount = snapshot.OpenWindowCount;
            }

            _activeProfileCount = _sessionManager.GetActiveSessions().Count;
            OnPropertyChanged(nameof(ResourceStatusText));
            OnPropertyChanged(nameof(HasActiveSessions));
            OnPropertyChanged(nameof(HasBackgroundSessions));
        }

        if (dispatcher.CheckAccess())
        {
            Apply();
        }
        else
        {
            dispatcher.BeginInvoke(Apply);
        }
    }
}
