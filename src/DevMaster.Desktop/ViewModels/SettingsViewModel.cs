using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevMaster.Core.Common;
using DevMaster.Core.Enums;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;
using DevMaster.Desktop.Services;

namespace DevMaster.Desktop.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly IThemeService _themeService;
    private readonly IDesktopSettingsService _desktopSettings;
    private readonly IDevMasterStore _store;
    private readonly IProjectDiscoveryService _discoveryService;
    private readonly ILaunchToolDetector _toolDetector;
    private readonly IConfigTransferService _transferService;
    private readonly IDiagnosticsService _diagnosticsService;
    private readonly IFilePicker _filePicker;
    private readonly IFolderPicker _folderPicker;
    private readonly IDialogService _dialogService;
    private readonly IClipboardService _clipboard;
    private readonly INotificationService _notifications;
    private readonly INavigationService _navigation;
    private readonly WorkspaceSessionState _session;
    private readonly AppPaths _paths;

    [ObservableProperty] private bool _isDarkTheme;
    [ObservableProperty] private bool _minimizeToTrayOnClose;
    [ObservableProperty] private bool _showTrayIcon = true;
    [ObservableProperty] private bool _offlineMode;
    [ObservableProperty] private int _backupRetentionCount = 10;
    [ObservableProperty] private string _workspaceRootPath = string.Empty;
    [ObservableProperty] private string _workspaceImportStatus = string.Empty;
    [ObservableProperty] private bool _isImportingWorkspaceRoot;
    [ObservableProperty] private DiagnosticsSummary? _diagnostics;
    [ObservableProperty] private bool _isLoadingDiagnostics;
    [ObservableProperty] private string? _diagnosticsErrorMessage;
    [ObservableProperty] private string _importStatusMessage = string.Empty;
    [ObservableProperty] private string _backupStatusMessage = string.Empty;
    [ObservableProperty] private string _selectedCategory = "General";
    [ObservableProperty] private string _logSearchText = string.Empty;
    [ObservableProperty] private string _logLevelFilter = "All";

    private Task? _launchToolsLoadTask;
    private Task? _backupsLoadTask;
    private Task? _diagnosticsLoadTask;

    public IReadOnlyList<string> Categories { get; } = ["General", "Workspace", "Developer Tools", "Data & Backup", "Support & Diagnostics"];
    public IReadOnlyList<string> LogLevelFilters { get; } = ["All", "Fatal", "Error", "Warning", "Information", "Debug", "Trace"];
    public ObservableCollection<string> FilteredRecentLogLines { get; } = [];
    public bool IsGeneralCategory => SelectedCategory == "General";
    public bool IsWorkspaceCategory => SelectedCategory == "Workspace";
    public bool IsDeveloperToolsCategory => SelectedCategory == "Developer Tools";
    public bool IsStorageCategory => SelectedCategory == "Data & Backup";
    public bool IsDiagnosticsCategory => SelectedCategory == "Support & Diagnostics";
    public bool IsLogsCategory => SelectedCategory == "Support & Diagnostics";

    partial void OnSelectedCategoryChanged(string value)
    {
        OnPropertyChanged(nameof(IsGeneralCategory));
        OnPropertyChanged(nameof(IsWorkspaceCategory));
        OnPropertyChanged(nameof(IsDeveloperToolsCategory));
        OnPropertyChanged(nameof(IsStorageCategory));
        OnPropertyChanged(nameof(IsDiagnosticsCategory));
        OnPropertyChanged(nameof(IsLogsCategory));

        _ = EnsureCategoryLoadedAsync(value);
    }

    partial void OnLogSearchTextChanged(string value) => UpdateFilteredLogLines();

    partial void OnLogLevelFilterChanged(string value) => UpdateFilteredLogLines();

    public ObservableCollection<LaunchToolStatus> LaunchTools { get; } = [];
    public ObservableCollection<DatabaseBackupInfo> Backups { get; } = [];

    public string DataDirectory => _paths.DataDirectory;
    public string DatabasePath => _paths.DatabasePath;
    public string LogsDirectory => _paths.LogsDirectory;
    public string BackupsDirectory => _paths.BackupsDirectory;

    public SettingsViewModel(
        IThemeService themeService,
        IDesktopSettingsService desktopSettings,
        IDevMasterStore store,
        IProjectDiscoveryService discoveryService,
        ILaunchToolDetector toolDetector,
        IConfigTransferService transferService,
        IDiagnosticsService diagnosticsService,
        IFilePicker filePicker,
        IFolderPicker folderPicker,
        IDialogService dialogService,
        IClipboardService clipboard,
        INotificationService notifications,
        INavigationService navigation,
        WorkspaceSessionState session,
        AppPaths paths)
    {
        _themeService = themeService;
        _desktopSettings = desktopSettings;
        _store = store;
        _discoveryService = discoveryService;
        _toolDetector = toolDetector;
        _transferService = transferService;
        _diagnosticsService = diagnosticsService;
        _filePicker = filePicker;
        _folderPicker = folderPicker;
        _dialogService = dialogService;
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
                if (!string.IsNullOrWhiteSpace(_session.SettingsCategory))
                {
                    SelectedCategory = _session.SettingsCategory;
                    _session.SettingsCategory = null;
                }
                await LoadForActiveCategoryAsync();
            }
        };
    }

    public async Task LoadForActiveCategoryAsync()
    {
        try
        {
            var settings = await _desktopSettings.LoadAsync();
            MinimizeToTrayOnClose = settings.MinimizeToTrayOnClose;
            ShowTrayIcon = settings.ShowTrayIcon;
            OfflineMode = settings.OfflineMode;
            BackupRetentionCount = Math.Clamp(settings.BackupRetentionCount, 1, 100);
            WorkspaceRootPath = settings.WorkspaceRootPath ?? string.Empty;

            await EnsureCategoryLoadedAsync(SelectedCategory);
        }
        catch (Exception ex)
        {
            _notifications.Notify("Settings load failed", ex.Message, StatusTone.Danger);
        }
    }

    private Task EnsureCategoryLoadedAsync(string category) => category switch
    {
        "Developer Tools" => LaunchTools.Count == 0 ? EnsureLaunchToolsLoadedAsync() : Task.CompletedTask,
        "Data & Backup" => Backups.Count == 0 ? EnsureBackupsLoadedAsync() : Task.CompletedTask,
        "Support & Diagnostics" => Diagnostics is null ? EnsureDiagnosticsLoadedAsync() : Task.CompletedTask,
        _ => Task.CompletedTask
    };

    private Task EnsureLaunchToolsLoadedAsync()
    {
        if (_launchToolsLoadTask is not null) return _launchToolsLoadTask;
        var task = LoadLaunchToolsCoreAsync();
        _launchToolsLoadTask = task;
        return task;
    }

    private async Task LoadLaunchToolsCoreAsync()
    {
        try
        {
            var tools = await _toolDetector.DetectToolsAsync();
            LaunchTools.Clear();
            foreach (var t in tools)
            {
                LaunchTools.Add(t);
            }
        }
        finally
        {
            _launchToolsLoadTask = null;
        }
    }

    private Task EnsureBackupsLoadedAsync()
    {
        if (_backupsLoadTask is not null) return _backupsLoadTask;
        var task = LoadBackupsCoreAsync();
        _backupsLoadTask = task;
        return task;
    }

    private async Task LoadBackupsCoreAsync()
    {
        try
        {
            await RefreshBackupsAsync();
        }
        finally
        {
            _backupsLoadTask = null;
        }
    }

    private Task EnsureDiagnosticsLoadedAsync()
    {
        if (_diagnosticsLoadTask is not null) return _diagnosticsLoadTask;
        var task = RefreshDiagnosticsCoreAsync();
        _diagnosticsLoadTask = task;
        return task;
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        try
        {
            var settings = await _desktopSettings.LoadAsync();
            MinimizeToTrayOnClose = settings.MinimizeToTrayOnClose;
            ShowTrayIcon = settings.ShowTrayIcon;
            OfflineMode = settings.OfflineMode;
            BackupRetentionCount = Math.Clamp(settings.BackupRetentionCount, 1, 100);
            WorkspaceRootPath = settings.WorkspaceRootPath ?? string.Empty;

            switch (SelectedCategory)
            {
                case "Developer Tools":
                    await EnsureLaunchToolsLoadedAsync();
                    break;
                case "Data & Backup":
                    await EnsureBackupsLoadedAsync();
                    break;
                case "Support & Diagnostics":
                    await RefreshDiagnosticsAsync();
                    break;
            }
        }
        catch (Exception ex)
        {
            _notifications.Notify("Settings refresh failed", ex.Message, StatusTone.Danger);
        }
    }

    [RelayCommand]
    public Task RefreshDiagnosticsAsync() => EnsureDiagnosticsLoadedAsync();

    private async Task RefreshDiagnosticsCoreAsync()
    {
        IsLoadingDiagnostics = true;
        DiagnosticsErrorMessage = null;
        try
        {
            Diagnostics = await _diagnosticsService.GetDiagnosticsAsync();
            UpdateFilteredLogLines();
        }
        catch (Exception ex)
        {
            DiagnosticsErrorMessage = ex.Message;
            _notifications.Notify("Diagnostics failed", ex.Message, StatusTone.Danger);
        }
        finally
        {
            IsLoadingDiagnostics = false;
            _diagnosticsLoadTask = null;
        }
    }

    private void UpdateFilteredLogLines()
    {
        FilteredRecentLogLines.Clear();
        if (Diagnostics is null) return;

        foreach (var line in Diagnostics.RecentLogLines)
        {
            if (!string.IsNullOrWhiteSpace(LogSearchText) &&
                line.Contains(LogSearchText, StringComparison.OrdinalIgnoreCase) == false)
            {
                continue;
            }

            if (LogLevelFilter != "All")
            {
                var token = LogLevelFilter switch
                {
                    "Fatal" => "FTL",
                    "Error" => "ERR",
                    "Warning" => "WRN",
                    "Information" => "INF",
                    "Debug" => "DBG",
                    "Trace" => "TRC",
                    _ => null
                };
                if (token is not null && !line.Contains($"[{token}]", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
            }

            FilteredRecentLogLines.Add(line);
        }
    }

    [RelayCommand]
    private void OpenLogsFolder()
    {
        try
        {
            Directory.CreateDirectory(_paths.LogsDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = _paths.LogsDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _notifications.Notify("Could not open logs folder", ex.Message, StatusTone.Danger);
        }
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
        current.BackupRetentionCount = Math.Clamp(BackupRetentionCount, 1, 100);
        current.WorkspaceRootPath = string.IsNullOrWhiteSpace(WorkspaceRootPath) ? null : WorkspaceRootPath.Trim();
        current.Theme = _themeService.CurrentThemeName;
        await _desktopSettings.SaveAsync(current);
        _session.NotifyProjectsCatalogChanged();
        _notifications.Notify("Preferences saved", "Updated desktop behavior settings.", StatusTone.Success);
    }

    [RelayCommand]
    public async Task BrowseWorkspaceRootAsync()
    {
        var folder = await _folderPicker.PickFolderAsync(string.IsNullOrWhiteSpace(WorkspaceRootPath) ? null : WorkspaceRootPath);
        if (!string.IsNullOrWhiteSpace(folder))
        {
            WorkspaceRootPath = folder;
        }
    }

    [RelayCommand]
    public async Task ImportWorkspaceRootAsync()
    {
        if (IsImportingWorkspaceRoot) return;

        if (!PathGuard.TryNormalizeRootPath(WorkspaceRootPath, out var normalizedRoot, out var rootError) ||
            !Directory.Exists(normalizedRoot))
        {
            WorkspaceImportStatus = rootError ?? "Select an existing root folder first.";
            _notifications.Notify("Workspace import failed", WorkspaceImportStatus, StatusTone.Warning);
            return;
        }

        IsImportingWorkspaceRoot = true;
        WorkspaceImportStatus = string.Empty;

        try
        {
            var settings = await _desktopSettings.LoadAsync();
            settings.WorkspaceRootPath = normalizedRoot;
            await _desktopSettings.SaveAsync(settings);
            WorkspaceRootPath = normalizedRoot;

            var existingProjects = await _store.ListProjectsAsync();
            var existingRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var existingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in existingProjects)
            {
                existingNames.Add(p.Name);
                if (PathGuard.TryNormalizeRootPath(p.RootPath, out var normalizedExisting, out _))
                {
                    existingRoots.Add(normalizedExisting);
                }
            }

            var skipNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "node_modules", "bin", "obj", "packages", "$RECYCLE.BIN", "System Volume Information"
            };

            var imported = 0;
            var skipped = 0;
            var rootName = new DirectoryInfo(normalizedRoot).Name;

            foreach (var subDir in Directory.EnumerateDirectories(normalizedRoot))
            {
                var dirInfo = new DirectoryInfo(subDir);
                if (dirInfo.Name.StartsWith('.') ||
                    skipNames.Contains(dirInfo.Name) ||
                    (dirInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                if (!PathGuard.TryNormalizeRootPath(dirInfo.FullName, out var normalizedSub, out _))
                {
                    continue;
                }

                if (existingRoots.Contains(normalizedSub))
                {
                    skipped++;
                    continue;
                }

                ProjectRecord project;
                try
                {
                    var suggestion = await _discoveryService.DiscoverAsync(normalizedSub);
                    var candidateName = string.IsNullOrWhiteSpace(suggestion.SuggestedName) ? dirInfo.Name : suggestion.SuggestedName;
                    if (existingNames.Contains(candidateName))
                    {
                        candidateName = $"{candidateName} ({rootName})";
                    }

                    project = new ProjectRecord
                    {
                        Id = Guid.NewGuid().ToString("N"),
                        Name = candidateName,
                        Description = $"Imported from workspace root ({rootName})",
                        RootPath = normalizedSub,
                        Repositories = suggestion.Repositories.Select(r => new RepositoryRecord
                        {
                            Id = Guid.NewGuid().ToString("N"),
                            Name = r.Name,
                            Type = r.Type,
                            GitHubUrl = r.GitHubUrl,
                            DefaultBranch = r.DefaultBranch,
                            LocalPath = r.LocalPath,
                            Ide = string.IsNullOrWhiteSpace(r.SuggestedIde) ? settings.DefaultIde : r.SuggestedIde
                        }).ToList(),
                        Folders = suggestion.Folders.Select(f => new ProjectFolderRecord
                        {
                            Id = Guid.NewGuid().ToString("N"),
                            Name = f.Name,
                            LocalPath = f.LocalPath,
                            Kind = f.Kind
                        }).ToList(),
                        Environments =
                        [
                            new EnvironmentRecord { Id = Guid.NewGuid().ToString("N"), Name = "DEV", Order = 0 }
                        ]
                    };
                }
                catch
                {
                    var fallbackName = existingNames.Contains(dirInfo.Name) ? $"{dirInfo.Name} ({rootName})" : dirInfo.Name;
                    project = new ProjectRecord
                    {
                        Id = Guid.NewGuid().ToString("N"),
                        Name = fallbackName,
                        Description = $"Imported from workspace root ({rootName})",
                        RootPath = normalizedSub,
                        Environments =
                        [
                            new EnvironmentRecord { Id = Guid.NewGuid().ToString("N"), Name = "DEV", Order = 0 }
                        ]
                    };
                }

                await _store.CreateProjectAsync(project);
                existingRoots.Add(normalizedSub);
                existingNames.Add(project.Name);
                imported++;
            }

            _session.NotifyProjectsCatalogChanged();
            WorkspaceImportStatus = imported == 0 && skipped == 0
                ? "No project subfolders found in the selected root folder."
                : $"Imported {imported} project(s) from '{normalizedRoot}'{(skipped > 0 ? $" ({skipped} already existed)" : string.Empty)}.";
            _notifications.Notify("Workspace root imported", WorkspaceImportStatus, imported > 0 ? StatusTone.Success : StatusTone.Info);
        }
        catch (Exception ex)
        {
            WorkspaceImportStatus = ex.Message;
            _notifications.Notify("Workspace import error", ex.Message, StatusTone.Danger);
        }
        finally
        {
            IsImportingWorkspaceRoot = false;
        }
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
            "Import DevMaster Config JSON",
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

            var retention = Math.Clamp(BackupRetentionCount, 1, 100);
            var report = await _transferService.ApplyImportAsync(raw, merge: true, retentionCount: retention);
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
        try
        {
            var md = await _diagnosticsService.FormatDiagnosticsMarkdownAsync();
            if (_clipboard.TrySetText(md))
            {
                _notifications.Notify("Diagnostics copied", "Diagnostic summary copied to clipboard as Markdown.", StatusTone.Success);
            }
            else
            {
                _notifications.Notify("Copy failed", "Could not access the Windows clipboard.", StatusTone.Warning);
            }
        }
        catch (Exception ex)
        {
            DiagnosticsErrorMessage = ex.Message;
            _notifications.Notify("Copy diagnostics failed", ex.Message, StatusTone.Danger);
        }
    }

    [RelayCommand]
    public async Task ExportDiagnosticsMarkdownAsync()
    {
        var targetPath = await _filePicker.PickSaveFileAsync(
            "Export DevMaster Diagnostics",
            "Markdown Files (*.md)|*.md|Text Files (*.txt)|*.txt",
            $"devmaster-diagnostics-{DateTimeOffset.Now:yyyyMMdd-HHmmss}.md",
            _paths.ExportsDirectory);
        if (string.IsNullOrWhiteSpace(targetPath)) return;

        try
        {
            var md = await _diagnosticsService.FormatDiagnosticsMarkdownAsync();
            await File.WriteAllTextAsync(targetPath, md);
            _notifications.Notify("Diagnostics exported", $"Saved diagnostics report to '{targetPath}'.", StatusTone.Success);
        }
        catch (Exception ex)
        {
            _notifications.Notify("Export diagnostics failed", ex.Message, StatusTone.Danger);
        }
    }

    [RelayCommand]
    public async Task RefreshBackupsAsync()
    {
        var items = await _store.ListBackupsAsync();
        Backups.Clear();
        foreach (var item in items)
        {
            Backups.Add(item);
        }
    }

    [RelayCommand]
    public async Task CreateBackupAsync()
    {
        try
        {
            var retention = Math.Clamp(BackupRetentionCount, 1, 100);
            var settings = await _desktopSettings.LoadAsync();
            settings.BackupRetentionCount = retention;
            await _desktopSettings.SaveAsync(settings);

            var path = await _store.CreateBackupAsync("manual", retention);
            await RefreshBackupsAsync();

            BackupStatusMessage = string.IsNullOrWhiteSpace(path)
                ? "Backup skipped (no file-backed database)."
                : $"Created backup '{Path.GetFileName(path)}'.";
            _notifications.Notify("Backup created", BackupStatusMessage, StatusTone.Success);
        }
        catch (Exception ex)
        {
            BackupStatusMessage = ex.Message;
            _notifications.Notify("Backup failed", ex.Message, StatusTone.Danger);
        }
    }

    [RelayCommand]
    public async Task RestoreBackupFromFileAsync()
    {
        var path = await _filePicker.PickOpenFileAsync(
            "Select DevMaster Backup Database",
            "SQLite Backups (*.db)|*.db|All Files (*.*)|*.*",
            _paths.BackupsDirectory);
        if (string.IsNullOrWhiteSpace(path)) return;

        await RestoreBackupCoreAsync(path);
    }

    [RelayCommand]
    public async Task RestoreBackupAsync(DatabaseBackupInfo? backup)
    {
        if (backup is null) return;
        await RestoreBackupCoreAsync(backup.FullPath);
    }

    private async Task RestoreBackupCoreAsync(string backupFilePath)
    {
        try
        {
            var verification = await _store.VerifyBackupAsync(backupFilePath);
            if (!verification.IsValid)
            {
                BackupStatusMessage = $"Backup rejected: {verification.Error ?? verification.Summary}";
                _notifications.Notify("Invalid backup", BackupStatusMessage, StatusTone.Danger);
                return;
            }

            var confirmed = await _dialogService.ConfirmAsync(
                "Restore Database Backup",
                $"Verified backup '{Path.GetFileName(backupFilePath)}' ({verification.Summary}).\n\nAn automatic backup of the current database will be taken before restoring. Continue?",
                "Restore Backup",
                isDangerous: true);
            if (!confirmed) return;

            var retention = Math.Clamp(BackupRetentionCount, 1, 100);
            await _store.RestoreFromBackupAsync(backupFilePath, retention);
            _session.NotifyProjectsCatalogChanged();
            BackupStatusMessage = $"Restored database from '{Path.GetFileName(backupFilePath)}'.";
            _notifications.Notify("Restore complete", BackupStatusMessage, StatusTone.Success);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            BackupStatusMessage = ex.Message;
            _notifications.Notify("Restore failed", ex.Message, StatusTone.Danger);
        }
    }

    [RelayCommand]
    public async Task ResetAppDataAsync()
    {
        var confirmed = await _dialogService.ConfirmAsync(
            "Reset DevMaster Data",
            "This will permanently clear all projects, scan history, install history, custom profiles, tool/path overrides, command approvals, cached metadata, logs, exports, and reset preferences to defaults.\n\nAn automatic pre-reset database backup will be preserved, and files inside your local project folders will NOT be deleted.\n\nContinue?",
            "Reset Everything",
            isDangerous: true);

        if (!confirmed) return;

        await ExecuteResetAppDataCoreAsync();
    }

    public async Task ExecuteResetAppDataCoreAsync()
    {
        try
        {
            var retention = Math.Clamp(BackupRetentionCount, 1, 100);
            await _store.ResetAllDataAsync(retention);

            var defaults = new DesktopSettings();
            await _desktopSettings.SaveAsync(defaults);
            _themeService.ApplyTheme(defaults.Theme);
            WorkspaceRootPath = string.Empty;
            WorkspaceImportStatus = string.Empty;

            ClearDirectoryContents(_paths.LogsDirectory);
            ClearDirectoryContents(_paths.CacheDirectory);
            ClearDirectoryContents(_paths.ExportsDirectory);

            _session.SelectedProjectId = null;
            _session.SelectedRepositoryId = null;
            _session.SelectedEnvironmentId = null;
            _session.EditingProjectId = null;
            _session.DoctorTargetProjectId = null;
            _session.DoctorTargetProjectPath = null;
            _session.NotifyProjectsCatalogChanged();

            _notifications.ClearHistory();

            ImportStatusMessage = "All application data, logs, cache, backups, and preferences have been reset.";
            await RefreshAsync();
            _notifications.Notify("App reset complete", ImportStatusMessage, StatusTone.Info);
        }
        catch (Exception ex)
        {
            ImportStatusMessage = ex.Message;
            _notifications.Notify("Reset failed", ex.Message, StatusTone.Danger);
        }
    }

    private static void ClearDirectoryContents(string directory)
    {
        if (!Directory.Exists(directory)) return;

        foreach (var file in Directory.EnumerateFiles(directory))
        {
            try
            {
                File.Delete(file);
            }
            catch
            {
                // Best-effort: an active Serilog log file may be held open by the current process.
            }
        }

        foreach (var subDir in Directory.EnumerateDirectories(directory))
        {
            try
            {
                Directory.Delete(subDir, recursive: true);
            }
            catch
            {
                // Best-effort cleanup
            }
        }
    }
}
