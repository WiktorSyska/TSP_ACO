using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace TSP.Master
{
    public class WorkerInfo
    {
        public string WorkerId { get; set; } = "";
        public string Address { get; set; } = "";
        public int Port { get; set; }
    }

    public class WorkerManager
    {
        private readonly List<WorkerInfo> _workers = new();
        private readonly object _lock = new();

        public void Register(WorkerInfo worker)
        {
            lock (_lock)
            {
                _workers.RemoveAll(w => w.WorkerId == worker.WorkerId);
                _workers.Add(worker);
            }
        }

        public List<WorkerInfo> GetAll()
        {
            lock (_lock) return _workers.ToList();
        }
    }

}

