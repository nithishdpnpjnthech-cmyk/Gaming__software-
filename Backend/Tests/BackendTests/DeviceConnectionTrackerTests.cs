using GamingCafe.Api.Hubs;

namespace GamingCafe.Api.Tests;

public class DeviceConnectionTrackerTests
{
    [Fact]
    public void DuplicateConnectionsAndDisconnectOrderingAreIndependent()
    {
        var tracker = new DeviceConnectionTracker();
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        Assert.True(tracker.Add("a", first));
        Assert.True(tracker.Add("b", first));
        Assert.True(tracker.Add("c", second));
        Assert.False(tracker.Add("a", second));
        Assert.True(tracker.Remove("b", out var owner));
        Assert.Equal(first, owner);
        Assert.Equal(1, tracker.CountForDevice(first));
        Assert.False(tracker.Remove("b", out _));
        Assert.True(tracker.Remove("a", out _));
        Assert.Equal(0, tracker.CountForDevice(first));
        Assert.Equal(1, tracker.CountForDevice(second));
    }

    [Fact]
    public void AbortOthers_ClosesOnlyTheOlderConnectionsOfTheSameDevice()
    {
        // A second Agent (or a stale half-open connection) for the same device must be closed when a new connection
        // takes over; connections of other devices and the new connection itself are untouched.
        var tracker = new DeviceConnectionTracker();
        var device = Guid.NewGuid(); var other = Guid.NewGuid();
        var aborted = new List<string>();
        Assert.True(tracker.Add("old-1", device, () => aborted.Add("old-1")));
        Assert.True(tracker.Add("old-2", device, () => aborted.Add("old-2")));
        Assert.True(tracker.Add("other", other, () => aborted.Add("other")));
        Assert.True(tracker.Add("new", device, () => aborted.Add("new")));

        Assert.Equal(2, tracker.AbortOthers(device, "new"));
        Assert.Equal(new[] { "old-1", "old-2" }, aborted.OrderBy(x => x).ToArray());
        Assert.Equal(0, tracker.AbortOthers(Guid.NewGuid(), "new"));
        Assert.Equal(0, tracker.AbortOthers(other, "other"));
    }

    [Fact]
    public void ConcurrentConnectionsAreCleanedUp()
    {
        var tracker = new DeviceConnectionTracker(); var device = Guid.NewGuid();
        Parallel.For(0, 1000, i => Assert.True(tracker.Add(i.ToString(), device)));
        Assert.Equal(1000, tracker.CountForDevice(device));
        Parallel.For(0, 1000, i => Assert.True(tracker.Remove(i.ToString(), out _)));
        Assert.Equal(0, tracker.Count);
        Assert.Equal(0, tracker.CountForDevice(device));
        Assert.Empty(tracker.GetConnectionIds(device));
    }

    [Fact]
    public void RemovalCleansOnlyTheDisconnectedConnectionAndRejectsInvalidMappings()
    {
        var tracker = new DeviceConnectionTracker();
        var device = Guid.NewGuid();
        var other = Guid.NewGuid();

        Assert.False(tracker.Add("", device));
        Assert.False(tracker.Add("empty-device", Guid.Empty));
        Assert.True(tracker.Add("device-a", device));
        Assert.True(tracker.Add("device-b", device));
        Assert.True(tracker.Add("other-a", other));

        Assert.True(tracker.Remove("device-a", out var removed));
        Assert.Equal(device, removed);
        Assert.Equal(["device-b"], tracker.GetConnectionIds(device));
        Assert.Equal(["other-a"], tracker.GetConnectionIds(other));
        Assert.False(tracker.Remove("unknown", out _));
    }

    [Fact]
    public void RestartedProcessStartsWithNoMappingsWhilePersistedHeartbeatRemainsAuthoritative()
    {
        var device = Guid.NewGuid();
        var beforeRestart = new DeviceConnectionTracker();
        Assert.True(beforeRestart.Add("old-connection", device));

        // A new server process must not infer offline status from an empty local cache.
        var afterRestart = new DeviceConnectionTracker();
        Assert.Equal(0, afterRestart.CountForDevice(device));
        Assert.True(afterRestart.Add("new-connection", device));
        Assert.Equal(["new-connection"], afterRestart.GetConnectionIds(device));
        Assert.True(afterRestart.Remove("new-connection", out _));
        Assert.Empty(afterRestart.GetConnectionIds(device));
    }
}
