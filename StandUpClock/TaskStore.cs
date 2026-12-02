using System.Text.Json.Serialization;

namespace StandUpClock;

internal enum TaskKind
{
    Today,
    LongTerm,
}

internal enum DesktopWidgetStyle
{
    MinimalText,
    FrostedGlass,
}

internal enum DesktopWidgetLayer
{
    DesktopBottom,
    AlwaysOnTop,
}

internal sealed class TaskItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Title { get; set; } = "";
    public bool IsCompleted { get; set; }
    public DateTime? CompletedAt { get; set; }
    public TaskKind Kind { get; set; } = TaskKind.Today;

    /// <summary>yyyy-MM-dd. For Today tasks: scheduled date. For LongTerm tasks: start date.</summary>
    public string ScheduledDate { get; set; } = DateTime.Today.ToString("yyyy-MM-dd");

    /// <summary>Original date if auto-carried over from an earlier day.</summary>
    public string? OriginalDate { get; set; }

    /// <summary>yyyy-MM-dd. For LongTerm tasks: target/due date.</summary>
    public string? DueDate { get; set; }

    /// <summary>Whether a LongTerm (or future scheduled) task is pinned to the desktop widget.</summary>
    public bool PinToDesktop { get; set; }

    public int SortOrder { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    [JsonIgnore]
    public bool IsCarriedOver =>
        Kind == TaskKind.Today &&
        !string.IsNullOrEmpty(OriginalDate) &&
        OriginalDate != ScheduledDate;

    public bool CoversDate(DateTime date)
    {
        string d = date.ToString("yyyy-MM-dd");
        if (Kind == TaskKind.Today)
            return string.Equals(ScheduledDate, d, StringComparison.Ordinal);

        string start = string.IsNullOrEmpty(ScheduledDate) ? d : ScheduledDate;
        string end = string.IsNullOrEmpty(DueDate) ? start : DueDate;
        return string.CompareOrdinal(d, start) >= 0 && string.CompareOrdinal(d, end) <= 0;
    }

    public int? DaysRemaining(DateTime today)
    {
        string? target = Kind == TaskKind.LongTerm ? DueDate : ScheduledDate;
        if (string.IsNullOrEmpty(target) || !DateTime.TryParse(target, out var dt))
            return null;
        return (dt.Date - today.Date).Days;
    }
}

internal sealed class TaskData
{
    public const string FileName = "tasks.json";
    public List<TaskItem> Items { get; set; } = new();
    public string LastRolloverDate { get; set; } = "";
}

/// <summary>Persistent store for today's tasks and long-term calendar tasks with automatic rollover.</summary>
internal sealed class TaskStore
{
    private readonly AppSettings _settings;
    private TaskData _data;

    public event Action? TasksChanged;

    public TaskStore(AppSettings settings)
    {
        _settings = settings;
        _data = Storage.Load<TaskData>(TaskData.FileName);
        _data.Items ??= new List<TaskItem>();
        EnsureDateRollover(notify: false);
    }

    public static string DateKey(DateTime date) => date.ToString("yyyy-MM-dd");

    public bool EnsureDateRollover(bool notify = true)
    {
        string today = DateKey(DateTime.Today);
        if (_data.LastRolloverDate == today) return false;

        bool changed = false;
        if (_settings.DesktopTasks.AutoCarryOver)
        {
            foreach (var item in _data.Items)
            {
                if (item.Kind == TaskKind.Today &&
                    !item.IsCompleted &&
                    !string.IsNullOrEmpty(item.ScheduledDate) &&
                    string.CompareOrdinal(item.ScheduledDate, today) < 0)
                {
                    item.OriginalDate ??= item.ScheduledDate;
                    item.ScheduledDate = today;
                    changed = true;
                }
            }
        }

        _data.LastRolloverDate = today;
        Save();
        if (notify && changed)
            TasksChanged?.Invoke();
        return changed;
    }

    public List<TaskItem> GetTodayTasks(bool? sinkCompleted = null)
    {
        EnsureDateRollover(notify: false);
        string today = DateKey(DateTime.Today);
        bool sink = sinkCompleted ?? _settings.DesktopTasks.SinkCompletedToBottom;

        var list = _data.Items
            .Where(t => t.Kind == TaskKind.Today && t.ScheduledDate == today)
            .ToList();

        return SortItems(list, sink);
    }

    public List<TaskItem> GetPinnedDesktopLongTermTasks(bool? sinkCompleted = null)
    {
        EnsureDateRollover(notify: false);
        string today = DateKey(DateTime.Today);
        bool sink = sinkCompleted ?? _settings.DesktopTasks.SinkCompletedToBottom;

        // Show pinned LongTerm tasks, plus any pinned future single-day tasks
        var list = _data.Items
            .Where(t =>
                t.PinToDesktop &&
                (t.Kind == TaskKind.LongTerm ||
                 (t.Kind == TaskKind.Today && string.CompareOrdinal(t.ScheduledDate, today) > 0)) &&
                (!t.IsCompleted || (t.CompletedAt.HasValue && DateKey(t.CompletedAt.Value) == today)))
            .ToList();

        return SortItems(list, sink);
    }

    public List<TaskItem> GetTasksForDate(DateTime date)
    {
        EnsureDateRollover(notify: false);
        var list = _data.Items
            .Where(t => t.CoversDate(date))
            .OrderBy(t => t.Kind == TaskKind.Today ? 0 : 1)
            .ThenBy(t => t.IsCompleted ? 1 : 0)
            .ThenBy(t => t.SortOrder)
            .ThenBy(t => t.CreatedAt)
            .ToList();
        return list;
    }

    public List<TaskItem> GetAllLongTermTasks()
    {
        EnsureDateRollover(notify: false);
        return _data.Items
            .Where(t => t.Kind == TaskKind.LongTerm)
            .OrderBy(t => t.IsCompleted ? 1 : 0)
            .ThenBy(t => t.DueDate ?? "9999-12-31", StringComparer.Ordinal)
            .ThenBy(t => t.SortOrder)
            .ToList();
    }

    public (int Pending, int Completed, bool HasLongTerm) GetDateSummary(DateTime date)
    {
        int pending = 0, completed = 0;
        bool hasLongTerm = false;
        foreach (var t in _data.Items)
        {
            if (!t.CoversDate(date)) continue;
            if (t.Kind == TaskKind.LongTerm) hasLongTerm = true;
            if (t.IsCompleted) completed++;
            else pending++;
        }
        return (pending, completed, hasLongTerm);
    }

    public TaskItem AddTodayTask(string title, DateTime? date = null, bool pinToDesktop = false)
    {
        EnsureDateRollover(notify: false);
        string d = DateKey(date ?? DateTime.Today);
        int nextOrder = _data.Items.Count == 0 ? 0 : _data.Items.Max(x => x.SortOrder) + 1;
        var item = new TaskItem
        {
            Title = title.Trim(),
            Kind = TaskKind.Today,
            ScheduledDate = d,
            PinToDesktop = pinToDesktop,
            SortOrder = nextOrder,
            CreatedAt = DateTime.Now,
        };
        _data.Items.Add(item);
        SaveAndNotify();
        return item;
    }

    public TaskItem AddLongTermTask(string title, DateTime startDate, DateTime dueDate, bool pinToDesktop)
    {
        EnsureDateRollover(notify: false);
        if (dueDate < startDate) (startDate, dueDate) = (dueDate, startDate);
        int nextOrder = _data.Items.Count == 0 ? 0 : _data.Items.Max(x => x.SortOrder) + 1;
        var item = new TaskItem
        {
            Title = title.Trim(),
            Kind = TaskKind.LongTerm,
            ScheduledDate = DateKey(startDate),
            DueDate = DateKey(dueDate),
            PinToDesktop = pinToDesktop,
            SortOrder = nextOrder,
            CreatedAt = DateTime.Now,
        };
        _data.Items.Add(item);
        SaveAndNotify();
        return item;
    }

    public void SetCompleted(string id, bool completed)
    {
        var item = _data.Items.FirstOrDefault(x => x.Id == id);
        if (item == null) return;
        item.IsCompleted = completed;
        item.CompletedAt = completed ? DateTime.Now : null;
        SaveAndNotify();
    }

    public void TogglePin(string id)
    {
        var item = _data.Items.FirstOrDefault(x => x.Id == id);
        if (item == null) return;
        item.PinToDesktop = !item.PinToDesktop;
        SaveAndNotify();
    }

    public void UpdateTitle(string id, string newTitle)
    {
        var item = _data.Items.FirstOrDefault(x => x.Id == id);
        if (item == null || string.IsNullOrWhiteSpace(newTitle)) return;
        item.Title = newTitle.Trim();
        SaveAndNotify();
    }

    public void Delete(string id)
    {
        if (_data.Items.RemoveAll(x => x.Id == id) > 0)
            SaveAndNotify();
    }

    public void MoveOrder(string id, int delta, List<TaskItem> currentList)
    {
        int idx = currentList.FindIndex(x => x.Id == id);
        int target = idx + delta;
        if (idx < 0 || target < 0 || target >= currentList.Count) return;

        // Normalize sort orders in currentList then swap
        for (int i = 0; i < currentList.Count; i++)
            currentList[i].SortOrder = i;

        (currentList[idx].SortOrder, currentList[target].SortOrder) =
            (currentList[target].SortOrder, currentList[idx].SortOrder);

        SaveAndNotify();
    }

    public void NotifyExternalChange() => TasksChanged?.Invoke();

    private static List<TaskItem> SortItems(List<TaskItem> items, bool sinkCompleted)
    {
        if (sinkCompleted)
        {
            return items
                .OrderBy(t => t.IsCompleted ? 1 : 0)
                .ThenBy(t => t.IsCompleted ? (t.CompletedAt ?? DateTime.MaxValue) : DateTime.MinValue)
                .ThenBy(t => t.SortOrder)
                .ThenBy(t => t.CreatedAt)
                .ToList();
        }
        return items
            .OrderBy(t => t.SortOrder)
            .ThenBy(t => t.CreatedAt)
            .ToList();
    }

    private void Save() => Storage.Save(TaskData.FileName, _data);

    private void SaveAndNotify()
    {
        Save();
        TasksChanged?.Invoke();
    }
}
