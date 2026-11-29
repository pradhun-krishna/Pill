using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Threading;

namespace NotchWin.Services;

public sealed class ReminderItem
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Text { get; set; } = "";
    public DateTime DueAt { get; set; } = DateTime.Now.AddMinutes(15);
    public bool Completed { get; set; }
    public bool Fired { get; set; }
    public DateTime CreatedAt { get; init; } = DateTime.Now;
}

/// <summary>
/// Focus / Pomodoro timer + Timed Reminders with exact-time scheduling and local JSON persistence.
/// Focus timer only ticks while running; Reminder timer sleeps until the next due time (0% idle CPU).
/// </summary>
public sealed class FocusNotesService : IDisposable
{
    private static readonly string RemindersPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Pill", "reminders.json");

    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _reminderTimer;
    private readonly List<ReminderItem> _reminders = new();
    private DateTime _deadlineUtc;

    public int PresetMinutes { get; private set; } = 25;
    public TimeSpan Duration { get; private set; } = TimeSpan.FromMinutes(25);
    public TimeSpan Remaining { get; private set; } = TimeSpan.FromMinutes(25);
    public bool IsRunning { get; private set; }
    public bool IsFinished { get; private set; }
    public double Progress => Duration.TotalSeconds > 0 ? Math.Clamp(1.0 - Remaining.TotalSeconds / Duration.TotalSeconds, 0, 1) : 0;

    public IReadOnlyList<ReminderItem> Reminders => _reminders;

    public event Action? TimerChanged;
    public event Action? TimerCompleted;
    public event Action? RemindersChanged;
    public event Action<ReminderItem>? ReminderTriggered;

    public FocusNotesService(Dispatcher dispatcher)
    {
        _timer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _timer.Tick += OnTick;

        _reminderTimer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher);
        _reminderTimer.Tick += OnReminderTimerTick;

        LoadReminders();
        ScheduleNextReminder(allowImmediateTrigger: false);
    }

    public void SelectPreset(int minutes)
    {
        PresetMinutes = Math.Clamp(minutes, 1, 180);
        IsRunning = false;
        IsFinished = false;
        _timer.Stop();
        Duration = TimeSpan.FromMinutes(PresetMinutes);
        Remaining = Duration;
        TimerChanged?.Invoke();
    }

    public void AdjustMinutes(int delta)
    {
        int next = Math.Clamp(PresetMinutes + delta, 5, 120);
        SelectPreset(next);
    }

    public void ToggleStartPause()
    {
        if (IsRunning)
        {
            Remaining = MaxZero(_deadlineUtc - DateTime.UtcNow);
            IsRunning = false;
            _timer.Stop();
        }
        else
        {
            if (Remaining.TotalSeconds <= 1 || IsFinished)
            {
                Duration = TimeSpan.FromMinutes(PresetMinutes);
                Remaining = Duration;
                IsFinished = false;
            }
            _deadlineUtc = DateTime.UtcNow + Remaining;
            IsRunning = true;
            _timer.Start();
        }
        TimerChanged?.Invoke();
    }

    public void Reset()
    {
        IsRunning = false;
        IsFinished = false;
        _timer.Stop();
        Duration = TimeSpan.FromMinutes(PresetMinutes);
        Remaining = Duration;
        TimerChanged?.Invoke();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        Remaining = MaxZero(_deadlineUtc - DateTime.UtcNow);
        if (Remaining <= TimeSpan.Zero)
        {
            IsRunning = false;
            IsFinished = true;
            _timer.Stop();
            TimerChanged?.Invoke();
            TimerCompleted?.Invoke();
            return;
        }
        TimerChanged?.Invoke();
    }

    private static TimeSpan MaxZero(TimeSpan ts) => ts < TimeSpan.Zero ? TimeSpan.Zero : ts;

    public void AddReminder(string text, DateTime dueAt)
    {
        string clean = text.Trim();
        if (string.IsNullOrEmpty(clean)) return;

        var item = new ReminderItem
        {
            Text = clean,
            DueAt = dueAt,
            Completed = false,
            Fired = false
        };
        _reminders.Add(item);
        SortReminders();
        SaveReminders();
        ScheduleNextReminder(allowImmediateTrigger: true);
        RemindersChanged?.Invoke();
    }

    public void SnoozeReminder(string id, int minutes = 5)
    {
        var r = _reminders.FirstOrDefault(x => x.Id == id);
        if (r == null) return;
        r.DueAt = DateTime.Now.AddMinutes(Math.Max(1, minutes));
        r.Completed = false;
        r.Fired = false;
        SortReminders();
        SaveReminders();
        ScheduleNextReminder(allowImmediateTrigger: false);
        RemindersChanged?.Invoke();
    }

    public void ToggleReminder(string id)
    {
        var r = _reminders.FirstOrDefault(x => x.Id == id);
        if (r == null) return;
        r.Completed = !r.Completed;
        if (r.Completed) r.Fired = true;
        else if (r.DueAt > DateTime.Now) r.Fired = false;
        SortReminders();
        SaveReminders();
        ScheduleNextReminder(allowImmediateTrigger: false);
        RemindersChanged?.Invoke();
    }

    public void DeleteReminder(string id)
    {
        if (_reminders.RemoveAll(x => x.Id == id) > 0)
        {
            SaveReminders();
            ScheduleNextReminder(allowImmediateTrigger: false);
            RemindersChanged?.Invoke();
        }
    }

    /// <summary>
    /// Parses relative offsets (+10m, 1h, 30s), 12h/24h times (7:30 pm, 19:30, 7pm), or date+time.
    /// </summary>
    public static bool TryParseTimeInput(string? raw, out DateTime dueAt)
    {
        dueAt = DateTime.Now.AddMinutes(15);
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string s = raw.Trim();
        DateTime now = DateTime.Now;

        var rel = Regex.Match(s, @"^\+?\s*(\d+(?:\.\d+)?)\s*(s|sec|secs|second|seconds|m|min|mins|minute|minutes|h|hr|hrs|hour|hours)$", RegexOptions.IgnoreCase);
        if (rel.Success && double.TryParse(rel.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double amt) && amt > 0)
        {
            string unit = rel.Groups[2].Value.ToLowerInvariant();
            dueAt = unit[0] switch
            {
                's' => now.AddSeconds(amt),
                'h' => now.AddHours(amt),
                _ => now.AddMinutes(amt)
            };
            return true;
        }

        bool hasMeridiem = Regex.IsMatch(s, @"\b(am|pm)\b|(?<=\d)(am|pm)$", RegexOptions.IgnoreCase);
        string[] formats =
        {
            "h:mm tt", "h:mmtt", "h tt", "htt", "h:mm:ss tt", "h:mm:sstt",
            "H:mm", "HH:mm", "H:mm:ss", "HH:mm:ss", "H"
        };

        if (DateTime.TryParseExact(s, formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var parsedTime) ||
            DateTime.TryParseExact(s, formats, CultureInfo.CurrentCulture, DateTimeStyles.AllowWhiteSpaces, out parsedTime))
        {
            DateTime candidate = now.Date + parsedTime.TimeOfDay;
            if (!hasMeridiem && candidate <= now && parsedTime.Hour is >= 1 and <= 11)
            {
                DateTime pmCandidate = candidate.AddHours(12);
                if (pmCandidate > now)
                {
                    dueAt = pmCandidate;
                    return true;
                }
            }
            if (candidate <= now) candidate = candidate.AddDays(1);
            dueAt = candidate;
            return true;
        }

        if (DateTime.TryParse(s, CultureInfo.CurrentCulture, DateTimeStyles.AllowWhiteSpaces, out var general))
        {
            if (general <= now && general.Date == now.Date) general = general.AddDays(1);
            dueAt = general;
            return true;
        }

        return false;
    }

    private void OnReminderTimerTick(object? sender, EventArgs e)
    {
        _reminderTimer.Stop();
        ScheduleNextReminder(allowImmediateTrigger: true);
    }

    private void ScheduleNextReminder(bool allowImmediateTrigger)
    {
        _reminderTimer.Stop();
        DateTime now = DateTime.Now;
        bool changed = false;

        if (allowImmediateTrigger)
        {
            var due = _reminders.Where(r => !r.Completed && !r.Fired && r.DueAt <= now).ToList();
            foreach (var r in due)
            {
                r.Fired = true;
                changed = true;
                ReminderTriggered?.Invoke(r);
            }
        }
        else
        {
            // On startup: trigger recently-due reminders (within 3 mins), mark older ones fired so they show as overdue.
            foreach (var r in _reminders.Where(r => !r.Completed && !r.Fired && r.DueAt <= now))
            {
                r.Fired = true;
                changed = true;
                if ((now - r.DueAt).TotalMinutes <= 3)
                    ReminderTriggered?.Invoke(r);
            }
        }

        if (changed)
        {
            SaveReminders();
            RemindersChanged?.Invoke();
        }

        var next = _reminders
            .Where(r => !r.Completed && !r.Fired && r.DueAt > now)
            .OrderBy(r => r.DueAt)
            .FirstOrDefault();

        if (next == null) return;

        TimeSpan wait = next.DueAt - now;
        // Cap sleep at 15s to remain resilient to system sleep/wake while firing down to exact millisecond when close.
        TimeSpan interval = wait > TimeSpan.FromSeconds(15)
            ? TimeSpan.FromSeconds(15)
            : wait + TimeSpan.FromMilliseconds(25);
        if (interval < TimeSpan.FromMilliseconds(50)) interval = TimeSpan.FromMilliseconds(50);

        _reminderTimer.Interval = interval;
        _reminderTimer.Start();
    }

    private void SortReminders()
    {
        _reminders.Sort((a, b) =>
        {
            int c = a.Completed.CompareTo(b.Completed);
            if (c != 0) return c;
            return a.DueAt.CompareTo(b.DueAt);
        });
    }

    private void SaveReminders()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(RemindersPath)!);
            File.WriteAllText(RemindersPath, JsonSerializer.Serialize(_reminders));
        }
        catch { }
    }

    private void LoadReminders()
    {
        try
        {
            if (!File.Exists(RemindersPath)) return;
            var loaded = JsonSerializer.Deserialize<List<ReminderItem>>(File.ReadAllText(RemindersPath));
            if (loaded != null)
            {
                _reminders.AddRange(loaded);
                SortReminders();
            }
        }
        catch { }
    }

    public void Dispose()
    {
        _timer.Stop();
        _reminderTimer.Stop();
    }
}