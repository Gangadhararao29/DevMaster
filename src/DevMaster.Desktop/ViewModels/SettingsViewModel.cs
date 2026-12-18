using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevMaster.Core.Common;
using DevMaster.Core.Enums;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Desktop.Services;

namespace DevMaster.Desktop.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly IThemeService _themeService;
    private readonly IDesktopSettingsService _desktopSettings;
    private readonly IDevMasterStore _store;
    private readonly ILaunchToolDetector _toolDetector;
    private readonly IConfigTransferService _transferService;
    private readonly ILegacyMigrationService _legacyMigration;
    private readonly IDiagnosticsService _diagnosticsService;
    private readonly IFilePicker _filePicker;
    private readonly IFolderPicker _folderPicker;
    private readonly IClipboardService _clipboard;
    private readonly INotificationService _notifications;
    private readonly INavigationService _navigation;
    private readonly WorkspaceSessionState _session;
    private readonly AppPaths _paths;

    [ObservableProperty] private bool _isDarkTheme;
    [ObservableProperty] private bool _minimizeToTrayOnClose;
    [ObservableProperty] private bool _showTrayIcon = true;
    [ObservableProperty] private bool _offlineMode;
    [ObservableProperty] private DiagnosticsSummary? _diagnostics;
    [ObservableProperty] private string _importStatusMessage = string.Empty;
    [ObservableProperty] private string _selectedCategory = "General";

    public IReadOnlyList<string> Categories { get; } = ["General", "Developer Tools", "Storage & Migration", "Diagnostics"];
    public bool IsGeneralCategory => SelectedCategory == "General";
    public bool IsDeveloperToolsCategory => SelectedCategory == "Developer Tools";
    public bool IsStorageCategory => SelectedCategory == "Storage & Migration";
    public bool IsDiagnosticsCategory => SelectedCategory == "Diagnostics";

    partial void OnSelectedCategoryChanged(string value)
    {
        OnPropertyChanged(nameof(IsGeneralCategory));
        OnPropertyChanged(nameof(IsDeveloperToolsCategory));
        OnPropertyChanged(nameof(IsStorageCategory));
        OnPropertyChanged(nameof(IsDiagnosticsCategory));
    }

    public ObservableCollection<LaunchToolStatus> LaunchTools { get; } = [];

    public string DataDirectory => _paths.DataDirectory;
    public string DatabasePath => _paths.DatabasePath;
    public string LogsDirectory => _paths.LogsDirectory;
    public string BackupsDirectory => _paths.BackupsDirectory;

    public SettingsViewModel(
        IThemeService themeService,
        IDesktopSettingsService desktopSettings,
        IDevMasterStore store,
        ILaunchToolDetector toolDetector,
        IConfigTransferService transferService,
        ILegacyMigrationService legacyMigration,
        IDiagnosticsService diagnosticsService,
        IFilePicker filePicker,
        IFolderPicker folderPicker,
        IClipboardService clipboard,
        INotificationService notifications,
        INavigationService navigation,
        WorkspaceSessionState session,
        AppPaths paths)
    {
        _themeService = themeService;
        _desktopSettings = desktopSettings;
        _store = store;
        _toolDetector = toolDetector;
        _transferService = transferService;
        _legacyMigration = legacyMigration;
        _diagnosticsService = diagnosticsService;
        _filePicker = filePicker;
        _folderPicker = folderPicker;
        _clipboard = clipboard;
        _notifications = notifications;
        _navigation = navigation;
        _session = session;
        _paths = paths;

        _isDarkTheme = themeService.IsDarkTheme;
        _themeService.ThemeChanged += (_, dark) => IsDarkTheme = dark;

        _navigation.Navigated += async (_, key) =>
        {
            if (key == NavigationPageKey.Settings)
            {
                await RefreshAsync();
            }
        };
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        var settings = await _desktopSettings.LoadAsync();
        MinimizeToTrayOnClose = settings.MinimizeToTrayOnClose;
        ShowTrayIcon = settings.ShowTrayIcon;
        OfflineMode = settings.OfflineMode;

        var tools = await _toolDetector.DetectToolsAsync();
        LaunchTools.Clear();
        foreach (var t in tools)
        {
            LaunchTools.Add(t);
        }

        Diagnostics = await _diagnosticsService.GetDiagnosticsAsync();
    }

    [RelayCommand]
    private void SetLightTheme()
    {
        _themeService.ApplyTheme("Light");
        _notifications.Notify("Theme updated", "Switched to Light theme.", StatusTone.Success);
    }

    [RelayCommand]
    private void SetDarkTheme()
    {
        _themeService.ApplyTheme("Dark");
        _notifications.Notify("Theme updated", "Switched to Dark theme.", StatusTone.Success);
    }

    [RelayCommand]
    public async Task SaveGeneralPreferencesAsync()
    {
        var current = await _desktopSettings.LoadAsync();
        current.MinimizeToTrayOnClose = MinimizeToTrayOnClose;
        current.ShowTrayIcon = ShowTrayIcon;
        current.OfflineMode = OfflineMode;
        current.Theme = _themeService.CurrentThemeName;
        await _desktopSettings.SaveAsync(current);
        _notifications.Notify("Preferences saved", "Updated desktop behavior settings.", StatusTone.Success);
    }

    [RelayCommand]
    public async Task SetToolOverrideAsync(LaunchToolStatus? tool)
    {
        if (tool is null) return;
        var initialDir = Path.GetDirectoryName(tool.ResolvedPath ?? tool.ConfiguredOverridePath);
        var selected = await _filePicker.PickOpenFileAsync(
            $"Locate {tool.DisplayName}",
            "Executables (*.exe)|*.exe|All Files (*.*)|*.*",
            initialDir);

        if (string.IsNullOrWhiteSpace(selected)) return;

        await _store.SetToolPathOverrideAsync(tool.Id, selected);
        await RefreshAsync();
        _notifications.Notify("Tool override saved", $"Updated path for {tool.DisplayName}.", StatusTone.Success);
    }

    [RelayCommand]
    public async Task ClearToolOverrideAsync(LaunchToolStatus? tool)
    {
        if (tool is null) return;
        await _store.SetToolPathOverrideAsync(tool.Id, null);
        await RefreshAsync();
        _notifications.Notify("Override cleared", $"Restored auto-detection for {tool.DisplayName}.", StatusTone.Info);
    }

    [RelayCommand]
    public async Task ClearCommandApprovalsAsync()
    {
        await _store.ClearCommandApprovalsAsync();
        _notifications.Notify("Approvals cleared", "All stored SHA-256 command approvals were reset.", StatusTone.Info);
    }

    [RelayCommand]
    public async Task ImportConfigJsonAsync()
    {
        var path = await _filePicker.PickOpenFileAsync(
            "Import DevCompass / DevMaster Config JSON",
            "JSON Files (*.json)|*.json|All Files (*.*)|*.*");
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            var raw = await File.ReadAllTextAsync(path);
            var preview = await _transferService.PreviewImportAsync(raw, merge: true);
            if (!preview.IsValid)
            {
                ImportStatusMessage = $"Validation failed: {string.Join("; ", preview.Errors)}";
                _notifications.Notify("Import failed", ImportStatusMessage, StatusTone.Danger);
                return;
            }

            var report = await _transferService.ApplyImportAsync(raw, merge: true);
            _session.NotifyProjectsCatalogChanged();
            ImportStatusMessage = $"Imported {report.ProjectsImported} new and {report.ProjectsUpdated} updated project(s).";
            _notifications.Notify("Import succeeded", ImportStatusMessage, StatusTone.Success);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ImportStatusMessage = ex.Message;
            _notifications.Notify("Import error", ex.Message, StatusTone.Danger);
        }
    }

    [RelayCommand]
    public async Task ImportLegacyDevCompassFolderAsync()
    {
        var folder = await _folderPicker.PickFolderAsync();
        if (string.IsNullOrWhiteSpace(folder)) return;

        try
        {
            var report = await _legacyMigration.ImportFromDevCompassDirectoryAsync(folder, dryRun: false);
            _session.NotifyProjectsCatalogChanged();
            ImportStatusMessage =
                $"Legacy DevCompass import: {report.ProjectsImported} projects, {report.ToolOverridesImported} tool overrides.";
            _notifications.Notify("Legacy import complete", ImportStatusMessage, StatusTone.Success);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ImportStatusMessage = ex.Message;
            _notifications.Notify("Legacy import error", ex.Message, StatusTone.Danger);
        }
    }

    [RelayCommand]
    public async Task ImportLegacyDevDoctorDatabaseAsync()
    {
        var dbPath = await _filePicker.PickOpenFileAsync(
            "Select Legacy Dev Doctor SQLite Database",
            "SQLite Databases (*.db;*.sqlite;*.sqlite3)|*.db;*.sqlite;*.sqlite3|All Files (*.*)|*.*");
        if (string.IsNullOrWhiteSpace(dbPath)) return;

        try
        {
            var report = await _legacyMigration.ImportFromDevDoctorDatabaseAsync(dbPath, dryRun: false);
            ImportStatusMessage =
                $"Legacy Dev Doctor DB import: {report.HistoryEntriesImported} scans, {report.InstallationsImported} installs, {report.ProfilesImported} profiles.";
            _notifications.Notify("Legacy DB imported", ImportStatusMessage, StatusTone.Success);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ImportStatusMessage = ex.Message;
            _notifications.Notify("Legacy DB import error", ex.Message, StatusTone.Danger);
        }
    }

    [RelayCommand]
    public async Task ExportSanitizedConfigAsync()
    {
        var targetPath = await _filePicker.PickSaveFileAsync(
            "Export Sanitized DevMaster Config",
            "JSON Files (*.json)|*.json",
            "devmaster-config.json",
            _paths.ExportsDirectory);
        if (string.IsNullOrWhiteSpace(targetPath)) return;

        try
        {
            var json = await _transferService.ExportSanitizedConfigJsonAsync();
            await File.WriteAllTextAsync(targetPath, json);
            _notifications.Notify("Config exported", $"Exported sanitized configuration to '{targetPath}'.", StatusTone.Success);
        }
        catch (Exception ex)
        {
            _notifications.Notify("Export failed", ex.Message, StatusTone.Danger);
        }
    }

    [RelayCommand]
    public async Task CopyDiagnosticsMarkdownAsync()
    {
        var md = await _diagnosticsService.FormatDiagnosticsMarkdownAsync();
        _clipboard.TrySetText(md);
        _notifications.Notify("Diagnostics copied", "Diagnostic summary copied to clipboard as Markdown.", StatusTone.Success);
    }
}
