using System.Diagnostics;
using System.Drawing;
using System.Text;
using ScreenAgent.Core.Abstractions;
using ScreenAgent.Core.Models;

namespace ScreenAgent.Core.Services;

/// <summary>
/// Owns the capture pipeline: GDI frame -> Windows OCR -> UI Automation merge -> ScreenState.
/// Also drives the throttled continuous capture loop shown in the "Live Screen" tab.
/// </summary>
public sealed class ScreenReaderService : IScreenStateProvider, IDisposable
{
    private readonly CaptureService _capture;
    private readonly OcrService _ocr;
    private readonly UiAutomationService _uia;
    private readonly LogService _log;
    private readonly SettingsService _settings;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _historyGate = new();
    private readonly Queue<ScreenState> _history = new();
    private readonly object _loopGate = new();

    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private DateTimeOffset _lastOcrWarningLog;
    private ScreenState? _cachedState;

    public ScreenState? CachedState => Volatile.Read(ref _cachedState);
    public bool IsContinuous => _loopTask is { IsCompleted: false };
    public event Action<CaptureSnapshot>? FrameReady;
    public event Action<string>? CaptureError;

    public ScreenReaderService(CaptureService capture, OcrService ocr, UiAutomationService uia, LogService log, SettingsService settings)
    {
        _capture = capture;
        _ocr = ocr;
        _uia = uia;
        _log = log;
        _settings = settings;
    }

    public ScreenState? GetCachedOrNull() => CachedState;

    public IReadOnlyList<ScreenState> GetRecentHistory(TimeSpan window)
    {
        var cutoff = DateTimeOffset.UtcNow - window;
        lock (_historyGate) return _history.Where(s => s.CapturedAtUtc >= cutoff).ToList();
    }

    public async Task<CaptureSnapshot> CaptureAsync(CancellationToken ct = default, RegionSpec? region = null)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            var virtualBounds = _capture.GetVirtualScreenBounds();
            var regionRect = ResolveRegion(region);
            var effectiveBounds = regionRect is { } r
                ? new RectD(r.X, r.Y, r.Width, r.Height)
                : new RectD(virtualBounds.X, virtualBounds.Y, virtualBounds.Width, virtualBounds.Height);

            UiaSnapshot uia;
            try { uia = await Task.Run(() => _uia.Snapshot(), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _log.Warn("UI Automation snapshot failed: " + ex.Message, "capture");
                uia = new UiaSnapshot();
            }

            ct.ThrowIfCancellationRequested();
            Bitmap bitmap;
            Rectangle captureRect;
            try
            {
                captureRect = regionRect ?? virtualBounds;
                bitmap = _capture.CaptureBitmap(captureRect);
            }
            catch (Exception ex)
            {
                _log.Error("Screen capture failed: " + ex.Message, "capture");
                throw new InvalidOperationException("Screen capture failed: " + ex.Message, ex);
            }

            var warnings = new List<string>();
            OcrResultData ocr;
            try
            {
                ocr = await _ocr.RecognizeAsync(bitmap, effectiveBounds, _settings.Current.OcrLanguage, 1600, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                bitmap.Dispose();
                throw;
            }
            catch (Exception ex)
            {
                ocr = new OcrResultData();
                warnings.Add("OCR failed: " + ex.Message);
                LogOcrWarningOnce(ex.Message);
            }

            if (!string.IsNullOrWhiteSpace(_ocr.LastWarning) && !warnings.Contains(_ocr.LastWarning))
            {
                warnings.Add(_ocr.LastWarning);
                LogOcrWarningOnce(_ocr.LastWarning);
            }

            // If UIA could not describe the active window, fall back to Win32 foreground info.
            if (string.IsNullOrWhiteSpace(uia.ActiveWindow.Title))
                uia.ActiveWindow = GetForegroundFallback();

            var elements = uia.Elements;
            if (regionRect is { } reg)
            {
                var regionBounds = new RectD(reg.X, reg.Y, reg.Width, reg.Height);
                elements = elements.Where(e => e.Bounds.Intersects(regionBounds)).ToList();
            }

            var visibleText = BuildVisibleText(uia.VisibleText, ocr.Text, uia.Elements, 20000);
            var state = new ScreenState
            {
                CapturedAtUtc = DateTimeOffset.UtcNow,
                ActiveWindow = uia.ActiveWindow,
                Url = uia.Url ?? string.Empty,
                VisibleText = visibleText,
                OcrText = ocr.Text,
                OcrLines = ocr.Lines,
                InteractiveElements = elements,
                FocusedElement = uia.FocusedElement,
                ScreenBounds = effectiveBounds,
                Warnings = warnings
            };

            Volatile.Write(ref _cachedState, state);
            AddHistory(state);
            return new CaptureSnapshot { State = state, Frame = bitmap };
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ScreenState> GetFreshStateAsync(CancellationToken ct = default, RegionSpec? region = null)
    {
        var snapshot = await CaptureAsync(ct, region).ConfigureAwait(false);
        snapshot.Frame?.Dispose();
        snapshot.Frame = null;
        return snapshot.State;
    }

    public async Task<byte[]> CaptureJpegAsync(CancellationToken ct = default, int maxWidth = 1280)
    {
        var snapshot = await CaptureAsync(ct).ConfigureAwait(false);
        try
        {
            if (snapshot.Frame is null) throw new InvalidOperationException("No frame was captured.");
            return _capture.EncodeJpeg(snapshot.Frame, maxWidth, 75);
        }
        finally
        {
            snapshot.Frame?.Dispose();
            snapshot.Frame = null;
        }
    }

    public void StartContinuous()
    {
        lock (_loopGate)
        {
            if (_loopTask is { IsCompleted: false }) return;
            _loopCts?.Dispose();
            _loopCts = new CancellationTokenSource();
            var token = _loopCts.Token;
            _loopTask = Task.Run(() => ContinuousLoopAsync(token), token);
        }
    }

    public void StopContinuous()
    {
        lock (_loopGate)
        {
            if (_loopCts is null) return;
            try { _loopCts.Cancel(); } catch { }
        }
    }

    private async Task ContinuousLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var snapshot = await CaptureAsync(ct).ConfigureAwait(false);
                try
                {
                    if (snapshot.Frame is not null)
                    {
                        snapshot.Thumbnail = _capture.ToThumbnail(snapshot.Frame, 720);
                        snapshot.Jpeg = _capture.EncodeJpeg(snapshot.Frame, 960, 60);
                        FrameReady?.Invoke(snapshot);
                    }
                }
                finally
                {
                    snapshot.Frame?.Dispose();
                    snapshot.Frame = null;
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                CaptureError?.Invoke(ex.Message);
                _log.Warn("Capture loop error: " + ex.Message, "capture");
            }

            try
            {
                var seconds = Math.Clamp(_settings.Current.CaptureIntervalSeconds, 0.5, 60.0);
                await Task.Delay(TimeSpan.FromSeconds(seconds), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
        }
    }

    private static string BuildVisibleText(string uiaText, string ocrText, List<InteractiveElement> elements, int maxChars)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(uiaText)) sb.AppendLine(uiaText.Trim());
        if (!string.IsNullOrWhiteSpace(ocrText))
        {
            var existing = sb.ToString();
            foreach (var line in ocrText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (line.Length < 2) continue;
                if (existing.Contains(line, StringComparison.OrdinalIgnoreCase)) continue;
                if (sb.Length + line.Length > maxChars) break;
                sb.AppendLine(line);
            }
        }

        if (sb.Length == 0 && elements.Count > 0)
        {
            foreach (var e in elements.Where(e => !string.IsNullOrWhiteSpace(e.Name)).Take(80))
            {
                if (sb.Length + e.Name.Length > maxChars) break;
                sb.AppendLine(e.Name);
            }
        }

        var text = sb.ToString().Trim();
        return text.Length <= maxChars ? text : text[..maxChars];
    }

    private void AddHistory(ScreenState state)
    {
        lock (_historyGate)
        {
            _history.Enqueue(state);
            var cutoff = state.CapturedAtUtc - TimeSpan.FromSeconds(30);
            while (_history.Count > 0 && _history.Peek().CapturedAtUtc < cutoff) _history.Dequeue();
            while (_history.Count > 40) _history.Dequeue();
        }
    }

    private Rectangle? ResolveRegion(RegionSpec? region)
    {
        if (region is null) return null;
        var virtualBounds = _capture.GetVirtualScreenBounds();
        Rectangle rect;
        if (!string.IsNullOrWhiteSpace(region.Window) && region.Window.StartsWith("focus", StringComparison.OrdinalIgnoreCase))
        {
            var hwnd = NativeMethods.GetForegroundWindow();
            if (hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(hwnd, out var wr)) return null;
            rect = Rectangle.FromLTRB(wr.Left, wr.Top, wr.Right, wr.Bottom);
        }
        else
        {
            if (region.W <= 0 || region.H <= 0) return null;
            rect = new Rectangle(region.X, region.Y, region.W, region.H);
        }

        rect.Intersect(virtualBounds);
        return rect.Width > 0 && rect.Height > 0 ? rect : null;
    }

    private static ActiveWindowInfo GetForegroundFallback()
    {
        var info = new ActiveWindowInfo();
        var hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return info;
        info.Handle = hwnd.ToInt64();
        var sb = new StringBuilder(512);
        NativeMethods.GetWindowText(hwnd, sb, sb.Capacity);
        info.Title = sb.ToString();
        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        try { info.Process = Process.GetProcessById((int)pid).ProcessName; } catch { }
        if (NativeMethods.GetWindowRect(hwnd, out var r))
            info.Bounds = new RectD(r.Left, r.Top, r.Width, r.Height);
        return info;
    }

    private void LogOcrWarningOnce(string warning)
    {
        var now = DateTimeOffset.UtcNow;
        if (now - _lastOcrWarningLog < TimeSpan.FromMinutes(1)) return;
        _lastOcrWarningLog = now;
        _log.Warn(warning, "ocr");
    }

    public void Dispose()
    {
        StopContinuous();
        try { _loopTask?.Wait(1000); } catch { }
        _loopCts?.Dispose();
        _gate.Dispose();
    }
}
