using System.Diagnostics;
using TSP.Shared;

namespace TSP.Master;

public class LocalWorker
{
    private readonly string _workerId;

    public LocalWorker()
    {
        _workerId = $"local-{Environment.MachineName}";
    }

    public string WorkerId => _workerId;
    public Action<string, string, int, double>? OnProgress { get; set; }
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

        solver.ProgressReportInterval = Math.Max(1, request.Iterations / 10);
        solver.OnIterationComplete = (iter, total, best) =>
        {
            OnProgress?.Invoke(_workerId, request.TaskId, iter, best);
        };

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