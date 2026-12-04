using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace Aetheris.Kernel.Core.Execution;

/// <summary>
/// Runs independent, pure units of compiler work concurrently and hands their results back in input order, so a
/// caller that consumes them in order behaves exactly as if they had run one after another: the same results, the same
/// diagnostics in the same order, and the first failure in input order rethrown.
/// <para>
/// Only work that reads shared state and writes nothing shared belongs here: a mutex region's proof, one level of a
/// section stack. Committing results into a body stays with the caller, on one thread.
/// </para>
/// <para>
/// Most builds are a few milliseconds, less than starting the thread pool costs. The first item runs on the calling
/// thread and is timed; the rest join the pool only when the remaining work is worth it.
/// </para>
/// </summary>
public static class KernelParallel
{
    private static int degree = DefaultDegree();

    /// <summary>The most threads compiler work may use. One keeps everything on the calling thread. Read from
    /// <c>AETHERIS_THREADS</c> when set, otherwise the processor count.</summary>
    public static int MaxDegree
    {
        get => Volatile.Read(ref degree);
        set => Volatile.Write(ref degree, int.Max(1, value));
    }

    /// <summary>Estimated remaining work below which the rest stays on the calling thread.</summary>
    public static TimeSpan MinimumParallelWork { get; set; } = TimeSpan.FromMilliseconds(2);

    private static int DefaultDegree() =>
        int.TryParse(Environment.GetEnvironmentVariable("AETHERIS_THREADS"), out var threads) && threads > 0
            ? threads : Environment.ProcessorCount;

    /// <summary>Applies <paramref name="map"/> to every item and returns the results in input order.</summary>
    public static TResult[] Map<TItem, TResult>(IReadOnlyList<TItem> items, Func<TItem, TResult> map)
    {
        var results = new TResult[items.Count];
        if (items.Count == 0) return results;
        var maxDegree = MaxDegree;
        var clock = Stopwatch.StartNew();
        results[0] = map(items[0]);
        var first = clock.Elapsed;
        if (items.Count == 1) return results;
        if (maxDegree == 1 || first * (items.Count - 1) < MinimumParallelWork)
        {
            for (var i = 1; i < items.Count; i++) results[i] = map(items[i]);
            return results;
        }

        var failures = new ExceptionDispatchInfo?[items.Count];
        Parallel.For(1, items.Count, new ParallelOptions { MaxDegreeOfParallelism = maxDegree }, i =>
        {
            try { results[i] = map(items[i]); }
            catch (Exception error) { failures[i] = ExceptionDispatchInfo.Capture(error); }
        });
        foreach (var failure in failures) failure?.Throw();
        return results;
    }
}
