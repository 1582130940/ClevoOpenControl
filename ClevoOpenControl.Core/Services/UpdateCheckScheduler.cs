// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Services;

/// <summary>
/// Schedules automatic GitHub release checks according to the user's settings. The first check
/// runs shortly after startup, then at most once per configured interval (default 24 hours).
/// Failed checks back off for one hour without changing the last successful check time.
/// </summary>
public sealed class UpdateCheckScheduler : IDisposable
{
    private static readonly TimeSpan DefaultInitialDelay = TimeSpan.FromMilliseconds(TelemetryCadence.UpdateCheckInitialDelayMs);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(TelemetryCadence.UpdateCheckPollMs);
    private static readonly TimeSpan FailureRetryDelay = TimeSpan.FromMilliseconds(TelemetryCadence.UpdateCheckFailureMs);

    private readonly UpdateService _updates;
    private readonly SettingsService _settings;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Timer? _timer;
    private DateTimeOffset _notBeforeUtc = DateTimeOffset.MinValue;
    private int _started;
    private bool _disposed;

    public UpdateCheckScheduler(UpdateService updates, SettingsService settings)
    {
        _updates = updates;
        _settings = settings;
    }

    /// <summary>Raised after every completed check, on a background thread.</summary>
    public event EventHandler<UpdateCheckResult>? Checked;

    public UpdateCheckResult? LastResult { get; private set; }

    public static bool IsDue(AppSettings settings, DateTimeOffset now)
    {
        if (!settings.AutoUpdateCheck) return false;
        if (settings.LastUpdateCheckUtc == default) return true;
        int hours = SettingChoices.Contains(SettingChoices.UpdateCheckIntervalHours, settings.UpdateCheckIntervalHours)
            ? settings.UpdateCheckIntervalHours
            : AppSettings.DefaultUpdateCheckIntervalHours;
        return now - settings.LastUpdateCheckUtc >= TimeSpan.FromHours(hours);
    }

    public bool IsDueNow => !_disposed && DateTimeOffset.UtcNow >= _notBeforeUtc &&
                            IsDue(_settings.Current, DateTimeOffset.UtcNow);

    public void Start()
    {
        if (_disposed || Interlocked.Exchange(ref _started, 1) != 0) return;
        _timer = new Timer(_ => _ = TickAsync(), null, DefaultInitialDelay, PollInterval);
    }

    /// <summary>Requests a check soon, for example after auto-checks are enabled in Settings.</summary>
    public void Wake()
    {
        if (_disposed || _timer is null) return;
        _notBeforeUtc = DateTimeOffset.MinValue;
        try { _timer.Change(TimeSpan.FromMilliseconds(TelemetryCadence.UpdateCheckWakeDelayMs), PollInterval); } catch (ObjectDisposedException) { }
    }

    private async Task TickAsync()
    {
        if (!IsDueNow) return;
        try
        {
            await CheckAsync(manual: false).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Automatic update check failed", ex);
        }
    }

    /// <summary>
    /// Runs a check. Automatic callers only check when due; manual checks always contact the
    /// release feed. Successful checks update the persisted last-check time and known release.
    /// </summary>
    public async Task<UpdateCheckResult> CheckAsync(bool manual, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!manual && !IsDueNow)
            {
                return LastResult ?? new UpdateCheckResult
                {
                    Success = true,
                    CurrentVersion = AppEnvironment.VersionOnly,
                    HasRelease = true,
                };
            }

            var result = await _updates.CheckAsync(force: manual, cancellationToken).ConfigureAwait(false);
            LastResult = result;
            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (result.Success)
            {
                _notBeforeUtc = DateTimeOffset.MinValue;
                if (!_settings.Update(s =>
                {
                    s.LastUpdateCheckUtc = now;
                    if (result.UpdateAvailable && !string.IsNullOrWhiteSpace(result.LatestVersion))
                    {
                        s.LastKnownUpdateVersion = result.LatestVersion!;
                        s.LastKnownUpdateTitle = result.ReleaseTitle ?? string.Empty;
                        s.LastKnownUpdateUrl = result.ReleaseUrl ?? AppEnvironment.ReleaseUrl;
                    }
                    else
                    {
                        s.LastKnownUpdateVersion = string.Empty;
                        s.LastKnownUpdateTitle = string.Empty;
                        s.LastKnownUpdateUrl = string.Empty;
                    }
                })) _notBeforeUtc = now + FailureRetryDelay;
            }
            else
            {
                _notBeforeUtc = now + FailureRetryDelay;
            }
            Checked?.Invoke(this, result);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _timer?.Dispose(); } catch { }
        _timer = null;
    }
}
