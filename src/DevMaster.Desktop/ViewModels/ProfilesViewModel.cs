using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevMaster.Core.Enums;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Desktop.Services;
using DevMaster.Infrastructure.FileSystem;

namespace DevMaster.Desktop.ViewModels;

public sealed partial class EditableProfileRule : ObservableObject
{
    [ObservableProperty] private string _toolId = "git";
    [ObservableProperty] private bool _required = true;
    [ObservableProperty] private string _compatibleRange = "*";
    [ObservableProperty] private string _recommendedVersion = "1.0.0";

    public static EditableProfileRule FromModel(ProfileToolRule r) => new()
    {
        ToolId = r.ToolId,
        Required = r.Required,
        CompatibleRange = r.CompatibleRange,
        RecommendedVersion = r.RecommendedVersion
    };

    public ProfileToolRule ToModel() => new(
        ToolId.Trim(),
        Required,
        string.IsNullOrWhiteSpace(CompatibleRange) ? "*" : CompatibleRange.Trim(),
        string.IsNullOrWhiteSpace(RecommendedVersion) ? "*" : RecommendedVersion.Trim());
}

public sealed partial class ProfilesViewModel : ObservableObject
{
    private readonly IDevelopmentProfileService _profileService;
    private readonly IToolScanner _scanner;
    private readonly IOfflineModeProvider _offlineModeProvider;
    private readonly IFilePicker _filePicker;
    private readonly INavigationService _navigation;
    private readonly INotificationService _notifications;
    private readonly WorkspaceSessionState _session;

    [ObservableProperty] private DevelopmentProfile? _selectedProfile;
    [ObservableProperty] private ProfileValidationReport? _validationReport;
    [ObservableProperty] private bool _isChecking;
    [ObservableProperty] private string _customName = string.Empty;
    [ObservableProperty] private string _customDescription = string.Empty;

    public ObservableCollection<DevelopmentProfile> Profiles { get; } = [];
    public ObservableCollection<ProfileCheckItem> CheckItems { get; } = [];
    public ObservableCollection<EditableProfileRule> CustomRules { get; } = [];

    public bool IsCustomSelected => SelectedProfile is { IsBuiltIn: false };

    public string ValidationBadgeText => ValidationReport?.Ready == true ? "Ready" : "Needs Setup";

    public StatusTone ValidationBadgeTone => ValidationReport?.Ready == true ? StatusTone.Success : StatusTone.Warning;

    partial void OnValidationReportChanged(ProfileValidationReport? value)
    {
        OnPropertyChanged(nameof(ValidationBadgeText));
        OnPropertyChanged(nameof(ValidationBadgeTone));
    }

    public ProfilesViewModel(
        IDevelopmentProfileService profileService,
        IToolScanner scanner,
        IOfflineModeProvider offlineModeProvider,
        IFilePicker filePicker,
        INavigationService navigation,
        INotificationService notifications,
        WorkspaceSessionState session)
    {
        _profileService = profileService;
        _scanner = scanner;
        _offlineModeProvider = offlineModeProvider;
        _filePicker = filePicker;
        _navigation = navigation;
        _notifications = notifications;
        _session = session;

        _navigation.Navigated += async (_, key) =>
        {
            if (key == NavigationPageKey.Profiles)
            {
                await LoadProfilesAsync();
            }
        };
    }

    partial void OnSelectedProfileChanged(DevelopmentProfile? value)
    {
        OnPropertyChanged(nameof(IsCustomSelected));
        CustomRules.Clear();
        if (value is not null)
        {
            CustomName = value.Name;
            CustomDescription = value.Description;
            foreach (var r in value.Rules) CustomRules.Add(EditableProfileRule.FromModel(r));
        }
        ValidationReport = null;
        CheckItems.Clear();
    }

    [RelayCommand]
    public async Task LoadProfilesAsync()
    {
        var list = await _profileService.ListAllProfilesAsync();
        var prevId = SelectedProfile?.Id;
        Profiles.Clear();
        foreach (var p in list) Profiles.Add(p);

        SelectedProfile = (!string.IsNullOrWhiteSpace(prevId)
                ? Profiles.FirstOrDefault(p => p.Id == prevId)
                : null)
            ?? Profiles.FirstOrDefault();
    }

    [RelayCommand]
    public async Task CheckWorkstationAsync()
    {
        if (SelectedProfile is null) return;
        IsChecking = true;
        try
        {
            var offline = await _offlineModeProvider.IsOfflineAsync();
            var scan = await _scanner.ScanAllAsync(offline: offline);
            var report = _profileService.ValidateProfile(SelectedProfile, scan.Tools);
            ValidationReport = report;
            CheckItems.Clear();
            foreach (var item in report.Checks) CheckItems.Add(item);

            _notifications.Notify(
                report.Ready ? "Profile Ready" : "Profile Needs Setup",
                $"{SelectedProfile.Name}: {report.RequiredSatisfied}/{report.RequiredTotal} required tools satisfied.",
                report.Ready ? StatusTone.Success : StatusTone.Warning);
        }
        finally
        {
            IsChecking = false;
        }
    }

    [RelayCommand]
    public void FixToolInSetupAssistant(ProfileCheckItem? item)
    {
        if (item is null) return;
        _session.SetupTargetToolId = item.Rule.ToolId;
        _navigation.Navigate(NavigationPageKey.SetupAssistant);
    }

    [RelayCommand]
    public async Task DuplicateAsCustomAsync()
    {
        if (SelectedProfile is null) return;
        var custom = new DevelopmentProfile(
            Id: $"custom-{Guid.NewGuid():N}"[..16],
            Name: $"{SelectedProfile.Name} (Custom)",
            Description: SelectedProfile.Description,
            IsBuiltIn: false,
            Rules: SelectedProfile.Rules.ToList());

        await _profileService.SaveCustomProfileAsync(custom);
        await LoadProfilesAsync();
        SelectedProfile = Profiles.FirstOrDefault(p => p.Id == custom.Id);
        _notifications.Notify("Profile duplicated", $"Created custom profile '{custom.Name}'.", StatusTone.Success);
    }

    [RelayCommand]
    public void AddCustomRule() => CustomRules.Add(new EditableProfileRule());

    [RelayCommand]
    public void RemoveCustomRule(EditableProfileRule? rule)
    {
        if (rule is not null) CustomRules.Remove(rule);
    }

    [RelayCommand]
    public async Task SaveCustomChangesAsync()
    {
        if (SelectedProfile is null || SelectedProfile.IsBuiltIn)
        {
            _notifications.Notify("Built-in profile", "Duplicate a built-in profile first to customize its rules.", StatusTone.Info);
            return;
        }

        var updated = new DevelopmentProfile(
            Id: SelectedProfile.Id,
            Name: string.IsNullOrWhiteSpace(CustomName) ? SelectedProfile.Name : CustomName.Trim(),
            Description: CustomDescription.Trim(),
            IsBuiltIn: false,
            Rules: CustomRules.Select(r => r.ToModel()).ToList());

        await _profileService.SaveCustomProfileAsync(updated);
        await LoadProfilesAsync();
        SelectedProfile = Profiles.FirstOrDefault(p => p.Id == updated.Id);
        _notifications.Notify("Custom profile saved", $"Saved '{updated.Name}'.", StatusTone.Success);
    }

    [RelayCommand]
    public async Task DeleteCustomProfileAsync()
    {
        if (SelectedProfile is null || SelectedProfile.IsBuiltIn) return;
        await _profileService.DeleteCustomProfileAsync(SelectedProfile.Id);
        await LoadProfilesAsync();
        _notifications.Notify("Profile deleted", "Custom profile deleted.", StatusTone.Info);
    }

    [RelayCommand]
    public async Task ExportSelectedProfileAsync()
    {
        if (SelectedProfile is null) return;
        var path = await _filePicker.PickSaveFileAsync(
            "Export Development Profile",
            "JSON Files (*.json)|*.json",
            $"{SelectedProfile.Id}.json");
        if (string.IsNullOrWhiteSpace(path)) return;

        var json = JsonSerializer.Serialize(SelectedProfile, new JsonSerializerOptions { WriteIndented = true });
        await AtomicFileWriter.WriteAllTextAtomicAsync(path, json);
        _notifications.Notify("Profile exported", $"Saved profile JSON to '{path}'.", StatusTone.Success);
    }

    [RelayCommand]
    public async Task ImportCustomProfileAsync()
    {
        var path = await _filePicker.PickOpenFileAsync("Import Development Profile JSON", "JSON Files (*.json)|*.json");
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            var raw = await File.ReadAllTextAsync(path);
            var parsed = JsonSerializer.Deserialize<DevelopmentProfile>(raw, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (parsed is null || string.IsNullOrWhiteSpace(parsed.Name))
            {
                _notifications.Notify("Invalid profile JSON", "Profile name is required.", StatusTone.Danger);
                return;
            }

            var custom = parsed with
            {
                Id = $"custom-{Guid.NewGuid():N}"[..16],
                IsBuiltIn = false
            };
            await _profileService.SaveCustomProfileAsync(custom);
            await LoadProfilesAsync();
            SelectedProfile = Profiles.FirstOrDefault(p => p.Id == custom.Id);
            _notifications.Notify("Profile imported", $"Imported custom profile '{custom.Name}'.", StatusTone.Success);
        }
        catch (Exception ex)
        {
            _notifications.Notify("Profile import failed", ex.Message, StatusTone.Danger);
        }
    }
}
