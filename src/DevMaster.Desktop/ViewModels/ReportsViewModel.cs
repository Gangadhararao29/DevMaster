using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevMaster.Core.Common;
using DevMaster.Core.Enums;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Desktop.Services;
using DevMaster.Infrastructure.FileSystem;

namespace DevMaster.Desktop.ViewModels;

public sealed partial class ReportsViewModel : ObservableObject
{
    private readonly IToolScanner _scanner;
    private readonly IOfflineModeProvider _offlineModeProvider;
    private readonly IProjectAnalyzer _projectAnalyzer;
    private readonly IProjectDependencyAnalyzer _depAnalyzer;
    private readonly IDevelopmentProfileService _profileService;
    private readonly IDevMasterStore _store;
    private readonly IManifestExporter _exporter;
    private readonly IFilePicker _filePicker;
    private readonly IClipboardService _clipboard;
    private readonly INavigationService _navigation;
    private readonly INotificationService _notifications;
    private readonly AppPaths _paths;

    [ObservableProperty] private string _selectedFormat = "Markdown";
    [ObservableProperty] private ProjectRecord? _selectedProject;
    [ObservableProperty] private DevelopmentProfile? _selectedProfile;
    [ObservableProperty] private bool _includeProject;
    [ObservableProperty] private bool _includeDependencies;
    [ObservableProperty] private bool _includeProfile;
    [ObservableProperty] private bool _isGenerating;
    [ObservableProperty] private string _previewContent = string.Empty;
    [ObservableProperty] private string _previewStatus = "No report generated";

    public IReadOnlyList<string> FormatOptions { get; } = ["Markdown", "JSON", "WinGet DSC YAML", "Team Manifest JSON"];
    public ObservableCollection<ProjectRecord> Projects { get; } = [];
    public ObservableCollection<DevelopmentProfile> Profiles { get; } = [];

    public ReportsViewModel(
        IToolScanner scanner,
        IOfflineModeProvider offlineModeProvider,
        IProjectAnalyzer projectAnalyzer,
        IProjectDependencyAnalyzer depAnalyzer,
        IDevelopmentProfileService profileService,
        IDevMasterStore store,
        IManifestExporter exporter,
        IFilePicker filePicker,
        IClipboardService clipboard,
        INavigationService navigation,
        INotificationService notifications,
        AppPaths paths)
    {
        _scanner = scanner;
        _offlineModeProvider = offlineModeProvider;
        _projectAnalyzer = projectAnalyzer;
        _depAnalyzer = depAnalyzer;
        _profileService = profileService;
        _store = store;
        _exporter = exporter;
        _filePicker = filePicker;
        _clipboard = clipboard;
        _navigation = navigation;
        _notifications = notifications;
        _paths = paths;

        _navigation.Navigated += async (_, key) =>
        {
            if (key == NavigationPageKey.Reports)
            {
                await InitializeAsync();
            }
        };
    }

    [RelayCommand]
    public async Task InitializeAsync()
    {
        var projs = await _store.ListProjectsAsync();
        Projects.Clear();
        foreach (var p in projs) Projects.Add(p);
        SelectedProject ??= Projects.FirstOrDefault();

        var profs = await _profileService.ListAllProfilesAsync();
        Profiles.Clear();
        foreach (var p in profs) Profiles.Add(p);
        SelectedProfile ??= Profiles.FirstOrDefault();
    }

    [RelayCommand]
    public async Task GeneratePreviewAsync()
    {
        IsGenerating = true;
        PreviewContent = string.Empty;
        PreviewStatus = "Generating report...";
        try
        {
            var offline = await _offlineModeProvider.IsOfflineAsync();
            var scan = await _scanner.ScanAllAsync(offline: offline);
            ProjectAnalysisReport? projectReport = null;
            DependencyAnalysisReport? depReport = null;

            if (SelectedProject is not null && Directory.Exists(SelectedProject.RootPath))
            {
                if (IncludeProject)
                {
                    projectReport = await _projectAnalyzer.AnalyzeAsync(SelectedProject.RootPath, scan.Tools);
                }
                if (IncludeDependencies)
                {
                    depReport = await _depAnalyzer.AnalyzeAsync(SelectedProject.RootPath, offline);
                }
            }

            var profile = IncludeProfile ? SelectedProfile : null;
            var format = SelectedFormat switch
            {
                "JSON" => ExportFormat.Json,
                "WinGet DSC YAML" => ExportFormat.WingetDsc,
                "Team Manifest JSON" => ExportFormat.TeamManifest,
                _ => ExportFormat.Markdown
            };

            PreviewContent = _exporter.Export(format, scan.Tools, scan.Health, projectReport, depReport, profile);
            var lineCount = PreviewContent.Split('\n').Length;
            PreviewStatus = $"Ready - {lineCount} lines - {SelectedFormat}";
        }
        catch (Exception ex)
        {
            PreviewStatus = "Report generation failed";
            _notifications.Notify("Report generation failed", ex.Message, StatusTone.Danger);
        }
        finally
        {
            IsGenerating = false;
        }
    }

    [RelayCommand]
    public void CopyPreview()
    {
        if (string.IsNullOrWhiteSpace(PreviewContent)) return;
        _clipboard.TrySetText(PreviewContent);
        _notifications.Notify("Report copied", "Generated report copied to clipboard.", StatusTone.Success);
    }

    [RelayCommand]
    public async Task SaveReportAsync()
    {
        if (string.IsNullOrWhiteSpace(PreviewContent))
        {
            await GeneratePreviewAsync();
        }
        if (string.IsNullOrWhiteSpace(PreviewContent)) return;

        var (ext, defaultName) = SelectedFormat switch
        {
            "JSON" => ("JSON Files (*.json)|*.json", "devmaster-diagnostic-report.json"),
            "WinGet DSC YAML" => ("YAML Files (*.yaml;*.yml)|*.yaml;*.yml", "configuration.dsc.yaml"),
            "Team Manifest JSON" => ("JSON Files (*.json)|*.json", "devmaster-team-manifest.json"),
            _ => ("Markdown Files (*.md)|*.md", "devmaster-diagnostic-report.md")
        };

        var target = await _filePicker.PickSaveFileAsync("Save Report", ext, defaultName, _paths.ExportsDirectory);
        if (string.IsNullOrWhiteSpace(target)) return;

        await AtomicFileWriter.WriteAllTextAtomicAsync(target, PreviewContent);
        _notifications.Notify("Report saved", $"Saved report to '{target}'.", StatusTone.Success);
    }
}
