namespace GamingCafe.Api.Services;

public sealed class SessionPostCommitActions
{
    private List<Func<Task>>? _pending;

    internal void Begin() => _pending = [];

    internal Task RunOrDeferAsync(Func<Task> action)
    {
        if (_pending is null)
            return action();

        _pending.Add(action);
        return Task.CompletedTask;
    }

    internal void Discard() => _pending = null;

    internal async Task RunAsync()
    {
        var pending = _pending;
        _pending = null;
        if (pending is null)
            return;

        foreach (var action in pending)
            await action();
    }
}
