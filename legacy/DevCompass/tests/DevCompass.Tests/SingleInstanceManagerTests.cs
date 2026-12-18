using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using DevCompass.App.Host;
using Xunit;

namespace DevCompass.Tests;

public sealed class SingleInstanceManagerTests
{
    [Fact]
    public async Task SecondInstance_NotifiesFirstInstanceOverCurrentUserPipe()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var mutexName = $@"Local\DevCompass.Test.{suffix}";
        var pipeName = $"DevCompass.Test.Pipe.{suffix}";

        using var first = new SingleInstanceManager(mutexName, pipeName);
        Assert.True(first.TryAcquireOrNotifyExisting());

        var openSignaled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        first.StartPipeServer(() => openSignaled.TrySetResult());

        // Give the pipe listener a brief moment to enter WaitForConnectionAsync.
        await Task.Delay(50);

        using var second = new SingleInstanceManager(mutexName, pipeName);
        Assert.False(second.TryAcquireOrNotifyExisting(connectTimeoutMs: 3000));

        var completed = await Task.WhenAny(openSignaled.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(openSignaled.Task, completed);
    }

    [Fact]
    public void PipeServer_GrantsAccessOnlyToCurrentUser()
    {
        var pipeName = $"DevCompass.Test.Acl.{Guid.NewGuid():N}";
        using var pipe = SingleInstanceManager.CreateCurrentUserPipeServer(pipeName);

        var security = pipe.GetAccessControl();
        var rules = security
            .GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier))
            .Cast<PipeAccessRule>()
            .ToList();

        var currentUser = WindowsIdentity.GetCurrent().User;
        Assert.NotNull(currentUser);
        var rule = Assert.Single(rules);
        Assert.Equal(currentUser, rule.IdentityReference);
        Assert.Equal(AccessControlType.Allow, rule.AccessControlType);
    }
}
