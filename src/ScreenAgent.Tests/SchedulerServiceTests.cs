using ScreenAgent.Core.Models;
using ScreenAgent.Core.Services;

namespace ScreenAgent.Tests;

public class SchedulerServiceTests : IDisposable
{
    private readonly string _root;
    private readonly AppPaths _paths;
    private readonly LogService _log;
    private readonly SafetyGuard _safety;
    private readonly FakeTimeProvider _time;
    private readonly SchedulerService _scheduler;
    private readonly List<ActionPlan> _executed = new();

    public SchedulerServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ScreenAgent.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _paths = new AppPaths(_root);
        _paths.EnsureCreated();
        _log = new LogService(_paths.LogsDirectory);
        _safety = new SafetyGuard();
        _time = new FakeTimeProvider { UtcNow = new DateTimeOffset(2026, 1, 2, 10, 0, 0, TimeSpan.Zero) };
        _scheduler = new SchedulerService(_paths, _log, _safety, _time);
        _scheduler.AttachExecutor((plan, _) =>
        {
            _executed.Add(plan);
            return Task.FromResult(new PlanExecutionResult { Success = true, Message = "executed" });
        });
    }

    private static ActionPlan MakePlan(string name, double delaySeconds, double? everySeconds = null) => new()
    {
        Intent = "scheduled_log",
        Explanation = name,
        Schedule = new ScheduleSpec
        {
            DelaySeconds = delaySeconds,
            Repeat = everySeconds is null ? null : new RepeatSpec { EverySeconds = everySeconds.Value }
        },
        Actions = { new PlannedAction { Type = ActionTypes.Log, Text = name } }
    };

    [Fact]
    public async Task OneShotJob_RunsOnlyWhenDue_AndOnlyOnce()
    {
        var job = await _scheduler.ScheduleAsync(MakePlan("one-shot", 10));
        Assert.Equal(_time.UtcNow.AddSeconds(10), job.DueTimeUtc);
        Assert.Single(_scheduler.GetJobs());

        await _scheduler.RunDueAsync(_time.UtcNow.AddSeconds(9.9));
        Assert.Empty(_executed);
        Assert.Single(_scheduler.GetJobs());

        await _scheduler.RunDueAsync(_time.UtcNow.AddSeconds(10));
        Assert.Single(_executed);
        Assert.Empty(_scheduler.GetJobs());
        Assert.Null(_executed[0].Schedule); // schedule envelope is consumed by the scheduler
        Assert.Equal("one-shot", _executed[0].Actions[0].Text);

        await _scheduler.RunDueAsync(_time.UtcNow.AddSeconds(3600));
        Assert.Single(_executed);
        Assert.Empty(_scheduler.GetJobs());
    }

    [Fact]
    public async Task RecurringJob_RepeatsAtInterval_AndCanBeCancelled()
    {
        var created = await _scheduler.ScheduleAsync(MakePlan("recurring", 5, everySeconds: 5));
        Assert.Equal(_time.UtcNow.AddSeconds(5), created.DueTimeUtc);

        await _scheduler.RunDueAsync(_time.UtcNow.AddSeconds(5));
        Assert.Single(_executed);
        var remaining = Assert.Single(_scheduler.GetJobs());
        Assert.Equal(_time.UtcNow.AddSeconds(10), remaining.DueTimeUtc);

        await _scheduler.RunDueAsync(_time.UtcNow.AddSeconds(10));
        Assert.Equal(2, _executed.Count);
        Assert.Equal(_time.UtcNow.AddSeconds(15), Assert.Single(_scheduler.GetJobs()).DueTimeUtc);

        Assert.False(await _scheduler.CancelAsync("missing-id"));
        Assert.True(await _scheduler.CancelAsync(remaining.Id));
        Assert.Empty(_scheduler.GetJobs());

        await _scheduler.RunDueAsync(_time.UtcNow.AddSeconds(60));
        Assert.Equal(2, _executed.Count);
    }

    [Fact]
    public async Task RecurringJob_DoesNotFireMultipleTimesForOneLateTick()
    {
        await _scheduler.ScheduleAsync(MakePlan("late-recurring", 5, everySeconds: 5));

        await _scheduler.RunDueAsync(_time.UtcNow.AddSeconds(17));

        Assert.Single(_executed);
        Assert.Equal(_time.UtcNow.AddSeconds(20), Assert.Single(_scheduler.GetJobs()).DueTimeUtc);
    }

    [Fact]
    public async Task KillSwitch_ClearsPendingJobs_AndPreventsExecution()
    {
        await _scheduler.ScheduleAsync(MakePlan("job-a", 5));
        await _scheduler.ScheduleAsync(MakePlan("job-b", 60, everySeconds: 30));
        Assert.Equal(2, _scheduler.GetJobs().Count);

        _safety.Kill();

        Assert.Empty(_scheduler.GetJobs());
        await _scheduler.RunDueAsync(_time.UtcNow.AddHours(1));
        Assert.Empty(_executed);

        // Pending jobs were also removed from disk.
        var reloaded = new SchedulerService(_paths, _log, new SafetyGuard(), _time);
        reloaded.Load();
        Assert.Empty(reloaded.GetJobs());
        reloaded.Dispose();
    }

    [Fact]
    public async Task PendingJobs_PersistAcrossRestart_AndFireWhenDue()
    {
        var created = await _scheduler.ScheduleAsync(MakePlan("persisted", 30));
        var due = created.DueTimeUtc;
        _scheduler.Dispose();

        var remaining = new List<ActionPlan>();
        var restarted = new SchedulerService(_paths, _log, _safety, _time);
        try
        {
            restarted.Load();
            var loaded = Assert.Single(restarted.GetJobs());
            Assert.Equal("persisted", loaded.Summary);
            Assert.Equal(due, loaded.DueTimeUtc);
            restarted.AttachExecutor((plan, _) =>
            {
                remaining.Add(plan);
                return Task.FromResult(new PlanExecutionResult { Success = true });
            });

            await restarted.RunDueAsync(due.AddSeconds(-1));
            Assert.Empty(remaining);
            await restarted.RunDueAsync(due);
            var executed = Assert.Single(remaining);
            Assert.Equal("persisted", executed.Actions[0].Text);
            Assert.Empty(restarted.GetJobs());
        }
        finally
        {
            restarted.Dispose();
        }
    }

    [Fact]
    public async Task Reschedule_ChangesDueTime_AndRejectsInvalidInput()
    {
        var job = await _scheduler.ScheduleAsync(MakePlan("reschedule-me", 300));
        Assert.True(await _scheduler.RescheduleAsync(job.Id, 12));
        Assert.Equal(_time.UtcNow.AddSeconds(12), Assert.Single(_scheduler.GetJobs()).DueTimeUtc);

        await _scheduler.RunDueAsync(_time.UtcNow.AddSeconds(12));
        Assert.Single(_executed);

        Assert.False(await _scheduler.RescheduleAsync(job.Id, 10));
        Assert.False(await _scheduler.RescheduleAsync("missing", 10));
    }

    [Fact]
    public void ComputeDue_HandlesDelayAndAbsoluteTimes()
    {
        var now = new DateTimeOffset(2026, 1, 2, 10, 0, 0, TimeSpan.Zero);

        Assert.Equal(now.AddSeconds(15), SchedulerService.ComputeDue(new ScheduleSpec { DelaySeconds = 15 }, now));
        Assert.Equal(now, SchedulerService.ComputeDue(null, now));
        Assert.Equal(now, SchedulerService.ComputeDue(new ScheduleSpec(), now));

        var at = SchedulerService.ComputeDue(new ScheduleSpec { At = "2026-01-02T12:30:00+00:00" }, now);
        Assert.Equal(new DateTimeOffset(2026, 1, 2, 12, 30, 0, TimeSpan.Zero), at);

        // Past absolute times fire immediately.
        Assert.Equal(now, SchedulerService.ComputeDue(new ScheduleSpec { At = "2026-01-01T00:00:00+00:00" }, now));
    }

    public void Dispose()
    {
        try { _scheduler.Dispose(); } catch { }
        try { _safety.Dispose(); } catch { }
        try { _log.Dispose(); } catch { }
        try { Directory.Delete(_root, recursive: true); } catch { }
    }
}
