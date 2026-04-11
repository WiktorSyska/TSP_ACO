namespace TSP.Master;

public class WorkerInfo
{
    public string WorkerId { get; set; } = "";
    public string Address { get; set; } = "";
    public int Port { get; set; }
    public int CpuCores { get; set; }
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
            _workers.RemoveAll(w => w.WorkerId == worker.WorkerId);
            _workers.Add(worker);
        }
        WorkerListChanged?.Invoke();
    }

    public List<WorkerInfo> GetAll()
    {
        lock (_lock) return _workers.ToList();
    }

    public int Count
    {
        get { lock (_lock) return _workers.Count; }
    }

    /// <summary>Suma rdzeni CPU wszystkich zarejestrowanych Workerów.</summary>
    public int TotalCpuCores
    {
        get { lock (_lock) return _workers.Sum(w => w.CpuCores); }
    }
}