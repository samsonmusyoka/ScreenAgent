using System.Text;
using ScreenAgent.Core.Abstractions;

namespace ScreenAgent.Core.Services;

/// <summary>
/// Continuous, configurable-interval auto-scroll. Pauses while the user is actively providing input and stops
/// when two consecutive scrolls produce no change in the screen state (end of page).
/// </summary>
public sealed class AutoScrollService : IDisposable
{
    private readonly InputService _input;
    private readonly IScreenStateProvider _screens;
    private readonly SafetyGuard _safety;
    private readonly SettingsService _settings;
    private readonly LogService _log;
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private Task? _task;
    private long _lastOwnScrollTick;

    public bool IsRunning { get; private set; }
    public event Action<string>? StatusChanged;

    public AutoScrollService(InputService input, IScreenStateProvider screens, SafetyGuard safety, SettingsService settings, LogService log)
    {
        _input = input;
        _screens = screens;
        _safety = safety;
        _settings = settings;
        _log = log;
    }

    public void Start()
    {
        lock (_gate)
        {
            if (IsRunning) return;
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            IsRunning = true;
            _lastOwnScrollTick = Environment.TickCount64;
            var token = _cts.Token;
            _task = Task.Run(() => LoopAsync(token));
        }
        StatusChanged?.Invoke("Auto-scroll: on");
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (!IsRunning) return;
            try { _cts?.Cancel(); } catch { }
        }
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        var previous = _screens.CachedState;
        var previousSignature = previous is null ? null : Signature(previous);
        var stable = 0;
        var scrolls = 0;
        var finalStatus = "Auto-scroll: off";
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (_safety.IsKilled)
                {
                    finalStatus = "Auto-scroll: stopped by kill switch";
                    break;
                }

                var idleMs = GetIdleMilliseconds();
                var sinceOwn = Environment.TickCount64 - _lastOwnScrollTick;
                if (idleMs < 1200 && sinceOwn > 1200)
                {
                    StatusChanged?.Invoke("Auto-scroll: paused (keyboard/mouse input detected)");
                    await Task.Delay(400, ct).ConfigureAwait(false);
                    continue;
                }

                _input.Scroll("down", 800);
                _lastOwnScrollTick = Environment.TickCount64;
                scrolls++;
                StatusChanged?.Invoke($"Auto-scroll: on ({scrolls} scroll{scrolls.SingleWord()})");

                var interval = Math.Clamp(_settings.Current.AutoScrollIntervalMs, 500, 60000);
                await Task.Delay(interval, ct).ConfigureAwait(false);

                ScreenAgent.Core.Models.ScreenState state;
                try { state = await _screens.GetFreshStateAsync(ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { throw; }
                catch { continue; }

                var signature = Signature(state);
                if (previousSignature is not null && signature == previousSignature) stable++;
                else stable = 0;
                previousSignature = signature;

                if (stable >= 2)
                {
                    finalStatus = "Auto-scroll: reached the end of the page";
                    break;
                }
                if (scrolls >= 300)
                {
                    finalStatus = "Auto-scroll: safety limit of 300 scrolls reached";
                    break;
                }
            }
        }
        catch (OperationCanceledException) { finalStatus = "Auto-scroll: off"; }
        catch (Exception ex)
        {
            finalStatus = "Auto-scroll: stopped (" + ex.Message + ")";
            _log.Warn("Auto-scroll stopped: " + ex.Message, "autoscroll");
        }
        finally
        {
            lock (_gate)
            {
                IsRunning = false;
            }
            StatusChanged?.Invoke(finalStatus);
        }
    }

    private static string Signature(ScreenAgent.Core.Models.ScreenState state)
    {
        var sb = new StringBuilder();
        sb.Append(state.ActiveWindow.Title).Append('|').Append(state.Url).Append('|').Append(state.AllText.Length).Append('|');
        var text = state.AllText;
        if (text.Length > 0)
        {
            sb.Append(text[..Math.Min(120, text.Length)]);
            if (text.Length > 160) sb.Append(text[^120..]);
        }
        return sb.ToString();
    }

    private static int GetIdleMilliseconds()
    {
        try
        {
            var info = new NativeMethods.LASTINPUTINFO { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.LASTINPUTINFO>() };
            if (!NativeMethods.GetLastInputInfo(ref info)) return int.MaxValue;
            var now = NativeMethods.GetTickCount();
            return unchecked((int)(now - info.dwTime));
        }
        catch
        {
            return int.MaxValue;
        }
    }

    public void Dispose()
    {
        Stop();
        try { _task?.Wait(1000); } catch { }
        _cts?.Dispose();
    }
}

internal static class AutoScrollTextExtensions
{
    public static string SingleWord(this int count) => count == 1 ? string.Empty : "s";
}
