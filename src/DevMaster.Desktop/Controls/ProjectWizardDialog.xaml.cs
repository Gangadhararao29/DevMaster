using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;
using Wpf.Ui.Controls;

namespace DevMaster.Desktop.Controls;

public sealed class WizardRepoItem
{
    public bool Included { get; set; } = true;
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = "other";
    public string LocalPath { get; set; } = string.Empty;
    public string GitHubUrl { get; set; } = string.Empty;
    public string DefaultBranch { get; set; } = "main";
    public string Ide { get; set; } = "vsCode";
}

public partial class ProjectWizardDialog : FluentWindow
{
    private readonly IFolderPicker _folderPicker;
    private readonly IProjectDiscoveryService _discoveryService;
    private int _step = 1;
    private CancellationTokenSource? _scanCts;
    private DiscoverySuggestion? _lastDiscovery;

    public ObservableCollection<WizardRepoItem> Repos { get; } = [];
    public ProjectRecord? CreatedProject { get; private set; }

    public ProjectWizardDialog(IFolderPicker folderPicker, IProjectDiscoveryService discoveryService)
    {
        _folderPicker = folderPicker;
        _discoveryService = discoveryService;
        InitializeComponent();
        ReposItemsControl.ItemsSource = Repos;
        UpdateStepUi();
    }

    private async void OnBrowseRootClick(object sender, RoutedEventArgs e)
    {
        var picked = await _folderPicker.PickFolderAsync(RootPathBox.Text);
        if (!string.IsNullOrWhiteSpace(picked))
        {
            RootPathBox.Text = picked;
            if (string.IsNullOrWhiteSpace(ProjectNameBox.Text))
            {
                ProjectNameBox.Text = new DirectoryInfo(picked).Name;
            }
            await RunDiscoveryAsync();
        }
    }

    private async void OnScanRootClick(object sender, RoutedEventArgs e)
    {
        await RunDiscoveryAsync();
    }

    private void OnCancelScanClick(object sender, RoutedEventArgs e)
    {
        _scanCts?.Cancel();
    }

    private async Task RunDiscoveryAsync()
    {
        ClearError();
        var root = RootPathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(root))
        {
            ShowError("Please select or enter a root folder first.");
            return;
        }

        _scanCts?.Cancel();
        _scanCts = new CancellationTokenSource();
        var ct = _scanCts.Token;

        DiscoveryProgressRow.Visibility = Visibility.Visible;
        DiscoverBtn.IsEnabled = false;
        try
        {
            var suggestion = await _discoveryService.DiscoverAsync(root, ct);
            _lastDiscovery = suggestion;

            if (string.IsNullOrWhiteSpace(ProjectNameBox.Text))
            {
                ProjectNameBox.Text = suggestion.SuggestedName;
            }

            DiscoverySummaryText.Text =
                $"Found {suggestion.Repositories.Count} Git repository/repositories, {suggestion.Folders.Count} folder(s), and {suggestion.RunnableProjects.Count(r => r.CanRun)} runnable target(s).";

            if (suggestion.Warnings.Count > 0)
            {
                DiscoveryWarningsList.ItemsSource = suggestion.Warnings;
                DiscoveryWarningsList.Visibility = Visibility.Visible;
            }
            else
            {
                DiscoveryWarningsList.Visibility = Visibility.Collapsed;
            }

            RunnablePreviewList.ItemsSource = suggestion.RunnableProjects
                .Select(r => $"{r.Name} ({r.Kind}) {(r.CanRun ? "[Runnable]" : "[Library/Test]")}")
                .ToList();

            Repos.Clear();
            foreach (var r in suggestion.Repositories)
            {
                Repos.Add(new WizardRepoItem
                {
                    Included = true,
                    Id = r.Id,
                    Name = r.Name,
                    Type = r.Type,
                    LocalPath = r.LocalPath,
                    GitHubUrl = r.GitHubUrl,
                    DefaultBranch = r.DefaultBranch,
                    Ide = r.SuggestedIde
                });
            }
        }
        catch (OperationCanceledException)
        {
            DiscoverySummaryText.Text = "Scan cancelled.";
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            DiscoveryProgressRow.Visibility = Visibility.Collapsed;
            DiscoverBtn.IsEnabled = true;
        }
    }

    private void OnAddManualRepoClick(object sender, RoutedEventArgs e)
    {
        var root = RootPathBox.Text.Trim();
        Repos.Add(new WizardRepoItem
        {
            Included = true,
            Id = $"repo-{Guid.NewGuid():N}"[..12],
            Name = $"repo-{Repos.Count + 1}",
            Type = "other",
            LocalPath = root,
            DefaultBranch = "main",
            Ide = "vsCode"
        });
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        ClearError();
        if (_step > 1)
        {
            _step--;
            UpdateStepUi();
        }
    }

    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        ClearError();

        if (_step == 1 && string.IsNullOrWhiteSpace(ProjectNameBox.Text))
        {
            ShowError("Project name is required.");
            return;
        }

        if (_step == 2)
        {
            if (!PathGuard.TryNormalizeRootPath(RootPathBox.Text, out _, out var err))
            {
                ShowError(err ?? "Root folder path is invalid.");
                return;
            }
        }

        if (_step < 5)
        {
            _step++;
            if (_step == 5)
            {
                BuildReviewSummary();
            }
            UpdateStepUi();
            return;
        }

        var candidate = BuildProjectRecord();
        var errors = ProjectValidator.NormalizeAndValidateProject(candidate);
        if (errors.Count > 0)
        {
            ShowError(string.Join(Environment.NewLine, errors));
            return;
        }

        CreatedProject = candidate;
        DialogResult = true;
        Close();
    }

    private void BuildReviewSummary()
    {
        var includedRepos = Repos.Where(r => r.Included).ToList();
        var envCount = new[]
        {
            IncludeDevCheck.IsChecked == true,
            IncludeQaCheck.IsChecked == true,
            IncludeUatCheck.IsChecked == true,
            IncludeProdCheck.IsChecked == true
        }.Count(b => b);

        var sb = new StringBuilder();
        sb.AppendLine($"Project Name: {ProjectNameBox.Text.Trim()}");
        sb.AppendLine($"Root Path: {RootPathBox.Text.Trim()}");
        sb.AppendLine($"Repositories Selected: {includedRepos.Count}");
        foreach (var r in includedRepos)
        {
            sb.AppendLine($"  • {r.Name} ({r.Type}, {r.Ide}) — {r.LocalPath}");
        }
        sb.AppendLine($"Discovered Folders: {_lastDiscovery?.Folders.Count ?? 0}");
        sb.AppendLine($"Environments to Create: {envCount}");

        ReviewSummaryText.Text = sb.ToString();
    }

    private ProjectRecord BuildProjectRecord()
    {
        var id = $"proj-{Guid.NewGuid():N}"[..16];
        var tags = (ProjectTagsBox.Text ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var repos = Repos.Where(r => r.Included).Select(r => new RepositoryRecord
        {
            Id = string.IsNullOrWhiteSpace(r.Id) ? $"repo-{Guid.NewGuid():N}"[..12] : r.Id,
            Name = r.Name.Trim(),
            Type = r.Type,
            LocalPath = r.LocalPath.Trim(),
            GitHubUrl = r.GitHubUrl.Trim(),
            DefaultBranch = string.IsNullOrWhiteSpace(r.DefaultBranch) ? "main" : r.DefaultBranch.Trim(),
            Ide = r.Ide
        }).ToList();

        var folders = _lastDiscovery?.Folders.Select(f => new ProjectFolderRecord
        {
            Id = f.Id,
            Name = f.Name,
            LocalPath = f.LocalPath,
            Kind = f.Kind
        }).ToList() ?? [];

        var envs = new List<EnvironmentRecord>();
        var order = 0;
        if (IncludeDevCheck.IsChecked == true)
        {
            var devEnv = new EnvironmentRecord
            {
                Id = $"{id}-dev",
                Name = "DEV",
                Order = order++,
                IsProduction = false
            };
            if (!string.IsNullOrWhiteSpace(DevUrlBox.Text))
            {
                devEnv.Resources.Add(new ResourceRecord
                {
                    Id = $"{id}-dev-url",
                    Kind = "url",
                    Label = "Local App URL",
                    Fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["url"] = DevUrlBox.Text.Trim()
                    }
                });
            }
            envs.Add(devEnv);
        }
        if (IncludeQaCheck.IsChecked == true)
        {
            envs.Add(new EnvironmentRecord { Id = $"{id}-qa", Name = "QA", Order = order++, IsProduction = false });
        }
        if (IncludeUatCheck.IsChecked == true)
        {
            envs.Add(new EnvironmentRecord { Id = $"{id}-uat", Name = "UAT", Order = order++, IsProduction = false });
        }
        if (IncludeProdCheck.IsChecked == true)
        {
            envs.Add(new EnvironmentRecord { Id = $"{id}-prod", Name = "PROD", Order = order++, IsProduction = true });
        }

        return new ProjectRecord
        {
            Id = id,
            Name = ProjectNameBox.Text.Trim(),
            Description = ProjectDescriptionBox.Text.Trim(),
            Tags = tags,
            Notes = ProjectNotesBox.Text.Trim(),
            RootPath = RootPathBox.Text.Trim(),
            Repositories = repos,
            Folders = folders,
            Environments = envs
        };
    }

    private void UpdateStepUi()
    {
        Step1Panel.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
        Step2Panel.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;
        Step3Panel.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;
        Step4Panel.Visibility = _step == 4 ? Visibility.Visible : Visibility.Collapsed;
        Step5Panel.Visibility = _step == 5 ? Visibility.Visible : Visibility.Collapsed;

        (StepTitleText.Text, StepSubtitleText.Text) = _step switch
        {
            1 => ("Step 1 of 5 — Project Details", "Name and describe your workspace before scanning its root folder."),
            2 => ("Step 2 of 5 — Root Folder & Discovery", "Choose your local root folder and scan repositories, folders, and runnable targets."),
            3 => ("Step 3 of 5 — Repositories", "Review discovered Git repositories, adjust types, and assign preferred IDEs."),
            4 => ("Step 4 of 5 — Environments", "Choose starter DEV, QA, UAT, and PROD environments."),
            _ => ("Step 5 of 5 — Review & Create", "Verify project details before saving to the DevMaster SQLite store.")
        };

        var pills = new[] { Pill1, Pill2, Pill3, Pill4, Pill5 };
        for (var i = 0; i < pills.Length; i++)
        {
            var active = (i + 1) == _step;
            pills[i].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            pills[i].Opacity = active ? 1.0 : 0.6;
        }

        BackBtn.IsEnabled = _step > 1;
        NextBtn.Content = _step == 5 ? "Create Project" : "Next";
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void ClearError()
    {
        ErrorText.Text = string.Empty;
        ErrorText.Visibility = Visibility.Collapsed;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        _scanCts?.Cancel();
        DialogResult = false;
        Close();
    }
}
