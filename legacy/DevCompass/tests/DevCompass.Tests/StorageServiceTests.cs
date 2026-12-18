using System.Text.Json;
using DevCompass.App.Features.Storage;
using DevCompass.App.Host;
using Xunit;

namespace DevCompass.Tests;

public sealed class StorageServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "DevCompassStorageTests", Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;

    public StorageServiceTests()
    {
        _paths = new AppPaths(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try
            {
                Directory.Delete(_tempDir, recursive: true);
            }
            catch
            {
                // Ignore cleanup contention.
            }
        }
    }

    [Fact]
    public async Task ApplicationCrud_SurvivesServiceRestart()
    {
        using (var storage = new StorageService(_paths))
        {
            var initial = await storage.GetConfigAsync();
            Assert.NotNull(initial.Config);
            var app = BuildSampleApp("Premier");

            var saved = await storage.CreateApplicationAsync(initial.Config.Revision, app);
            Assert.Equal(2, saved.Revision);
            Assert.Single(saved.Applications);
        }

        // Simulate restart with a fresh StorageService instance on the same directory.
        using (var reopened = new StorageService(_paths))
        {
            var loaded = await reopened.GetConfigAsync();
            Assert.False(loaded.IsCorrupt);
            Assert.NotNull(loaded.Config);
            Assert.Equal(2, loaded.Config.Revision);
            var app = Assert.Single(loaded.Config.Applications);
            Assert.Equal("Premier", app.Name);
            Assert.Equal(3, app.Repositories.Count);
            Assert.Equal(2, app.Environments.Count);
        }
    }

    [Fact]
    public async Task Backups_KeepAtMostTenLatestFiles()
    {
        using var storage = new StorageService(_paths);
        var config = (await storage.GetConfigAsync()).Config!;
        var app = BuildSampleApp("App1");
        config = await storage.CreateApplicationAsync(config.Revision, app);

        for (var i = 0; i < 14; i++)
        {
            app.Description = $"Iteration {i}";
            config = await storage.UpdateApplicationAsync(app.Id, config.Revision, app);
            await Task.Delay(5);
        }

        var backups = await storage.GetBackupsAsync();
        Assert.Equal(StorageService.MaxConfigBackups, backups.Count);
    }

    [Fact]
    public async Task CorruptConfig_IsPreservedAndRecoveredFromBackup()
    {
        using var storage = new StorageService(_paths);
        var initial = (await storage.GetConfigAsync()).Config!;
        var first = await storage.CreateApplicationAsync(initial.Revision, BuildSampleApp("Alpha"));
        var second = await storage.CreateApplicationAsync(first.Revision, BuildSampleApp("Beta"));
        Assert.Equal(2, second.Applications.Count);

        // Corrupt config.json on disk.
        const string badContent = "{ \"schemaVersion\": 1, \"broken\": ";
        await File.WriteAllTextAsync(_paths.ConfigFilePath, badContent);

        var corruptLoad = await storage.GetConfigAsync();
        Assert.True(corruptLoad.IsCorrupt);
        Assert.Null(corruptLoad.Config);
        Assert.NotEmpty(corruptLoad.Backups);
        Assert.Equal(badContent, await File.ReadAllTextAsync(_paths.ConfigFilePath));

        // Writes must be blocked while corrupt.
        await Assert.ThrowsAsync<StorageConflictException>(() =>
            storage.CreateApplicationAsync(second.Revision, BuildSampleApp("Gamma")));
        Assert.Equal(badContent, await File.ReadAllTextAsync(_paths.ConfigFilePath));

        // Recovering preserves corrupt file as config.corrupt.*.json and restores latest backup.
        var recovered = await storage.RecoverFromBackupAsync(corruptLoad.Backups[0].FileName);
        Assert.Single(recovered.Applications);
        Assert.Equal("Alpha", recovered.Applications[0].Name);

        var quarantinedFiles = Directory.GetFiles(_paths.DataDirectory, "config.corrupt.*.json");
        Assert.Single(quarantinedFiles);
        Assert.Equal(badContent, await File.ReadAllTextAsync(quarantinedFiles[0]));
    }

    [Fact]
    public async Task StaleRevision_ThrowsConflict_WithoutOverwritingData()
    {
        using var storage = new StorageService(_paths);
        var initial = (await storage.GetConfigAsync()).Config!;
        var updated = await storage.CreateApplicationAsync(initial.Revision, BuildSampleApp("Sample"));

        await Assert.ThrowsAsync<StorageConflictException>(() =>
            storage.CreateApplicationAsync(initial.Revision, BuildSampleApp("Stale")));

        var current = (await storage.GetConfigAsync()).Config!;
        Assert.Equal(updated.Revision, current.Revision);
        Assert.Single(current.Applications);
    }

    [Fact]
    public async Task Validation_RejectsSecretFieldNamesAndUnsafeUrls()
    {
        using var storage = new StorageService(_paths);
        var initial = (await storage.GetConfigAsync()).Config!;
        var badApp = BuildSampleApp("BadApp");
        badApp.Environments[0].Resources.Add(new ResourceRecord
        {
            Id = Guid.NewGuid().ToString("D"),
            Kind = "url",
            Label = "Bad Link",
            Fields = new Dictionary<string, string>
            {
                ["url"] = "javascript:alert(1)",
                ["password"] = "do-not-store"
            }
        });

        var ex = await Assert.ThrowsAsync<StorageValidationException>(() =>
            storage.CreateApplicationAsync(initial.Revision, badApp));

        Assert.Contains(ex.Errors, e => e.Contains("secret field 'password'", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(ex.Errors, e => e.Contains("http or https", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ApplyImport_ClearsAllCommandApprovals()
    {
        using var storage = new StorageService(_paths);
        await storage.SaveStateAsync(new UserState
        {
            Theme = "dark",
            CommandApprovals = new Dictionary<string, string> { ["cmd-1"] = "hash-abc" }
        });

        var importConfig = new AppConfig
        {
            SchemaVersion = 1,
            Revision = 1,
            Applications = [BuildSampleApp("ImportedApp")]
        };
        var rawJson = JsonSerializer.Serialize(importConfig, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

        var preview = await storage.PreviewImportAsync(rawJson);
        Assert.True(preview.IsValid);
        Assert.Equal(["ImportedApp"], preview.AddedApplications);

        var applied = await storage.ApplyImportAsync(rawJson, expectedRevision: 1);
        Assert.Single(applied.Applications);

        var stateAfter = await storage.GetStateAsync();
        Assert.Empty(stateAfter.CommandApprovals);
        Assert.Equal("dark", stateAfter.Theme);
    }

    [Fact]
    public async Task Validation_RejectsExpandedSecretFieldsAndValues_AndSanitizesExports()
    {
        using var storage = new StorageService(_paths);
        var initial = (await storage.GetConfigAsync()).Config!;

        // 1. Reject expanded normalized secret field names (access_token, refreshToken, client-secret, connectionString, private_key).
        var secretFieldNames = new[]
        {
            "accessToken", "access_token", "access-token",
            "refreshToken", "refresh_token",
            "clientSecret", "client_secret",
            "connectionString", "connection_string", "connStr",
            "privateKey", "private_key", "rsaPrivateKey",
            "bearerToken", "apiKey", "personalAccessToken"
        };

        foreach (var fieldName in secretFieldNames)
        {
            var app = BuildSampleApp($"SecretName-{fieldName}");
            app.Environments[0].Resources.Add(new ResourceRecord
            {
                Id = Guid.NewGuid().ToString("D"),
                Kind = "other",
                Label = "Bad Resource",
                Fields = new Dictionary<string, string> { [fieldName] = "sensitive-val" }
            });

            var ex = await Assert.ThrowsAsync<StorageValidationException>(() =>
                storage.CreateApplicationAsync(initial.Revision, app));
            Assert.Contains(ex.Errors, e => e.Contains($"secret field '{fieldName}'", StringComparison.OrdinalIgnoreCase));
        }

        // 2. Allow legitimate non-secret resource fields including 'key', 'value', 'publicKey', and 'auth'.
        var cleanApp = BuildSampleApp("AllowedFieldsApp");
        cleanApp.Environments[0].Resources.Add(new ResourceRecord
        {
            Id = Guid.NewGuid().ToString("D"),
            Kind = "other",
            Label = "Safe Metadata",
            Fields = new Dictionary<string, string>
            {
                ["key"] = "featureFlag",
                ["value"] = "enabled",
                ["publicKey"] = "ssh-ed25519-public-id"
            }
        });
        var savedClean = await storage.CreateApplicationAsync(initial.Revision, cleanApp);

        // 3. Reject secret-like values placed into non-secret fields or gitHubUrl.
        var badValueApp = BuildSampleApp("SecretValueApp");
        badValueApp.Repositories[0].GitHubUrl = "https://user:ghp_secret@github.com/org/repo";
        badValueApp.Environments[0].Resources.Add(new ResourceRecord
        {
            Id = Guid.NewGuid().ToString("D"),
            Kind = "other",
            Label = "Sneaky Resource",
            Fields = new Dictionary<string, string>
            {
                ["value"] = "Server=prod;Database=App;Password=SuperSecret123;",
                ["noteKey"] = "-----BEGIN RSA PRIVATE KEY-----\nMIIE...\n-----END RSA PRIVATE KEY-----"
            }
        });
        badValueApp.Environments[0].Resources.Add(new ResourceRecord
        {
            Id = Guid.NewGuid().ToString("D"),
            Kind = "url",
            Label = "CredUrl",
            Fields = new Dictionary<string, string> { ["url"] = "https://admin:pass123@app.example.com" }
        });

        var valEx = await Assert.ThrowsAsync<StorageValidationException>(() =>
            storage.CreateApplicationAsync(savedClean.Revision, badValueApp));
        Assert.Contains(valEx.Errors, e => e.Contains("embedded credentials", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(valEx.Errors, e => e.Contains("connection string credentials", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(valEx.Errors, e => e.Contains("private key", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(valEx.Errors, e => e.Contains("embedded URL credentials", StringComparison.OrdinalIgnoreCase));

        // 4. Even if config.json on disk contains legacy/hand-edited credentials, export strips/redacts all of them.
        var dirtyDiskConfig = new AppConfig
        {
            SchemaVersion = 1,
            Revision = 5,
            Applications =
            [
                new ApplicationRecord
                {
                    Id = "dirty-app",
                    Name = "DirtyApp",
                    RootPath = @"C:\src",
                    Repositories =
                    [
                        new RepositoryRecord
                        {
                            Id = "dirty-repo",
                            Name = "Api",
                            LocalPath = @"C:\src\api",
                            GitHubUrl = "https://pat:secret123@github.com/org/api"
                        }
                    ],
                    Environments =
                    [
                        new EnvironmentRecord
                        {
                            Id = "dirty-env",
                            Name = "DEV",
                            Order = 1,
                            Resources =
                            [
                                new ResourceRecord
                                {
                                    Id = "dirty-res",
                                    Kind = "other",
                                    Label = "Legacy Secrets",
                                    Fields = new Dictionary<string, string>
                                    {
                                        ["access_token"] = "tok-12345",
                                        ["refresh_token"] = "ref-67890",
                                        ["client_secret"] = "cli-abcde",
                                        ["value"] = "Server=db;Pwd=HiddenPwd!",
                                        ["pem"] = "-----BEGIN PRIVATE KEY-----abc",
                                        ["channel"] = "#safe-channel"
                                    }
                                },
                                new ResourceRecord
                                {
                                    Id = "dirty-url",
                                    Kind = "url",
                                    Label = "Site",
                                    Fields = new Dictionary<string, string>
                                    {
                                        ["url"] = "https://user:topsecret@dev.example.com/app"
                                    }
                                }
                            ]
                        }
                    ]
                }
            ]
        };
        await File.WriteAllTextAsync(_paths.ConfigFilePath, JsonSerializer.Serialize(dirtyDiskConfig, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));

        var exportedJson = await storage.ExportConfigJsonAsync();
        Assert.DoesNotContain("tok-12345", exportedJson, StringComparison.Ordinal);
        Assert.DoesNotContain("ref-67890", exportedJson, StringComparison.Ordinal);
        Assert.DoesNotContain("cli-abcde", exportedJson, StringComparison.Ordinal);
        Assert.DoesNotContain("HiddenPwd", exportedJson, StringComparison.Ordinal);
        Assert.DoesNotContain("BEGIN PRIVATE KEY", exportedJson, StringComparison.Ordinal);
        Assert.DoesNotContain("secret123", exportedJson, StringComparison.Ordinal);
        Assert.DoesNotContain("topsecret", exportedJson, StringComparison.Ordinal);
        Assert.Contains("#safe-channel", exportedJson, StringComparison.Ordinal);
        Assert.Contains("https://dev.example.com/app", exportedJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validation_RejectsDuplicateNestedIdsWithClearErrors()
    {
        using var storage = new StorageService(_paths);
        var initial = (await storage.GetConfigAsync()).Config!;

        // Duplicate repository ID
        var dupRepoApp = BuildSampleApp("DupRepoApp");
        dupRepoApp.Repositories[1].Id = dupRepoApp.Repositories[0].Id;
        var repoEx = await Assert.ThrowsAsync<StorageValidationException>(() =>
            storage.CreateApplicationAsync(initial.Revision, dupRepoApp));
        Assert.Contains(repoEx.Errors, e => e.Contains("Duplicate repository id", StringComparison.OrdinalIgnoreCase));

        // Duplicate command ID
        var dupCmdApp = BuildSampleApp("DupCmdApp");
        dupCmdApp.Repositories[0].Commands =
        [
            new CommandRecord { Id = "cmd-dup", Label = "Run 1", Executable = "dotnet", Arguments = ["run"] },
            new CommandRecord { Id = "CMD-DUP", Label = "Run 2", Executable = "dotnet", Arguments = ["build"] }
        ];
        var cmdEx = await Assert.ThrowsAsync<StorageValidationException>(() =>
            storage.CreateApplicationAsync(initial.Revision, dupCmdApp));
        Assert.Contains(cmdEx.Errors, e => e.Contains("Duplicate command id", StringComparison.OrdinalIgnoreCase));

        // Duplicate folder ID
        var dupFolderApp = BuildSampleApp("DupFolderApp");
        dupFolderApp.Folders =
        [
            new ProjectFolderRecord { Id = "fld-1", Name = "Docs", LocalPath = @"C:\src\docs" },
            new ProjectFolderRecord { Id = "fld-1", Name = "Scripts", LocalPath = @"C:\src\scripts" }
        ];
        var fldEx = await Assert.ThrowsAsync<StorageValidationException>(() =>
            storage.CreateApplicationAsync(initial.Revision, dupFolderApp));
        Assert.Contains(fldEx.Errors, e => e.Contains("Duplicate project folder id", StringComparison.OrdinalIgnoreCase));

        // Duplicate environment ID
        var dupEnvApp = BuildSampleApp("DupEnvApp");
        dupEnvApp.Environments[1].Id = dupEnvApp.Environments[0].Id;
        var envEx = await Assert.ThrowsAsync<StorageValidationException>(() =>
            storage.CreateApplicationAsync(initial.Revision, dupEnvApp));
        Assert.Contains(envEx.Errors, e => e.Contains("Duplicate environment id", StringComparison.OrdinalIgnoreCase));

        // Duplicate resource ID
        var dupResApp = BuildSampleApp("DupResApp");
        dupResApp.Environments[0].Resources.Add(new ResourceRecord
        {
            Id = dupResApp.Environments[0].Resources[0].Id,
            Kind = "other",
            Label = "Duplicate Res"
        });
        var resEx = await Assert.ThrowsAsync<StorageValidationException>(() =>
            storage.CreateApplicationAsync(initial.Revision, dupResApp));
        Assert.Contains(resEx.Errors, e => e.Contains("Duplicate resource id", StringComparison.OrdinalIgnoreCase));
    }

    private static ApplicationRecord BuildSampleApp(string name)
    {
        return new ApplicationRecord
        {
            Id = Guid.NewGuid().ToString("D"),
            Name = name,
            Description = "Synthetic test app",
            Tags = ["test"],
            RootPath = @"C:\src",
            Repositories =
            [
                new RepositoryRecord { Id = Guid.NewGuid().ToString("D"), Name = "Backend", Type = "backend", LocalPath = @"C:\src\api" },
                new RepositoryRecord { Id = Guid.NewGuid().ToString("D"), Name = "Frontend", Type = "frontend", LocalPath = @"C:\src\ui" },
                new RepositoryRecord { Id = Guid.NewGuid().ToString("D"), Name = "SQL", Type = "sql", LocalPath = @"C:\src\sql" }
            ],
            Environments =
            [
                new EnvironmentRecord
                {
                    Id = Guid.NewGuid().ToString("D"),
                    Name = "DEV",
                    Order = 1,
                    IsProduction = false,
                    Resources =
                    [
                        new ResourceRecord
                        {
                            Id = Guid.NewGuid().ToString("D"),
                            Kind = "sql",
                            Label = "Main DB",
                            Fields = new Dictionary<string, string> { ["server"] = "DEVSQL01", ["database"] = "SampleDb", ["auth"] = "windows" }
                        }
                    ]
                },
                new EnvironmentRecord
                {
                    Id = Guid.NewGuid().ToString("D"),
                    Name = "PROD",
                    Order = 2,
                    IsProduction = true,
                    Resources =
                    [
                        new ResourceRecord
                        {
                            Id = Guid.NewGuid().ToString("D"),
                            Kind = "other",
                            Label = "Custom Ops",
                            Fields = new Dictionary<string, string> { ["channel"] = "#ops" }
                        }
                    ]
                }
            ]
        };
    }
}
