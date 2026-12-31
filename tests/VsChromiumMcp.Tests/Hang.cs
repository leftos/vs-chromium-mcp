namespace VsChromiumMcp.Tests;

/// <summary>Waits with a hang guard that a passing run never reaches.</summary>
internal static class Hang {
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(60);

    public static async Task Guarded(Task task, string what) {
        try {
            await task.WaitAsync(Guard, TestContext.Current.CancellationToken);
        } catch (TimeoutException) when (!task.IsCompleted) {
            Assert.Fail($"hung waiting for {what}");
        }
    }

    public static async Task<T> Guarded<T>(Task<T> task, string what) {
        await Guarded((Task)task, what);
        return await task;
    }
}
