namespace GameServer.Modules.Sanctum;

/// <summary>Sanctum work the tick or a hook starts without waiting for it (a send, a spawn, a hazard's hit).</summary>
static class SanctumTasks
{
    /// <summary>Runs <paramref name="task"/> on its own, logging it if it fails instead of leaving the error unobserved.</summary>
    public static void Observe(Task task, string what)
    {
        if (task.IsCompletedSuccessfully) return;
        task.ContinueWith(t => Console.WriteLine($"[sanctum] {what} failed: {t.Exception?.GetBaseException().Message}"),
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }
}
