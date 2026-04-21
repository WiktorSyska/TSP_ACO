namespace TSP.Master;

public class WorkerInfo
{
    public string WorkerId { get; set; } = "";
    public string Address { get; set; } = "";
    public int Port { get; set; }
    public int CpuCores { get; set; }

    /// <summary>
    /// Czy Worker jest aktywny (bierze udział w kolejnych rundach).
    /// UI może to przełączać — wyłączeni są pomijani przy dystrybucji zadań,
    /// ale nadal figurują na liście.
    /// </summary>
    public bool IsEnabled { get; set; } = true;
}

public class WorkerManager
{
    private readonly List<WorkerInfo> _workers = new();
    private readonly object _lock = new();

    public event Action? WorkerListChanged;

    public void Register(WorkerInfo worker)
    {
        lock (_lock)
        {
            // Jeśli Worker o tym ID już istnieje, aktualizuj go w miejscu
            // (zachowuje IsEnabled i odwołania z wrapperów UI).
            var existing = _workers.FirstOrDefault(w => w.WorkerId == worker.WorkerId);
            if (existing != null)
            {
                existing.Address = worker.Address;
                existing.Port = worker.Port;
                existing.CpuCores = worker.CpuCores;
                // IsEnabled zostaje bez zmian
            }
            else
            {
                _workers.Add(worker);
            }
        }
        WorkerListChanged?.Invoke();
    }

    public List<WorkerInfo> GetAll()
    {
        lock (_lock) return _workers.ToList();
    }

    /// <summary>Tylko aktywni Workerzy (IsEnabled == true).</summary>
    public List<WorkerInfo> GetEnabled()
    {
        lock (_lock) return _workers.Where(w => w.IsEnabled).ToList();
    }

    public void SetEnabled(string workerId, bool enabled)
    {
        lock (_lock)
        {
            var w = _workers.FirstOrDefault(x => x.WorkerId == workerId);
            if (w != null) w.IsEnabled = enabled;
        }
        WorkerListChanged?.Invoke();
    }

    public int Count
    {
        get { lock (_lock) return _workers.Count; }
    }

    public int EnabledCount
    {
        get { lock (_lock) return _workers.Count(w => w.IsEnabled); }
    }

    /// <summary>Suma rdzeni CPU wszystkich zarejestrowanych Workerów.</summary>
    public int TotalCpuCores
    {
        get { lock (_lock) return _workers.Sum(w => w.CpuCores); }
    }

    /// <summary>Suma rdzeni CPU aktywnych Workerów.</summary>
    public int EnabledCpuCores
    {
        get { lock (_lock) return _workers.Where(w => w.IsEnabled).Sum(w => w.CpuCores); }
    }
}