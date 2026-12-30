using System.Diagnostics;

namespace NoPonto.Application.Services.BackgroundServices;

public sealed record OutboxCleanupResult(
    int Deleted,
    int Batches,
    long DurationMilliseconds,
    bool Saturated,
    DateTimeOffset? OldestProcessedUtc,
    bool RetentionBacklogPresent);

public sealed record OutboxCleanupMetricsSnapshot(
    long Runs,
    long Deleted,
    long Batches,
    long DurationMilliseconds,
    long Failures,
    long Saturated);

public sealed class OutboxCleanupMetrics
{
    private long _runs, _deleted, _batches, _durationMilliseconds, _failures, _saturated;

    internal void RunStarted() => Interlocked.Increment(ref _runs);
    internal void Completed(OutboxCleanupResult result)
    {
        Interlocked.Add(ref _deleted, result.Deleted);
        Interlocked.Add(ref _batches, result.Batches);
        Interlocked.Add(ref _durationMilliseconds, result.DurationMilliseconds);
        if (result.Saturated) Interlocked.Increment(ref _saturated);
    }
    internal void Failed(long durationMilliseconds)
    {
        Interlocked.Increment(ref _failures);
        Interlocked.Add(ref _durationMilliseconds, durationMilliseconds);
    }

    public OutboxCleanupMetricsSnapshot Capture() => new(
        Interlocked.Read(ref _runs), Interlocked.Read(ref _deleted), Interlocked.Read(ref _batches),
        Interlocked.Read(ref _durationMilliseconds), Interlocked.Read(ref _failures),
        Interlocked.Read(ref _saturated));
}

internal static class ViagemOutboxCleanupPolicy
{
    internal static async Task<OutboxCleanupResult> ExecuteAsync(
        DateTimeOffset now,
        ViagemOutboxOptions options,
        Func<DateTimeOffset, int, CancellationToken, Task<int>> deleteBatch,
        Func<CancellationToken, Task<DateTimeOffset?>> findOldestProcessed,
        Func<TimeSpan, CancellationToken, Task> delay,
        CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var cutoff = now.AddHours(-options.RetentionHoursEffective);
        var deleted = 0;
        var batches = 0;
        var lastBatch = 0;
        var hardCap = options.CleanupAdaptiveEnabled
            ? Math.Max(options.CleanupMaxBatchesPerRun, options.CleanupAdaptiveMaxBatchesPerRun)
            : options.CleanupMaxBatchesPerRun;

        for (var batch = 0; batch < hardCap; batch++)
        {
            ct.ThrowIfCancellationRequested();
            // Alem do teto base so continua se o disco esta respondendo:
            // lote lento ou execucao longa param a extensao, sem delete a mais.
            if (batch >= options.CleanupMaxBatchesPerRun
                && Stopwatch.GetElapsedTime(started).TotalSeconds >= options.CleanupMaxDurationSeconds)
                break;
            var batchStarted = Stopwatch.GetTimestamp();
            lastBatch = await deleteBatch(cutoff, options.CleanupBatchSize, ct);
            var batchMs = Stopwatch.GetElapsedTime(batchStarted).TotalMilliseconds;
            deleted += lastBatch;
            batches++;
            if (lastBatch < options.CleanupBatchSize) break;
            if (batch + 1 >= options.CleanupMaxBatchesPerRun
                && batchMs > options.CleanupSlowBatchThresholdMs)
                break;
            if (batch + 1 < hardCap && options.CleanupDelayBetweenBatchesMs > 0)
                await delay(TimeSpan.FromMilliseconds(options.CleanupDelayBetweenBatchesMs), ct);
        }

        var saturated = batches >= options.CleanupMaxBatchesPerRun
            && lastBatch == options.CleanupBatchSize;
        var oldest = await findOldestProcessed(ct);
        return new(deleted, batches, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            saturated, oldest, oldest is { } value && value < cutoff);
    }
}
