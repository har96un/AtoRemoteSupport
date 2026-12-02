using HizliBaglan.Core.Runtime;
using Xunit;

namespace HizliBaglan.Tests;

public sealed class SingleInstanceGuardTests
{
    [Fact]
    public async Task SecondInstance_SignalsPrimary_AndReleasesCleanlyOnDispose()
    {
        string key = $"TestGuard_{Guid.NewGuid():N}";
        var activated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using (var primary = new SingleInstanceGuard(key))
        {
            Assert.True(primary.IsPrimaryInstance);
            primary.StartActivationListener(() => activated.TrySetResult());

            using var duplicate = new SingleInstanceGuard(key);
            Assert.False(duplicate.IsPrimaryInstance);

            await activated.Task.WaitAsync(TimeSpan.FromSeconds(2));
        }

        using var afterDispose = new SingleInstanceGuard(key);
        Assert.True(afterDispose.IsPrimaryInstance);
    }
}
