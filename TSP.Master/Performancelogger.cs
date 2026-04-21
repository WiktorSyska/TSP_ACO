using System.Globalization;
using System.IO;

namespace TSP.Master;

/// <summary>
/// Pojedynczy zapis pomiaru wydajności dla jednego zadania (jeden Worker, jedna runda).
///
/// Schemat czasów wg specyfikacji Etapu 2:
///   t1 — Master przed wysłaniem zadania
///   t2 — Worker tuż przed rozpoczęciem obliczeń
///   t3 — Worker tuż po zakończeniu obliczeń
///   t4 — Master po odebraniu wyniku
///
///   czas całkowity  = t4 - t1  (mierzony na zegarze Mastera)
///   czas obliczeń   = t3 - t2  (mierzony na zegarze Workera, załączony w wyniku)
///   czas komunikacji = (t4 - t1) - (t3 - t2)
///
/// Uwaga: t1 i t4 są z zegara Mastera, t2 i t3 z zegara Workera — różnice między zegarami
/// nie zaburzają wyniku, bo liczymy tylko delty na tych samych maszynach.
/// </summary>
public class TaskMetric
{
    public int RoundNumber { get; set; }
    public string TaskId { get; set; } = "";
    public string WorkerId { get; set; } = "";
    public bool IsLocalWorker { get; set; }

    public DateTime T1Utc { get; set; }
    public DateTime T4Utc { get; set; }

    public double TotalTimeMs { get; set; }       // t4 - t1
    public double ComputationTimeMs { get; set; } // t3 - t2 (z Workera)
    public double CommunicationTimeMs { get; set; } // total - compute

    public double BestLengthThisTask { get; set; }
    public int AntCount { get; set; }
    public int Iterations { get; set; }
    public int CityCount { get; set; }
    public int ThreadsUsed { get; set; }

    public int PayloadBytesIn { get; set; }
    public int PayloadBytesOut { get; set; }

    public bool Failed { get; set; }
    public string? FailureReason { get; set; }
}

/// <summary>
/// Zbiera metryki ze wszystkich zadań w trakcie sesji testowej
/// i pozwala wyeksportować je do plików CSV: szczegółowy + podsumowanie.
/// </summary>
public class PerformanceLogger
{
    private readonly List<TaskMetric> _metrics = new();
    private readonly object _lock = new();

    public string SessionId { get; } = DateTime.Now.ToString("yyyyMMdd_HHmmss");
    public DateTime SessionStartUtc { get; set; } = DateTime.UtcNow;
    public DateTime? SessionEndUtc { get; set; }

    // Parametry sesji — kontekst dla eksportu
    public string InstanceName { get; set; } = "";
    public int CityCount { get; set; }
    public int TotalAntsPerRound { get; set; }
    public int IterationsPerWorker { get; set; }
    public int TotalRounds { get; set; }
    public double Beta { get; set; }
    public double Q0 { get; set; }
    public double Rho { get; set; }
    public double Xi { get; set; }
    public int CandidateListSize { get; set; }
    public bool UseLocalWorker { get; set; }
    public string GranularityPreset { get; set; } = "custom";

    public void Add(TaskMetric m)
    {
        lock (_lock) _metrics.Add(m);
    }

    public List<TaskMetric> Snapshot()
    {
        lock (_lock) return _metrics.ToList();
    }

    public int Count { get { lock (_lock) return _metrics.Count; } }

    public void Clear()
    {
        lock (_lock) _metrics.Clear();
    }

    /// <summary>
    /// Eksportuje dwa pliki:
    ///   {prefix}_details.csv — jeden wiersz na zadanie
    ///   {prefix}_summary.csv — podsumowanie per runda + per worker + cała sesja
    /// </summary>
    public void Export(string prefix)
    {
        var snapshot = Snapshot();

        ExportDetails(prefix + "_details.csv", snapshot);
        ExportSummary(prefix + "_summary.csv", snapshot);
    }

    private void ExportDetails(string path, List<TaskMetric> metrics)
    {
        var inv = CultureInfo.InvariantCulture;
        using var sw = new StreamWriter(path);

        sw.WriteLine("round;task_id;worker_id;is_local;" +
                     "t1_utc;t4_utc;total_ms;computation_ms;communication_ms;" +
                     "best_length_task;ant_count;iterations;city_count;threads_used;" +
                     "payload_in_bytes;payload_out_bytes;failed;failure_reason");

        foreach (var m in metrics)
        {
            sw.WriteLine(string.Join(";",
                m.RoundNumber.ToString(inv),
                m.TaskId,
                m.WorkerId,
                m.IsLocalWorker ? "1" : "0",
                m.T1Utc.ToString("O", inv),
                m.T4Utc.ToString("O", inv),
                m.TotalTimeMs.ToString("F3", inv),
                m.ComputationTimeMs.ToString("F3", inv),
                m.CommunicationTimeMs.ToString("F3", inv),
                m.BestLengthThisTask.ToString("F3", inv),
                m.AntCount.ToString(inv),
                m.Iterations.ToString(inv),
                m.CityCount.ToString(inv),
                m.ThreadsUsed.ToString(inv),
                m.PayloadBytesIn.ToString(inv),
                m.PayloadBytesOut.ToString(inv),
                m.Failed ? "1" : "0",
                (m.FailureReason ?? "").Replace(";", ",").Replace("\n", " ")));
        }
    }

    private void ExportSummary(string path, List<TaskMetric> metrics)
    {
        var inv = CultureInfo.InvariantCulture;
        using var sw = new StreamWriter(path);

        // ═══════════════════════════════════════════════════════
        // Nagłówek sesji
        // ═══════════════════════════════════════════════════════
        sw.WriteLine("# Sesja testowa TSP Distributed ACS");
        sw.WriteLine($"# session_id;{SessionId}");
        sw.WriteLine($"# instance;{InstanceName}");
        sw.WriteLine($"# city_count;{CityCount}");
        sw.WriteLine($"# granularity;{GranularityPreset}");
        sw.WriteLine($"# ants_per_round;{TotalAntsPerRound}");
        sw.WriteLine($"# iterations_per_worker;{IterationsPerWorker}");
        sw.WriteLine($"# total_rounds;{TotalRounds}");
        sw.WriteLine($"# beta;{Beta.ToString("F3", inv)}");
        sw.WriteLine($"# q0;{Q0.ToString("F3", inv)}");
        sw.WriteLine($"# rho;{Rho.ToString("F3", inv)}");
        sw.WriteLine($"# xi;{Xi.ToString("F3", inv)}");
        sw.WriteLine($"# candidate_list;{CandidateListSize}");
        sw.WriteLine($"# use_local_worker;{UseLocalWorker}");
        sw.WriteLine($"# start_utc;{SessionStartUtc:O}");
        if (SessionEndUtc.HasValue)
            sw.WriteLine($"# end_utc;{SessionEndUtc.Value:O}");
        sw.WriteLine($"# total_tasks;{metrics.Count}");
        sw.WriteLine();

        // ═══════════════════════════════════════════════════════
        // Podsumowanie per runda
        // ═══════════════════════════════════════════════════════
        sw.WriteLine("## Podsumowanie per runda");
        sw.WriteLine("round;tasks;failed;avg_total_ms;avg_compute_ms;avg_comm_ms;" +
                     "max_total_ms;best_length;round_wall_time_ms");

        var rounds = metrics.GroupBy(m => m.RoundNumber).OrderBy(g => g.Key);
        foreach (var g in rounds)
        {
            var list = g.ToList();
            var ok = list.Where(x => !x.Failed).ToList();
            double roundWall = list.Count > 0
                ? (list.Max(x => x.T4Utc) - list.Min(x => x.T1Utc)).TotalMilliseconds
                : 0;

            sw.WriteLine(string.Join(";",
                g.Key.ToString(inv),
                list.Count.ToString(inv),
                list.Count(x => x.Failed).ToString(inv),
                (ok.Count > 0 ? ok.Average(x => x.TotalTimeMs) : 0).ToString("F2", inv),
                (ok.Count > 0 ? ok.Average(x => x.ComputationTimeMs) : 0).ToString("F2", inv),
                (ok.Count > 0 ? ok.Average(x => x.CommunicationTimeMs) : 0).ToString("F2", inv),
                (ok.Count > 0 ? ok.Max(x => x.TotalTimeMs) : 0).ToString("F2", inv),
                (ok.Count > 0 ? ok.Min(x => x.BestLengthThisTask) : 0).ToString("F2", inv),
                roundWall.ToString("F2", inv)));
        }

        sw.WriteLine();

        // ═══════════════════════════════════════════════════════
        // Podsumowanie per worker
        // ═══════════════════════════════════════════════════════
        sw.WriteLine("## Podsumowanie per worker");
        sw.WriteLine("worker_id;is_local;tasks;failed;" +
                     "avg_total_ms;avg_compute_ms;avg_comm_ms;" +
                     "compute_share_pct;comm_share_pct;best_length_min");

        var workers = metrics.GroupBy(m => m.WorkerId);
        foreach (var g in workers)
        {
            var list = g.ToList();
            var ok = list.Where(x => !x.Failed).ToList();
            double avgTotal = ok.Count > 0 ? ok.Average(x => x.TotalTimeMs) : 0;
            double avgCompute = ok.Count > 0 ? ok.Average(x => x.ComputationTimeMs) : 0;
            double avgComm = ok.Count > 0 ? ok.Average(x => x.CommunicationTimeMs) : 0;
            double computeShare = avgTotal > 0 ? 100.0 * avgCompute / avgTotal : 0;
            double commShare = avgTotal > 0 ? 100.0 * avgComm / avgTotal : 0;

            sw.WriteLine(string.Join(";",
                g.Key,
                list.FirstOrDefault()?.IsLocalWorker == true ? "1" : "0",
                list.Count.ToString(inv),
                list.Count(x => x.Failed).ToString(inv),
                avgTotal.ToString("F2", inv),
                avgCompute.ToString("F2", inv),
                avgComm.ToString("F2", inv),
                computeShare.ToString("F2", inv),
                commShare.ToString("F2", inv),
                (ok.Count > 0 ? ok.Min(x => x.BestLengthThisTask) : 0).ToString("F2", inv)));
        }

        sw.WriteLine();

        // ═══════════════════════════════════════════════════════
        // Agregat dla całej sesji
        // ═══════════════════════════════════════════════════════
        sw.WriteLine("## Agregat sesji");
        var allOk = metrics.Where(x => !x.Failed).ToList();
        if (allOk.Count > 0)
        {
            double avgTotal = allOk.Average(x => x.TotalTimeMs);
            double avgCompute = allOk.Average(x => x.ComputationTimeMs);
            double avgComm = allOk.Average(x => x.CommunicationTimeMs);
            double sessionWall = (metrics.Max(x => x.T4Utc) - metrics.Min(x => x.T1Utc)).TotalMilliseconds;

            sw.WriteLine("metric;value");
            sw.WriteLine($"total_tasks;{metrics.Count.ToString(inv)}");
            sw.WriteLine($"failed_tasks;{metrics.Count(x => x.Failed).ToString(inv)}");
            sw.WriteLine($"avg_total_ms;{avgTotal.ToString("F2", inv)}");
            sw.WriteLine($"avg_computation_ms;{avgCompute.ToString("F2", inv)}");
            sw.WriteLine($"avg_communication_ms;{avgComm.ToString("F2", inv)}");
            sw.WriteLine($"compute_share_pct;{(avgTotal > 0 ? 100.0 * avgCompute / avgTotal : 0).ToString("F2", inv)}");
            sw.WriteLine($"comm_share_pct;{(avgTotal > 0 ? 100.0 * avgComm / avgTotal : 0).ToString("F2", inv)}");
            sw.WriteLine($"best_length_global;{allOk.Min(x => x.BestLengthThisTask).ToString("F2", inv)}");
            sw.WriteLine($"session_wall_ms;{sessionWall.ToString("F2", inv)}");
            sw.WriteLine($"throughput_tasks_per_sec;{(sessionWall > 0 ? 1000.0 * metrics.Count / sessionWall : 0).ToString("F3", inv)}");
        }
        else
        {
            sw.WriteLine("# Brak pomyślnie zakończonych zadań.");
        }
    }
}