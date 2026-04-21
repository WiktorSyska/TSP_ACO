using System.Diagnostics;
using TSP.Shared;

namespace TSP.Master;

/// <summary>
/// Wbudowany Worker działający w procesie Mastera.
/// Nie wymaga gRPC — bezpośrednio wywołuje solver i oddaje wynik do TaskCoordinator.
/// Dzięki temu komputer Mastera też bierze udział w obliczeniach.
/// Używa wszystkich dostępnych rdzeni CPU.
///
/// Dla spójności z pomiarami wydajności (Etap 2) LocalWorker mierzy t2/t3
/// tak samo jak zdalny Worker. Czas komunikacji dla LocalWorkera będzie bliski zeru
/// (brak gRPC / sieci), co stanowi doskonały punkt odniesienia dla porównań.
/// </summary>
public class LocalWorker
{
    private readonly string _workerId;

    public LocalWorker()
    {
        _workerId = $"local-{Environment.MachineName}";
    }

    public string WorkerId => _workerId;

    /// <summary>
    /// Callback wywoływany w trakcie obliczeń, raportujący postęp iteracji.
    /// Parametry: (workerId, taskId, iteration, bestLength).
    /// </summary>
    public Action<string, string, int, double>? OnProgress { get; set; }

    /// <summary>
    /// Wykonuje zadanie ACS lokalnie i zwraca wynik.
    /// Mrówki pracują równolegle na wszystkich rdzeniach CPU.
    /// </summary>
    public TaskResult Execute(TaskRequest request)
    {
        int threadCount = request.ThreadCount > 0
            ? request.ThreadCount
            : Environment.ProcessorCount;

        int payloadIn = request.CalculateSize();

        Console.WriteLine($"[LocalWorker] Zadanie {request.TaskId}: " +
                          $"{request.AntCount} mrówek, {request.Iterations} iteracji, " +
                          $"{request.CityCount} miast, {threadCount} wątków CPU");

        var task = new TaskAssignment
        {
            CityCount = request.CityCount,
            Cx = request.CitiesX.ToArray(),
            Cy = request.CitiesY.ToArray(),
            AntCount = request.AntCount,
            Iterations = request.Iterations
        };

        var solver = new AcsSolver(
            beta: request.Beta > 0 ? request.Beta : 2.0,
            q0: request.Q0 > 0 ? request.Q0 : 0.9,
            rho: request.Rho > 0 ? request.Rho : 0.1,
            xi: request.Xi > 0 ? request.Xi : 0.1,
            candidateListSize: request.CandidateListSize > 0 ? request.CandidateListSize : 20,
            threadCount: threadCount
        );

        // Raportowanie postępu — co ~10% iteracji
        solver.ProgressReportInterval = Math.Max(1, request.Iterations / 10);
        solver.OnIterationComplete = (iter, total, best) =>
        {
            OnProgress?.Invoke(_workerId, request.TaskId, iter, best);
        };

        // ═══════════════════════════════════════════════════════════
        // POMIAR t2/t3 — tak samo jak w zdalnym Workerze
        // ═══════════════════════════════════════════════════════════
        long t2Ticks = Stopwatch.GetTimestamp();

        var result = solver.Solve(task);

        long t3Ticks = Stopwatch.GetTimestamp();
        double computationMs = (t3Ticks - t2Ticks) * 1000.0 / Stopwatch.Frequency;

        Console.WriteLine($"[LocalWorker] Zadanie {request.TaskId} zakończone: " +
            $"{result.BestLength:F2} (wątki: {result.ThreadsUsed}, " +
            $"czas obliczeń: {computationMs:F1} ms)");

        var taskResult = new TaskResult
        {
            TaskId = request.TaskId,
            WorkerId = _workerId,
            BestLength = result.BestLength,
            ThreadsUsed = result.ThreadsUsed,
            ComputationTimeMs = computationMs,
            WorkerStartTicks = t2Ticks,
            WorkerEndTicks = t3Ticks,
            PayloadBytesIn = payloadIn
        };
        taskResult.BestPath.AddRange(result.BestPath);
        taskResult.PayloadBytesOut = taskResult.CalculateSize();

        return taskResult;
    }
}