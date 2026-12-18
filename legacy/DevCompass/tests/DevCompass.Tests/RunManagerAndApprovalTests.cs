using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DevCompass.App.Features.Launch;
using DevCompass.App.Features.Runs;
using DevCompass.App.Features.Storage;
using DevCompass.App.Host;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DevCompass.Tests;

public sealed class RunManagerAndApprovalTests : IAsyncLifetime
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "DevCompassRunsTests", Guid.NewGuid().ToString("N"));
    private string _repoDir = null!;
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private string _token = null!;

    public async Task InitializeAsync()
    {
        _repoDir = Directory.CreateDirectory(Path.Combine(_tempDir, "repo")).FullName;

        _app = AppHostBuilder.BuildWebApplication(new DevCompassServerOptions
        {
            DataDirectory = Path.Combine(_tempDir, "data"),
            UseKestrelLoopbackZero = true,
            UseEmbeddedUi = false
        });

        await _app.StartAsync();
        var port = AppHostBuilder.GetRequiredBoundPort(_app);
        _token = _app.Services.GetRequiredService<SessionTokenProvider>().Token;
        _client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        _client.DefaultRequestHeaders.Add(RequestSecurityMiddleware.TokenHeaderName, _token);
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task StartRun_RequiresApprovalHash_StreamsOutput_AndKillsChildTreeOnStop()
    {
        var psExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        var cmdId = Guid.NewGuid().ToString("D");
        var repoId = Guid.NewGuid().ToString("D");
        var appId = Guid.NewGuid().ToString("D");

        // Spawn a grandchild powershell process, print its PID, and sleep so Stop must kill the entire Job Object tree.
        var script = "$c = Start-Process powershell.exe -ArgumentList '-NoProfile','-Command','Start-Sleep -Seconds 60' -PassThru -WindowStyle Hidden; Write-Output ('CHILD_PID:' + $c.Id); Start-Sleep -Seconds 60";

        var appRecord = new ApplicationRecord
        {
            Id = appId,
            Name = "JobTreeTestApp",
            RootPath = _tempDir,
            Repositories =
            [
                new RepositoryRecord
                {
                    Id = repoId,
                    Name = "Backend",
                    Type = "backend",
                    LocalPath = _repoDir,
                    Commands =
                    [
                        new CommandRecord
                        {
                            Id = cmdId,
                            Label = "Long Tree",
                            Executable = psExe,
                            Arguments = ["-NoProfile", "-Command", script],
                            WorkingDirectory = _repoDir
                        }
                    ]
                }
            ]
        };

        var createResp = await _client.PostAsJsonAsync("/api/applications", new { expectedRevision = 1, application = appRecord });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);

        // Unapproved run returns 409 requiring approval.
        var unapprovedResp = await _client.PostAsJsonAsync("/api/runs", new
        {
            applicationId = appId,
            repositoryId = repoId,
            commandId = cmdId,
            approve = false
        });
        Assert.Equal(HttpStatusCode.Conflict, unapprovedResp.StatusCode);
        using var unapprovedJson = JsonDocument.Parse(await unapprovedResp.Content.ReadAsStringAsync());
        Assert.True(unapprovedJson.RootElement.GetProperty("requiresApproval").GetBoolean());

        // Approved run starts and streams output via SSE with X-DevCompass-Token.
        var approvedResp = await _client.PostAsJsonAsync("/api/runs", new
        {
            applicationId = appId,
            repositoryId = repoId,
            commandId = cmdId,
            approve = true
        });
        Assert.Equal(HttpStatusCode.Created, approvedResp.StatusCode);
        var summary = await approvedResp.Content.ReadFromJsonAsync<RunSummary>();
        Assert.NotNull(summary);
        Assert.Equal("running", summary.Status);

        int? childPid = null;
        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
        {
            using var streamReq = new HttpRequestMessage(HttpMethod.Get, $"/api/runs/{summary.Id}/output");
            using var streamResp = await _client.SendAsync(streamReq, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            Assert.Equal(HttpStatusCode.OK, streamResp.StatusCode);

            using var reader = new StreamReader(await streamResp.Content.ReadAsStreamAsync(cts.Token));
            while (!cts.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(cts.Token);
                if (line is null) break;
                if (line.StartsWith("data:", StringComparison.Ordinal))
                {
                    var payload = line[5..].Trim();
                    if (payload.Contains("CHILD_PID:", StringComparison.Ordinal))
                    {
                        using var lineDoc = JsonDocument.Parse(payload);
                        var stream = lineDoc.RootElement.TryGetProperty("stream", out var streamEl) ? streamEl.GetString() : null;
                        var text = lineDoc.RootElement.TryGetProperty("text", out var textEl) ? textEl.GetString() ?? "" : "";
                        if (stream == "stdout" && text.StartsWith("CHILD_PID:", StringComparison.Ordinal) &&
                            int.TryParse(text["CHILD_PID:".Length..].Trim(), out var parsedPid))
                        {
                            childPid = parsedPid;
                            break;
                        }
                    }
                }
            }
        }

        Assert.NotNull(childPid);

        // Stop run and verify grandchild PID is terminated (no orphan processes!).
        var stopResp = await _client.DeleteAsync($"/api/runs/{summary.Id}");
        Assert.Equal(HttpStatusCode.OK, stopResp.StatusCode);
        var stoppedSummary = await stopResp.Content.ReadFromJsonAsync<RunSummary>();
        Assert.NotNull(stoppedSummary);
        Assert.Equal("stopped", stoppedSummary.Status);

        await Task.Delay(300);
        var childAlive = true;
        try
        {
            using var proc = Process.GetProcessById(childPid.Value);
            childAlive = !proc.HasExited;
        }
        catch (ArgumentException)
        {
            childAlive = false;
        }
        Assert.False(childAlive);
    }

    [Fact]
    public async Task StartRun_WithMissingDotNetOrNode_ExplainsWhatIsMissing()
    {
        var storage = _app.Services.GetRequiredService<StorageService>();
        await storage.SaveStateAsync(new UserState
        {
            ToolPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["dotnet"] = @"C:\nonexistent-tools\dotnet.exe",
                ["node"] = @"C:\nonexistent-tools\node.exe"
            }
        });

        await File.WriteAllTextAsync(Path.Combine(_repoDir, "package.json"), """{"name":"ui","scripts":{"dev":"vite"}}""");
        var repoId = Guid.NewGuid().ToString("D");
        var appId = Guid.NewGuid().ToString("D");
        var cmdId = Guid.NewGuid().ToString("D");

        var currentRev = (await storage.GetConfigAsync()).Config!.Revision;
        await storage.CreateApplicationAsync(currentRev, new ApplicationRecord
        {
            Id = appId,
            Name = "MissingToolsApp",
            RootPath = _tempDir,
            Repositories =
            [
                new RepositoryRecord
                {
                    Id = repoId,
                    Name = "Frontend",
                    Type = "frontend",
                    LocalPath = _repoDir,
                    Commands =
                    [
                        new CommandRecord
                        {
                            Id = cmdId,
                            Label = "Run DotNet",
                            Executable = "dotnet",
                            Arguments = ["run"]
                        }
                    ]
                }
            ]
        });

        var dotnetResp = await _client.PostAsJsonAsync("/api/runs", new
        {
            applicationId = appId,
            repositoryId = repoId,
            commandId = cmdId,
            approve = true
        });
        Assert.Equal(HttpStatusCode.BadRequest, dotnetResp.StatusCode);
        var dotnetBody = await dotnetResp.Content.ReadAsStringAsync();
        Assert.Contains(".NET SDK", dotnetBody, StringComparison.OrdinalIgnoreCase);

        var nodeResp = await _client.PostAsJsonAsync("/api/runs", new
        {
            applicationId = appId,
            repositoryId = repoId,
            projectPath = Path.Combine(_repoDir, "package.json"),
            scriptName = "dev",
            approve = true
        });
        Assert.Equal(HttpStatusCode.BadRequest, nodeResp.StatusCode);
        var nodeBody = await nodeResp.Content.ReadAsStringAsync();
        Assert.Contains("Node.js", nodeBody, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidateCmdArguments_RejectsShellMetacharacters()
    {
        Assert.Throws<RunPreconditionException>(() => RunCommandBuilder.ValidateCmdArguments(["run", "dev&calc"]));
        Assert.Throws<RunPreconditionException>(() => RunCommandBuilder.ValidateCmdArguments(["run", "dev|whoami"]));
        Assert.Throws<RunPreconditionException>(() => RunCommandBuilder.ValidateCmdArguments(["run", "dev>out.txt"]));
        RunCommandBuilder.ValidateCmdArguments(["run", "build:prod"]);
    }

    [Fact]
    public async Task RunManager_RetainsOnlyConfiguredCompletedRuns_NeverRemovesActive_AndDisposesHandles()
    {
        using var manager = new RunManager();
        Assert.InRange(RunManager.DefaultMaxRetainedCompletedRuns, 20, 30);

        var cmdExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
        var psExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");

        var activeCmd = new ResolvedRunCommand(
            "Active", "app-1", "App", "repo-1", "Repo",
            "key-active", "hash-active", psExe, ["-NoProfile", "-Command", "Start-Sleep -Seconds 60"], _repoDir, false);
        var activeRun = manager.StartRun(activeCmd);

        var completedRunIds = new List<string>();
        const int totalCompletedToStart = 28;
        for (var i = 0; i < totalCompletedToStart; i++)
        {
            var fastCmd = new ResolvedRunCommand(
                $"Fast-{i}", "app-1", "App", "repo-1", "Repo",
                $"key-{i}", $"hash-{i}", cmdExe, ["/c", $"echo run-{i}"], _repoDir, false);
            var started = manager.StartRun(fastCmd);
            completedRunIds.Add(started.Id);
        }

        // Wait for all 28 fast runs to exit and be pruned down to DefaultMaxRetainedCompletedRuns.
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            var runs = manager.ListRuns();
            var completed = runs.Where(r => r.Id != activeRun.Id && r.Status != "running").ToList();
            if (completed.Count == RunManager.DefaultMaxRetainedCompletedRuns &&
                runs.Count == RunManager.DefaultMaxRetainedCompletedRuns + 1 &&
                completed.All(r => manager.AreHandlesDisposed(r.Id)))
            {
                break;
            }
            await Task.Delay(50);
        }

        var finalRuns = manager.ListRuns();
        Assert.Contains(finalRuns, r => r.Id == activeRun.Id && r.Status == "running");
        Assert.False(manager.AreHandlesDisposed(activeRun.Id));

        var retainedCompleted = finalRuns.Where(r => r.Id != activeRun.Id).ToList();
        Assert.Equal(RunManager.DefaultMaxRetainedCompletedRuns, retainedCompleted.Count);

        // Exactly 3 oldest completed runs should have been evicted.
        var evictedCount = completedRunIds.Count(id => manager.GetRun(id) is null);
        Assert.Equal(totalCompletedToStart - RunManager.DefaultMaxRetainedCompletedRuns, evictedCount);

        // Retained completed runs should have their native process/job handles disposed.
        foreach (var retained in retainedCompleted)
        {
            Assert.True(manager.AreHandlesDisposed(retained.Id));
        }

        // Stopping the active run transitions it to stopped and disposes its handles.
        var stopped = await manager.StopRunAsync(activeRun.Id);
        Assert.NotNull(stopped);
        Assert.Equal("stopped", stopped.Status);
        Assert.True(manager.AreHandlesDisposed(activeRun.Id));
    }

    [Fact]
    public async Task RunManager_BoundedSubscriberChannel_HandlesSlowConsumerAndDeliversFinalStatus()
    {
        const int channelCapacity = 4;
        using var manager = new RunManager(maxRetainedCompletedRuns: 25, subscriberChannelCapacity: channelCapacity);
        var psExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");

        var cmd = new ResolvedRunCommand(
            "Burst", "app-1", "App", "repo-1", "Repo",
            "key-burst", "hash-burst",
            psExe, ["-NoProfile", "-Command", "Start-Sleep -Milliseconds 300; 1..40 | ForEach-Object { Write-Output \"LINE_$_\" }"],
            _repoDir, false);

        var run = manager.StartRun(cmd);
        var subscription = manager.SubscribeForTesting(run.Id);
        Assert.NotNull(subscription);

        // Intentionally do NOT drain subscription.Value.Reader until after the process exits (simulates slow SSE consumer).
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            var current = manager.GetRun(run.Id);
            if (current is not null && current.Status != "running")
            {
                break;
            }
            await Task.Delay(50);
        }

        var events = new List<RunManager.StreamEvent>();
        await foreach (var evt in subscription.Value.Reader.ReadAllAsync())
        {
            events.Add(evt);
        }
        subscription.Value.Unsubscribe();

        Assert.InRange(events.Count, 1, channelCapacity);
        Assert.NotNull(events[^1].Summary);
        Assert.Equal("stopped", events[^1].Summary!.Status);
        Assert.Equal(0, events[^1].Summary!.ExitCode);
    }

    [Fact]
    public async Task RunCommandBuilder_SupportsAspNetCoreConsoleAndWorker_AndBlocksLibrariesTestsAndLegacyFramework()
    {
        var storage = _app.Services.GetRequiredService<StorageService>();
        var cmdBuilder = new RunCommandBuilder(storage, new ToolDetector());

        var webProj = Path.Combine(_repoDir, "WebApi.csproj");
        var workerProj = Path.Combine(_repoDir, "WorkerService.csproj");
        var consoleProj = Path.Combine(_repoDir, "ConsoleTool.csproj");
        var libProj = Path.Combine(_repoDir, "ClassLib.csproj");
        var testProj = Path.Combine(_repoDir, "AppTests.csproj");
        var legacyMvcProj = Path.Combine(_repoDir, "LegacyMvc.csproj");
        var legacyConsoleProj = Path.Combine(_repoDir, "LegacyConsole.csproj");

        await File.WriteAllTextAsync(webProj, """<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");
        await File.WriteAllTextAsync(workerProj, """<Project Sdk="Microsoft.NET.Sdk.Worker"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");
        await File.WriteAllTextAsync(consoleProj, """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");
        await File.WriteAllTextAsync(libProj, """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");
        await File.WriteAllTextAsync(testProj, """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.0.0" /></ItemGroup></Project>""");
        await File.WriteAllTextAsync(legacyMvcProj, """<Project ToolsVersion="15.0"><ItemGroup><Reference Include="System.Web.Mvc" /></ItemGroup></Project>""");
        await File.WriteAllTextAsync(legacyConsoleProj, """<Project ToolsVersion="15.0"><PropertyGroup><OutputType>Exe</OutputType><TargetFrameworkVersion>v4.8</TargetFrameworkVersion></PropertyGroup></Project>""");

        var appId = Guid.NewGuid().ToString("D");
        var repoId = Guid.NewGuid().ToString("D");
        var rev = (await storage.GetConfigAsync()).Config!.Revision;
        await storage.CreateApplicationAsync(rev, new ApplicationRecord
        {
            Id = appId,
            Name = "DotNetRunTypesApp",
            RootPath = _tempDir,
            Repositories = [new RepositoryRecord { Id = repoId, Name = "Repo", LocalPath = _repoDir }]
        });

        // Runnable project types resolve to `dotnet run --project <file>`.
        foreach (var runnablePath in new[] { webProj, workerProj, consoleProj })
        {
            var resolved = await cmdBuilder.ResolveAndAuthorizeAsync(
                new StartRunRequest(appId, repoId, ProjectPath: runnablePath, Approve: true));
            Assert.Equal(["run", "--project", Path.GetFileName(runnablePath)], resolved.Arguments);
            Assert.EndsWith("dotnet.exe", resolved.Executable, StringComparison.OrdinalIgnoreCase);
        }

        // Non-runnable project types are rejected with clear messages.
        var libEx = await Assert.ThrowsAsync<RunPreconditionException>(() =>
            cmdBuilder.ResolveAndAuthorizeAsync(new StartRunRequest(appId, repoId, ProjectPath: libProj, Approve: true)));
        Assert.Contains("class library", libEx.Message, StringComparison.OrdinalIgnoreCase);

        var testEx = await Assert.ThrowsAsync<RunPreconditionException>(() =>
            cmdBuilder.ResolveAndAuthorizeAsync(new StartRunRequest(appId, repoId, ProjectPath: testProj, Approve: true)));
        Assert.Contains("test project", testEx.Message, StringComparison.OrdinalIgnoreCase);

        var legacyMvcEx = await Assert.ThrowsAsync<RunPreconditionException>(() =>
            cmdBuilder.ResolveAndAuthorizeAsync(new StartRunRequest(appId, repoId, ProjectPath: legacyMvcProj, Approve: true)));
        Assert.Contains("Visual Studio", legacyMvcEx.Message, StringComparison.OrdinalIgnoreCase);

        var legacyFxEx = await Assert.ThrowsAsync<RunPreconditionException>(() =>
            cmdBuilder.ResolveAndAuthorizeAsync(new StartRunRequest(appId, repoId, ProjectPath: legacyConsoleProj, Approve: true)));
        Assert.Contains("Visual Studio", legacyFxEx.Message, StringComparison.OrdinalIgnoreCase);
    }
}
