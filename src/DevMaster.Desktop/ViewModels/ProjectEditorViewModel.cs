using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevMaster.Core.Enums;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;
using DevMaster.Desktop.Services;

namespace DevMaster.Desktop.ViewModels;

public sealed partial class EditableCommand : ObservableObject
{
    public string Id { get; set; } = $"cmd-{Guid.NewGuid():N}"[..12];

    [ObservableProperty] private string _label = string.Empty;
    [ObservableProperty] private string _executable = string.Empty;
    [ObservableProperty] private string _argumentsText = string.Empty;
    [ObservableProperty] private string _workingDirectory = string.Empty;

    public static EditableCommand FromRecord(CommandRecord rec) => new()
    {
        Id = string.IsNullOrWhiteSpace(rec.Id) ? $"cmd-{Guid.NewGuid():N}"[..12] : rec.Id,
        Label = rec.Label,
        Executable = rec.Executable,
        ArgumentsText = string.Join(' ', rec.Arguments),
        WorkingDirectory = rec.WorkingDirectory
    };

    public CommandRecord ToRecord() => new()
    {
        Id = Id,
        Label = Label.Trim(),
        Executable = Executable.Trim(),
        Arguments = ArgumentsText.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList(),
        WorkingDirectory = WorkingDirectory.Trim()
    };
}

public sealed partial class EditableRepository : ObservableObject
{
    public string Id { get; set; } = $"repo-{Guid.NewGuid():N}"[..12];

    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _type = "other";
    [ObservableProperty] private string _localPath = string.Empty;
    [ObservableProperty] private string _gitHubUrl = string.Empty;
    [ObservableProperty] private string _defaultBranch = "main";
    [ObservableProperty] private string _ide = "vsCode";

    public ObservableCollection<EditableCommand> Commands { get; } = [];

    public static EditableRepository FromRecord(RepositoryRecord rec)
    {
        var item = new EditableRepository
        {
            Id = string.IsNullOrWhiteSpace(rec.Id) ? $"repo-{Guid.NewGuid():N}"[..12] : rec.Id,
            Name = rec.Name,
            Type = string.IsNullOrWhiteSpace(rec.Type) ? "other" : rec.Type,
            LocalPath = rec.LocalPath,
            GitHubUrl = rec.GitHubUrl,
            DefaultBranch = string.IsNullOrWhiteSpace(rec.DefaultBranch) ? "main" : rec.DefaultBranch,
            Ide = string.IsNullOrWhiteSpace(rec.Ide) ? "vsCode" : rec.Ide
        };
        foreach (var c in rec.Commands) item.Commands.Add(EditableCommand.FromRecord(c));
        return item;
    }

    public RepositoryRecord ToRecord() => new()
    {
        Id = Id,
        Name = Name.Trim(),
        Type = Type,
        LocalPath = LocalPath.Trim(),
        GitHubUrl = GitHubUrl.Trim(),
        DefaultBranch = DefaultBranch.Trim(),
        Ide = Ide,
        Commands = Commands.Select(c => c.ToRecord()).ToList()
    };
}

public sealed partial class EditableFolder : ObservableObject
{
    public string Id { get; set; } = $"fld-{Guid.NewGuid():N}"[..12];

    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _kind = "folder";
    [ObservableProperty] private string _localPath = string.Empty;
    [ObservableProperty] private string _notes = string.Empty;

    public static EditableFolder FromRecord(ProjectFolderRecord rec) => new()
    {
        Id = string.IsNullOrWhiteSpace(rec.Id) ? $"fld-{Guid.NewGuid():N}"[..12] : rec.Id,
        Name = rec.Name,
        Kind = string.IsNullOrWhiteSpace(rec.Kind) ? "folder" : rec.Kind,
        LocalPath = rec.LocalPath,
        Notes = rec.Notes
    };

    public ProjectFolderRecord ToRecord() => new()
    {
        Id = Id,
        Name = Name.Trim(),
        Kind = Kind,
        LocalPath = LocalPath.Trim(),
        Notes = Notes.Trim()
    };
}

public sealed partial class EditableResource : ObservableObject
{
    public string Id { get; set; } = $"res-{Guid.NewGuid():N}"[..12];

    [ObservableProperty] private string _kind = "url";
    [ObservableProperty] private string _label = string.Empty;
    [ObservableProperty] private string _url = string.Empty;
    [ObservableProperty] private string _portalUrl = string.Empty;
    [ObservableProperty] private string _server = string.Empty;
    [ObservableProperty] private string _database = string.Empty;
    [ObservableProperty] private string _host = string.Empty;
    [ObservableProperty] private string _pathValue = string.Empty;
    [ObservableProperty] private string _notes = string.Empty;

    public static EditableResource FromRecord(ResourceRecord rec)
    {
        var item = new EditableResource
        {
            Id = string.IsNullOrWhiteSpace(rec.Id) ? $"res-{Guid.NewGuid():N}"[..12] : rec.Id,
            Kind = string.IsNullOrWhiteSpace(rec.Kind) ? "url" : rec.Kind,
            Label = rec.Label,
            Notes = rec.Notes
        };
        rec.Fields.TryGetValue("url", out var url); item.Url = url ?? string.Empty;
        rec.Fields.TryGetValue("portalUrl", out var portal); item.PortalUrl = portal ?? string.Empty;
        rec.Fields.TryGetValue("server", out var server); item.Server = server ?? string.Empty;
        rec.Fields.TryGetValue("database", out var db); item.Database = db ?? string.Empty;
        rec.Fields.TryGetValue("host", out var host); item.Host = host ?? string.Empty;
        if (!rec.Fields.TryGetValue("path", out var p)) rec.Fields.TryGetValue("physicalPath", out p);
        item.PathValue = p ?? string.Empty;
        return item;
    }

    public ResourceRecord ToRecord()
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(Url)) fields["url"] = Url.Trim();
        if (!string.IsNullOrWhiteSpace(PortalUrl)) fields["portalUrl"] = PortalUrl.Trim();
        if (!string.IsNullOrWhiteSpace(Server)) fields["server"] = Server.Trim();
        if (!string.IsNullOrWhiteSpace(Database)) fields["database"] = Database.Trim();
        if (!string.IsNullOrWhiteSpace(Host)) fields["host"] = Host.Trim();
        if (!string.IsNullOrWhiteSpace(PathValue))
        {
            fields[Kind.Equals("server", StringComparison.OrdinalIgnoreCase) ? "physicalPath" : "path"] = PathValue.Trim();
        }

        return new ResourceRecord
        {
            Id = Id,
            Kind = Kind,
            Label = Label.Trim(),
            Fields = fields,
            Notes = Notes.Trim()
        };
    }
}

public sealed partial class EditableEnvironment : ObservableObject
{
    public string Id { get; set; } = $"env-{Guid.NewGuid():N}"[..12];

    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private int _order;
    [ObservableProperty] private bool _isProduction;

    public ObservableCollection<EditableResource> Resources { get; } = [];

    public static EditableEnvironment FromRecord(EnvironmentRecord rec)
    {
        var item = new EditableEnvironment
        {
            Id = string.IsNullOrWhiteSpace(rec.Id) ? $"env-{Guid.NewGuid():N}"[..12] : rec.Id,
            Name = rec.Name,
            Order = rec.Order,
            IsProduction = rec.IsProduction
        };
        foreach (var r in rec.Resources) item.Resources.Add(EditableResource.FromRecord(r));
        return item;
    }

    public EnvironmentRecord ToRecord() => new()
    {
        Id = Id,
        Name = Name.Trim(),
        Order = Order,
        IsProduction = IsProduction,
        Resources = Resources.Select(r => r.ToRecord()).ToList()
    };
}

public sealed partial class ProjectEditorViewModel : ObservableObject
{
    private readonly IDevMasterStore _store;
    private readonly IFolderPicker _folderPicker;
    private readonly INavigationService _navigation;
    private readonly INotificationService _notifications;
    private readonly WorkspaceSessionState _session;

    private string? _editingId;
    private int _loadedRevision = 1;
    private DateTimeOffset? _lastOpenedAt;

    [ObservableProperty] private bool _isNewProject = true;
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _description = string.Empty;
    [ObservableProperty] private string _rootPath = string.Empty;
    [ObservableProperty] private string _tagsText = string.Empty;
    [ObservableProperty] private string _notes = string.Empty;
    [ObservableProperty] private bool _isFavourite;

    [ObservableProperty] private EditableRepository? _selectedRepository;
    [ObservableProperty] private EditableEnvironment? _selectedEnvironment;
    [ObservableProperty] private string? _validationError;
    [ObservableProperty] private bool _hasConcurrencyConflict;

    public ObservableCollection<EditableRepository> Repositories { get; } = [];
    public ObservableCollection<EditableFolder> Folders { get; } = [];
    public ObservableCollection<EditableEnvironment> Environments { get; } = [];

    public ProjectEditorViewModel(
        IDevMasterStore store,
        IFolderPicker folderPicker,
        INavigationService navigation,
        INotificationService notifications,
        WorkspaceSessionState session)
    {
        _store = store;
        _folderPicker = folderPicker;
        _navigation = navigation;
        _notifications = notifications;
        _session = session;

        _navigation.Navigated += async (_, key) =>
        {
            if (key == NavigationPageKey.ProjectEditor)
            {
                await LoadAsync();
            }
        };
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        ValidationError = null;
        HasConcurrencyConflict = false;
        _editingId = _session.EditingProjectId;

        Repositories.Clear();
        Folders.Clear();
        Environments.Clear();

        if (string.IsNullOrWhiteSpace(_editingId))
        {
            IsNewProject = true;
            _loadedRevision = 1;
            _lastOpenedAt = null;
            Name = string.Empty;
            Description = string.Empty;
            RootPath = string.Empty;
            TagsText = string.Empty;
            Notes = string.Empty;
            IsFavourite = false;
            SelectedRepository = null;
            SelectedEnvironment = null;
            return;
        }

        var existing = await _store.GetProjectAsync(_editingId);
        if (existing is null)
        {
            _session.EditingProjectId = null;
            await LoadAsync();
            return;
        }

        IsNewProject = false;
        _loadedRevision = existing.Revision;
        _lastOpenedAt = existing.LastOpenedAtUtc;
        Name = existing.Name;
        Description = existing.Description;
        RootPath = existing.RootPath;
        TagsText = string.Join(", ", existing.Tags);
        Notes = existing.Notes;
        IsFavourite = existing.IsFavourite;

        foreach (var r in existing.Repositories) Repositories.Add(EditableRepository.FromRecord(r));
        foreach (var f in existing.Folders) Folders.Add(EditableFolder.FromRecord(f));
        foreach (var e in existing.Environments.OrderBy(x => x.Order)) Environments.Add(EditableEnvironment.FromRecord(e));

        SelectedRepository = Repositories.FirstOrDefault();
        SelectedEnvironment = Environments.FirstOrDefault();
    }

    [RelayCommand]
    public async Task BrowseRootFolderAsync()
    {
        var picked = await _folderPicker.PickFolderAsync(RootPath);
        if (!string.IsNullOrWhiteSpace(picked))
        {
            RootPath = picked;
        }
    }

    [RelayCommand]
    public void AddRepository()
    {
        var repo = new EditableRepository
        {
            Name = $"repo-{Repositories.Count + 1}",
            LocalPath = RootPath
        };
        Repositories.Add(repo);
        SelectedRepository = repo;
    }

    [RelayCommand]
    public void RemoveRepository(EditableRepository? repo)
    {
        if (repo is null) return;
        Repositories.Remove(repo);
        if (SelectedRepository == repo) SelectedRepository = Repositories.FirstOrDefault();
    }

    [RelayCommand]
    public void AddCommandToSelectedRepo()
    {
        if (SelectedRepository is null) return;
        SelectedRepository.Commands.Add(new EditableCommand
        {
            Label = "Run Command",
            Executable = "dotnet",
            ArgumentsText = "--version",
            WorkingDirectory = SelectedRepository.LocalPath
        });
    }

    [RelayCommand]
    public void RemoveCommandFromSelectedRepo(EditableCommand? cmd)
    {
        if (SelectedRepository is null || cmd is null) return;
        SelectedRepository.Commands.Remove(cmd);
    }

    [RelayCommand]
    public void AddFolder()
    {
        Folders.Add(new EditableFolder
        {
            Name = $"folder-{Folders.Count + 1}",
            LocalPath = RootPath
        });
    }

    [RelayCommand]
    public void RemoveFolder(EditableFolder? folder)
    {
        if (folder is not null) Folders.Remove(folder);
    }

    [RelayCommand]
    public void AddEnvironment()
    {
        var env = new EditableEnvironment
        {
            Name = $"ENV-{Environments.Count + 1}",
            Order = Environments.Count
        };
        Environments.Add(env);
        SelectedEnvironment = env;
    }

    [RelayCommand]
    public void RemoveEnvironment(EditableEnvironment? env)
    {
        if (env is null) return;
        Environments.Remove(env);
        if (SelectedEnvironment == env) SelectedEnvironment = Environments.FirstOrDefault();
    }

    [RelayCommand]
    public void AddResourceToSelectedEnv()
    {
        if (SelectedEnvironment is null) return;
        SelectedEnvironment.Resources.Add(new EditableResource
        {
            Kind = "url",
            Label = "New Resource"
        });
    }

    [RelayCommand]
    public void RemoveResourceFromSelectedEnv(EditableResource? res)
    {
        if (SelectedEnvironment is null || res is null) return;
        SelectedEnvironment.Resources.Remove(res);
    }

    [RelayCommand]
    public async Task SaveAsync()
    {
        ValidationError = null;
        HasConcurrencyConflict = false;

        var project = BuildProjectRecord();
        var errors = ProjectValidator.NormalizeAndValidateProject(project);
        if (errors.Count > 0)
        {
            ValidationError = string.Join(Environment.NewLine, errors);
            return;
        }

        try
        {
            ProjectRecord saved;
            if (IsNewProject || string.IsNullOrWhiteSpace(_editingId))
            {
                saved = await _store.CreateProjectAsync(project);
            }
            else
            {
                saved = await _store.UpdateProjectAsync(project, _loadedRevision);
            }

            _editingId = saved.Id;
            _loadedRevision = saved.Revision;
            IsNewProject = false;
            _session.EditingProjectId = saved.Id;
            _session.SelectedProjectId = saved.Id;
            _session.NotifyProjectsCatalogChanged();

            _notifications.Notify("Project saved", $"Saved '{saved.Name}' (revision {saved.Revision}).", StatusTone.Success);
            _navigation.Navigate(NavigationPageKey.ProjectWorkspace);
        }
        catch (DomainConflictException ex)
        {
            HasConcurrencyConflict = true;
            ValidationError = ex.Message;
        }
        catch (Exception ex)
        {
            ValidationError = ex.Message;
        }
    }

    [RelayCommand]
    public async Task ReloadAfterConflictAsync() => await LoadAsync();

    [RelayCommand]
    public void Cancel() => _navigation.Navigate(
        string.IsNullOrWhiteSpace(_editingId) ? NavigationPageKey.Workspaces : NavigationPageKey.ProjectWorkspace);

    private ProjectRecord BuildProjectRecord()
    {
        var tags = (TagsText ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new ProjectRecord
        {
            Id = string.IsNullOrWhiteSpace(_editingId) ? $"proj-{Guid.NewGuid():N}"[..16] : _editingId!,
            Name = Name.Trim(),
            Description = Description.Trim(),
            RootPath = RootPath.Trim(),
            Tags = tags,
            Notes = Notes.Trim(),
            IsFavourite = IsFavourite,
            LastOpenedAtUtc = _lastOpenedAt,
            Revision = _loadedRevision,
            Repositories = Repositories.Select(r => r.ToRecord()).ToList(),
            Folders = Folders.Select(f => f.ToRecord()).ToList(),
            Environments = Environments.Select(e => e.ToRecord()).ToList()
        };
    }
}
