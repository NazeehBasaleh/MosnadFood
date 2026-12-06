using MosnadFood.Web.Services.Errors;

namespace MosnadFood.Web.Services.Notifications;

public sealed class SnackbarService : ISnackbarService, IDisposable
{
    public const int MaxVisibleItems = 3;
    private static readonly TimeSpan ExitTransitionDuration = TimeSpan.FromMilliseconds(180);

    private readonly TimeProvider _timeProvider;
    private readonly Lock _sync = new();
    private readonly List<SnackbarItem> _visible = [];
    private readonly Queue<SnackbarItem> _pending = new();
    private readonly Dictionary<Guid, TimerSet> _timers = [];
    private bool _disposed;

    public SnackbarService(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public IReadOnlyList<SnackbarItem> Items
    {
        get
        {
            lock (_sync)
            {
                return [.. _visible];
            }
        }
    }

    public int QueuedCount
    {
        get
        {
            lock (_sync)
            {
                return _pending.Count;
            }
        }
    }

    public event Action? Changed;

    public Guid Show(
        SnackbarSeverity severity,
        string message,
        string? title = null,
        SnackbarOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            throw new ArgumentException("Snackbar message cannot be empty.", nameof(message));
        }

        var normalizedMessage = message.Trim();
        var normalizedTitle = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
        var effectiveOptions = options ?? new SnackbarOptions();
        var deduplicationKey = string.IsNullOrWhiteSpace(effectiveOptions.DeduplicationKey)
            ? BuildDefaultKey(severity, normalizedTitle, normalizedMessage)
            : effectiveOptions.DeduplicationKey.Trim();

        var duration = ResolveDuration(severity, effectiveOptions.Duration);

        SnackbarItem created;
        lock (_sync)
        {
            if (_disposed)
            {
                return Guid.Empty;
            }

            var existingVisible = _visible.FirstOrDefault(x =>
                !x.IsClosing && string.Equals(x.DeduplicationKey, deduplicationKey, StringComparison.Ordinal));
            if (existingVisible is not null)
            {
                return existingVisible.Id;
            }

            var existingQueued = _pending.FirstOrDefault(x =>
                string.Equals(x.DeduplicationKey, deduplicationKey, StringComparison.Ordinal));
            if (existingQueued is not null)
            {
                return existingQueued.Id;
            }

            created = new SnackbarItem(
                Guid.NewGuid(),
                severity,
                normalizedMessage,
                normalizedTitle,
                _timeProvider.GetUtcNow(),
                duration,
                effectiveOptions.Dismissible,
                string.IsNullOrWhiteSpace(effectiveOptions.ActionText) ? null : effectiveOptions.ActionText.Trim(),
                effectiveOptions.OnActionAsync,
                deduplicationKey);

            if (_visible.Count < MaxVisibleItems)
            {
                _visible.Add(created);
                StartTimersUnsafe(created);
            }
            else
            {
                _pending.Enqueue(created);
            }
        }

        NotifyChanged();
        return created.Id;
    }

    public Guid ShowSuccess(string message, string? title = null, SnackbarOptions? options = null) =>
        Show(SnackbarSeverity.Success, message, title, options);

    public Guid ShowError(string message, string? title = null, SnackbarOptions? options = null) =>
        Show(SnackbarSeverity.Error, message, title, options);

    public Guid ShowWarning(string message, string? title = null, SnackbarOptions? options = null) =>
        Show(SnackbarSeverity.Warning, message, title, options);

    public Guid ShowInfo(string message, string? title = null, SnackbarOptions? options = null) =>
        Show(SnackbarSeverity.Info, message, title, options);

    public Guid ShowError(ApiError error, SnackbarOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(error);
        var severity = error.Category is ApiErrorCategory.RateLimited or ApiErrorCategory.Locked
            ? SnackbarSeverity.Warning
            : SnackbarSeverity.Error;

        return Show(severity, error.UserMessageAr, null, options);
    }

    public void BeginDismiss(Guid id)
    {
        var changed = false;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            var index = _visible.FindIndex(x => x.Id == id);
            if (index >= 0)
            {
                var item = _visible[index];
                if (!item.IsClosing)
                {
                    DisposeTimersUnsafe(id);
                    _visible[index] = item with { IsClosing = true };
                    var removeTimer = _timeProvider.CreateTimer(
                        state => RemoveAndPromote((Guid)state!),
                        id,
                        ExitTransitionDuration,
                        Timeout.InfiniteTimeSpan);
                    _timers[id] = new TimerSet(null, removeTimer);
                    changed = true;
                }
            }
            else
            {
                changed = RemoveFromQueueUnsafe(id);
            }
        }

        if (changed)
        {
            NotifyChanged();
        }
    }

    public void Dismiss(Guid id) => RemoveAndPromote(id);

    public void Clear()
    {
        var hadAny = false;
        lock (_sync)
        {
            if (_visible.Count == 0 && _pending.Count == 0)
            {
                return;
            }

            hadAny = true;
            foreach (var pair in _timers)
            {
                pair.Value.Dispose();
            }

            _timers.Clear();
            _visible.Clear();
            _pending.Clear();
        }

        if (hadAny)
        {
            NotifyChanged();
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (var pair in _timers)
            {
                pair.Value.Dispose();
            }

            _timers.Clear();
            _visible.Clear();
            _pending.Clear();
        }
    }

    public static TimeSpan GetDefaultDuration(SnackbarSeverity severity) => severity switch
    {
        SnackbarSeverity.Success => TimeSpan.FromMilliseconds(3800),
        SnackbarSeverity.Info => TimeSpan.FromMilliseconds(4200),
        SnackbarSeverity.Warning => TimeSpan.FromMilliseconds(5500),
        SnackbarSeverity.Error => TimeSpan.FromMilliseconds(6500),
        _ => TimeSpan.FromMilliseconds(4200)
    };

    private static TimeSpan ResolveDuration(SnackbarSeverity severity, TimeSpan? overrideDuration)
    {
        if (overrideDuration is null)
        {
            return GetDefaultDuration(severity);
        }

        return overrideDuration.Value < TimeSpan.Zero
            ? TimeSpan.Zero
            : overrideDuration.Value;
    }

    private static string BuildDefaultKey(SnackbarSeverity severity, string? title, string message) =>
        $"{(int)severity}:{title ?? string.Empty}:{message}";

    private void StartTimersUnsafe(SnackbarItem item)
    {
        if (item.Duration <= TimeSpan.Zero)
        {
            return;
        }

        ITimer? closeTimer = null;
        if (item.Duration > ExitTransitionDuration + ExitTransitionDuration)
        {
            closeTimer = _timeProvider.CreateTimer(
                state => MarkClosing((Guid)state!),
                item.Id,
                item.Duration - ExitTransitionDuration,
                Timeout.InfiniteTimeSpan);
        }

        var removeTimer = _timeProvider.CreateTimer(
            state => RemoveAndPromote((Guid)state!),
            item.Id,
            item.Duration,
            Timeout.InfiniteTimeSpan);

        _timers[item.Id] = new TimerSet(closeTimer, removeTimer);
    }

    private void MarkClosing(Guid id)
    {
        var changed = false;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            var index = _visible.FindIndex(x => x.Id == id);
            if (index >= 0 && !_visible[index].IsClosing)
            {
                _visible[index] = _visible[index] with { IsClosing = true };
                changed = true;
            }
        }

        if (changed)
        {
            NotifyChanged();
        }
    }

    private void RemoveAndPromote(Guid id)
    {
        var changed = false;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            DisposeTimersUnsafe(id);
            var removed = _visible.RemoveAll(x => x.Id == id);
            if (removed > 0)
            {
                changed = true;
                while (_visible.Count < MaxVisibleItems && _pending.TryDequeue(out var next))
                {
                    _visible.Add(next);
                    StartTimersUnsafe(next);
                }
            }
            else if (RemoveFromQueueUnsafe(id))
            {
                changed = true;
            }
        }

        if (changed)
        {
            NotifyChanged();
        }
    }

    private bool RemoveFromQueueUnsafe(Guid id)
    {
        if (_pending.Count == 0)
        {
            return false;
        }

        var remaining = new List<SnackbarItem>(_pending.Count);
        var removed = false;
        while (_pending.TryDequeue(out var entry))
        {
            if (entry.Id == id)
            {
                removed = true;
                continue;
            }

            remaining.Add(entry);
        }

        foreach (var entry in remaining)
        {
            _pending.Enqueue(entry);
        }

        return removed;
    }

    private void DisposeTimersUnsafe(Guid id)
    {
        if (_timers.Remove(id, out var set))
        {
            set.Dispose();
        }
    }

    private void NotifyChanged() => Changed?.Invoke();

    private sealed class TimerSet(ITimer? closeTimer, ITimer removeTimer) : IDisposable
    {
        public void Dispose()
        {
            closeTimer?.Dispose();
            removeTimer.Dispose();
        }
    }
}
