using System.Collections.Concurrent;
using PasswordVault.Core.Model;
using PasswordVault.Core.Sync;

namespace PasswordVault.Tests;

/// <summary>
/// Runs async code on one thread with a message pump, like a WinForms UI thread.
/// Any sync-over-async (blocking on a Task) deadlocks here, exactly as it would in the app.
/// </summary>
internal sealed class SingleThreadContext : SynchronizationContext
{
    private readonly BlockingCollection<(SendOrPostCallback, object?)> _queue = new();

    public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

    public static void Run(Func<Task> func, TimeSpan timeout)
    {
        var ctx = new SingleThreadContext();
        Exception? error = null;
        var thread = new Thread(() =>
        {
            SetSynchronizationContext(ctx);
            var task = func();
            task.ContinueWith(_ => ctx._queue.CompleteAdding(), TaskScheduler.Default);
            foreach (var (d, s) in ctx._queue.GetConsumingEnumerable()) d(s);
            error = task.Exception?.InnerException;
        });
        thread.Start();
        if (!thread.Join(timeout)) throw new TimeoutException("Deadlock: the operation never completed on a UI-style thread.");
        if (error is not null) throw error;
    }
}

public sealed class UiThreadTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pwvault-ui").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void CreateEditOpen_DoNotDeadlockOnUiThread() =>
        SingleThreadContext.Run(async () =>
        {
            var cloud = new FakeCloud();
            var cache = Path.Combine(_dir, "a.json");
            using (var s = await VaultSession.CreateAsync(cloud, cache, "correct horse battery staple"))
            {
                s.Data.Entries.Add(new VaultEntry { Title = "x" });
                await s.SaveAsync();
                await s.RefreshAsync();
            }
            var (o, _) = await VaultSession.OpenAsync(cloud, cache, "correct horse battery staple");
            o.Dispose();
        }, TimeSpan.FromSeconds(30));
}
