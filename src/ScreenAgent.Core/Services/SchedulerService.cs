using System.Text;
using System.Text.Json;
using ScreenAgent.Core.Abstractions;
using ScreenAgent.Core.Models;

namespace ScreenAgent.Core.Services;

/// <summary>In-process scheduler with disk persistence. Fires one-shot and recurring plans through the ActionExecutor.</summary>
public sealed class SchedulerService : IScheduler, IDisposable
{
    private readonly string _jobsFile;
    private readonly LogService _log;
    private readonly SafetyGuard _safety;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly List<ScheduledJob> _jobs = new();
    private readonly SemaphoreSlim _tickGate = new(1, 1);

    private Func<ActionPlan, CancellationToken, Task<PlanExecutionResult>>? _executor;
    private Timer? _timer;
    private bool _disposed;

    public event Action? JobsChanged;
    public event Action<ScheduledJob>? JobStarted;
    public event Action<ScheduledJob, PlanExecutionResult>? JobCompleted;

    public SchedulerService(AppPaths paths, LogService log, SafetyGuard safety, TimeProvider? timeProvider = null)
    {
        Directory.CreateDirectory(paths.RootDirectory);
        _jobsFile = paths.JobsFile;
        _log = log;
        _safety = safety;
        _time = timeProvider ?? TimeProvider.System;
        _safety.Killed += OnSafetyKilled;
    }

    public void AttachExecutor(Func<ActionPlan, CancellationToken, Task<PlanExecutionResult>> executor) => _executor = executor;

    public void Load()
    {
        lock (_gate)
        {
            _jobs.Clear();
            if (File.Exists(_jobsFile))
            {
                try
                {
                    var json = File.ReadAllText(_jobsFile, Encoding.UTF8);
                    var loaded = JsonSerializer.Deserialize<List<ScheduledJob>>(json, ActionJson.Options) ?? new List<ScheduledJob>();
                    _jobs.AddRange(loaded.Where(j => j.Plan is not null));
                }
                catch (Exception ex)
                {
                    _log.Warn("Could not read pending jobs: " + ex.Message, "scheduler");
                }
            }

            var now = _time.GetUtcNow();
            foreach (var job in _jobs)
            {
                if (job.Repeat is { EverySeconds: > 0 } repeat)
                {
                    var until = ParseUtc(repeat.UntilUtc);
                    while (job.DueTimeUtc <= now)
                    {
                        if (until is not null && job.DueTimeUtc + TimeSpan.FromSeconds(repeat.EverySeconds) > until)
                        {
                            job.Paused = true;
                            break;
                        }
                        job.DueTimeUtc += TimeSpan.FromSeconds(repeat.EverySeconds);
                    }
                    if (until is not null && job.DueTimeUtc > until) job.Paused = true;
                }
                else if (job.DueTimeUtc <= now && !job.Paused)
                {
                    _log.Info($"Missed job '{job.Summary}' is due now and will run on the next scheduler tick.", "scheduler");
                    job.DueTimeUtc = now;
                }
            }

            _jobs.RemoveAll(j => j.Paused && j.Repeat is not null);
            _jobs.Sort((a, b) => a.DueTimeUtc.CompareTo(b.DueTimeUtc));
            PersistLocked();
        }
        JobsChanged?.Invoke();
    }

    public void Start()
    {
        _timer ??= new Timer(_ => _ = SafeTickAsync(), null, TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(500));
    }

    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
    }

    public IReadOnlyList<ScheduledJob> GetJobs()
    {
        lock (_gate) return _jobs.OrderBy(j => j.DueTimeUtc).Select(CloneJob).ToList();
    }

    public Task<ScheduledJob> ScheduleAsync(ActionPlan plan, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var now = _time.GetUtcNow();
        var due = ComputeDue(plan.Schedule, now);
        var job = new ScheduledJob
        {
            Id = Guid.NewGuid().ToString("N"),
            DueTimeUtc = due,
            Plan = plan,
            Repeat = plan.Schedule?.Repeat,
            Summary = !string.IsNullOrWhiteSpace(plan.Explanation) ? plan.Explanation :
                      !string.IsNullOrWhiteSpace(plan.Intent) ? plan.Intent : "Scheduled plan",
            CreatedUtc = now
        };

        if (job.Repeat is { EverySeconds: <= 0 }) job.Repeat = null;

        lock (_gate)
        {
            _jobs.Add(job);
            _jobs.Sort((a, b) => a.DueTimeUtc.CompareTo(b.DueTimeUtc));
            PersistLocked();
        }

        _log.Info($"Scheduled '{job.Summary}' for {job.DueTimeUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}" +
                  (job.Repeat is not null ? $" every {job.Repeat.EverySeconds:0}s" : string.Empty), "scheduler");
        JobsChanged?.Invoke();
        return Task.FromResult(CloneJob(job));
    }

    public Task<bool> CancelAsync(string jobId)
    {
        bool removed;
        lock (_gate)
        {
            removed = _jobs.RemoveAll(j => j.Id == jobId) > 0;
            if (removed) PersistLocked();
        }

        if (removed)
        {
            _log.Info($"Cancelled scheduled job {jobId}.", "scheduler");
            JobsChanged?.Invoke();
        }
        return Task.FromResult(removed);
    }

    public Task<bool> RescheduleAsync(string jobId, double delaySeconds)
    {
        if (delaySeconds <= 0) return Task.FromResult(false);
        bool updated;
        lock (_gate)
        {
            var job = _jobs.FirstOrDefault(j => j.Id == jobId);
            updated = job is not null;
            if (job is not null)
            {
                job.DueTimeUtc = _time.GetUtcNow().AddSeconds(delaySeconds);
                job.Paused = false;
                _jobs.Sort((a, b) => a.DueTimeUtc.CompareTo(b.DueTimeUtc));
                PersistLocked();
            }
        }

        if (updated)
        {
            _log.Info($"Rescheduled job {jobId} to run in {delaySeconds:0} seconds.", "scheduler");
            JobsChanged?.Invoke();
        }
        return Task.FromResult(updated);
    }

    public static DateTimeOffset ComputeDue(ScheduleSpec? spec, DateTimeOffset now)
    {
        if (spec is null) return now;
        if (!string.IsNullOrWhiteSpace(spec.At))
        {
            var at = ParseAbsolute(spec.At);
            if (at is not null) return at.Value < now ? now : at.Value;
        }
        if (spec.DelaySeconds is { } delay && delay > 0) return now.AddSeconds(delay);
        if (spec.Repeat is { EverySeconds: > 0 } repeat) return now.AddSeconds(repeat.EverySeconds);
        return now;
    }

    private static DateTimeOffset? ParseAbsolute(string text)
    {
        if (DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeLocal, out var value))
            return value;
        return null;
    }

    private static DateTimeOffset? ParseUtc(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var value) ? value : null;

    private async Task SafeTickAsync()
    {
        try { await RunDueAsync(_time.GetUtcNow()).ConfigureAwait(false); }
        catch (Exception ex) { _log.Warn("Scheduler tick failed: " + ex.Message, "scheduler"); }
    }

    /// <summary>Runs every job due at or before <paramref name="now"/>. Public so tests can drive the clock deterministically.</summary>
    public async Task RunDueAsync(DateTimeOffset now)
    {
        if (!await _tickGate.WaitAsync(0).ConfigureAwait(false)) return;
        try
        {
            if (_safety.IsKilled) return;
            var executor = _executor;
            List<ScheduledJob> due;
            lock (_gate)
            {
                due = _jobs.Where(j => !j.Paused && j.DueTimeUtc <= now).OrderBy(j => j.DueTimeUtc).ToList();
                if (due.Count == 0) return;

                foreach (var job in due)
                {
                    _jobs.Remove(job);
                    if (job.Repeat is { EverySeconds: > 0 } repeat)
                    {
                        var next = job.DueTimeUtc + TimeSpan.FromSeconds(repeat.EverySeconds);
                        while (next <= now) next += TimeSpan.FromSeconds(repeat.EverySeconds);
                        var until = ParseUtc(repeat.UntilUtc);
                        if (until is null || next <= until)
                        {
                            job.DueTimeUtc = next;
                            _jobs.Add(job);
                        }
                    }
                }

                _jobs.Sort((a, b) => a.DueTimeUtc.CompareTo(b.DueTimeUtc));
                PersistLocked();
            }
            JobsChanged?.Invoke();

            foreach (var job in due)
            {
                if (_safety.IsKilled) break;
                if (executor is null)
                {
                    _log.Warn($"Due job '{job.Summary}' skipped: no executor is attached.", "scheduler");
                    continue;
                }

                _log.Info($"Running scheduled job '{job.Summary}'.", "scheduler");
                JobStarted?.Invoke(job);
                PlanExecutionResult result;
                try
                {
                    var plan = job.Plan;
                    // The schedule envelope has already been consumed; nested actions run directly.
                    var runtimePlan = new ActionPlan
                    {
                        Intent = plan.Intent,
                        Explanation = plan.Explanation,
                        RequiresConfirmation = plan.RequiresConfirmation,
                        Actions = plan.Actions
                    };
                    result = await executor(runtimePlan, _safety.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    result = new PlanExecutionResult { Success = false, Cancelled = true, Message = "Cancelled by kill switch." };
                }
                catch (Exception ex)
                {
                    result = new PlanExecutionResult { Success = false, Message = ex.Message };
                }

                job.LastRunUtc = _time.GetUtcNow();
                job.RunCount++;
                if (job.Repeat is not null)
                {
                    lock (_gate)
                    {
                        var stored = _jobs.FirstOrDefault(j => j.Id == job.Id);
                        if (stored is not null)
                        {
                            stored.LastRunUtc = job.LastRunUtc;
                            stored.RunCount = job.RunCount;
                            PersistLocked();
                        }
                    }
                }
                JobCompleted?.Invoke(job, result);
                JobsChanged?.Invoke();
            }
        }
        finally
        {
            _tickGate.Release();
        }
    }

    private void OnSafetyKilled()
    {
        bool hadJobs;
        lock (_gate)
        {
            hadJobs = _jobs.Count > 0;
            _jobs.Clear();
            if (hadJobs) PersistLocked();
        }

        if (hadJobs) _log.Warn("Kill switch activated: all pending scheduled jobs were aborted.", "scheduler");
        JobsChanged?.Invoke();
    }

    private void PersistLocked()
    {
        try
        {
            var json = JsonSerializer.Serialize(_jobs, ActionJson.PrettyOptions);
            var temp = _jobsFile + ".tmp";
            File.WriteAllText(temp, json, Encoding.UTF8);
            File.Move(temp, _jobsFile, overwrite: true);
        }
        catch (Exception ex)
        {
            _log.Warn("Could not persist jobs: " + ex.Message, "scheduler");
        }
    }

    private static ScheduledJob CloneJob(ScheduledJob job)
    {
        var json = JsonSerializer.Serialize(job, ActionJson.Options);
        return JsonSerializer.Deserialize<ScheduledJob>(json, ActionJson.Options) ?? job;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _safety.Killed -= OnSafetyKilled;
        Stop();
        _tickGate.Dispose();
    }
}
