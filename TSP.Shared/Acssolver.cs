namespace TSP.Shared;

/// <summary>
/// Ant Colony System (ACS) - Dorigo & Gambardella 1997
/// Zoptymalizowany pod duże instancje (10 000+ miast).
/// Wspólny kod dla Worker i wbudowanego local-worker w Master.
/// 
/// Wielowątkowość: mrówki w każdej iteracji uruchamiane równolegle
/// na wielu wątkach CPU (Parallel.For z konfiguracją MaxDegreeOfParallelism).
/// </summary>
public class AcsSolver
{
    private readonly double _beta;
    private readonly double _q0;
    private readonly double _rho;
    private readonly double _xi;
    private readonly int _candidateListSize;
    private readonly int _threadCount;

    private double[] _cx = [];
    private double[] _cy = [];
    private int _n;

    private double _tau0;
    private Dictionary<long, double> _pheromone = new();
    private readonly object _pheromoneLock = new();
    private int[][] _candidates = [];

    // ThreadLocal RNG — każdy wątek ma swój generator
    private readonly ThreadLocal<Random> _rng = new(() => new Random(
        Interlocked.Increment(ref _seedCounter) + Environment.TickCount));
    private static int _seedCounter;

    /// <summary>
    /// Callback wywoływany po każdej iteracji (lub co ProgressReportInterval).
    /// Parametry: (numer iteracji, łączna liczba iteracji, aktualny globalBest).
    /// Służy do raportowania postępu do Mastera w trakcie obliczeń.
    /// </summary>
    public Action<int, int, double>? OnIterationComplete { get; set; }

    /// <summary>
    /// Co ile iteracji wywoływać OnIterationComplete (domyślnie 1 = co iterację).
    /// Dla dużych instancji warto ustawić np. 5, żeby nie zalewać Mastera.
    /// </summary>
    public int ProgressReportInterval { get; set; } = 1;

    public AcsSolver(
        double beta = 2.0,
        double q0 = 0.9,
        double rho = 0.1,
        double xi = 0.1,
        int candidateListSize = 20,
        int threadCount = 0)
    {
        _beta = beta;
        _q0 = q0;
        _rho = rho;
        _xi = xi;
        _candidateListSize = candidateListSize;
        _threadCount = threadCount > 0 ? threadCount : Environment.ProcessorCount;
    }

    /// <summary>Ile wątków faktycznie zostanie użytych.</summary>
    public int EffectiveThreadCount => _threadCount;

    private long PheromoneKey(int i, int j) => i < j ? (long)i * _n + j : (long)j * _n + i;

    private double GetPheromone(int i, int j)
    {
        var key = PheromoneKey(i, j);
        lock (_pheromoneLock)
        {
            return _pheromone.TryGetValue(key, out var val) ? val : _tau0;
        }
    }

    private void SetPheromone(int i, int j, double val)
    {
        var key = PheromoneKey(i, j);
        lock (_pheromoneLock)
        {
            if (Math.Abs(val - _tau0) < _tau0 * 1e-6)
                _pheromone.Remove(key);
            else
                _pheromone[key] = val;
        }
    }

    private double Distance(int i, int j)
    {
        double dx = _cx[i] - _cx[j];
        double dy = _cy[i] - _cy[j];
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>
    /// Wstrzyknięcie globalnie najlepszej trasy od Mastera.
    /// Pozwala Workerowi korzystać z informacji od innych Workerów.
    /// </summary>
    public void InjectGlobalBest(int[] bestPath, double bestLength)
    {
        if (bestPath.Length != _n || bestLength <= 0) return;
        GlobalPheromoneUpdate(bestPath, bestLength);
        Console.WriteLine($"  [ACS] Wstrzyknięto global best ({bestLength:F2}) do feromonów");
    }

    public AcoResult Solve(TaskAssignment task)
    {
        _n = task.CityCount;
        _cx = task.Cx;
        _cy = task.Cy;

        if (_n <= 1)
        {
            return new AcoResult
            {
                BestPath = Enumerable.Range(0, _n).ToList(),
                BestLength = 0,
                ThreadsUsed = 1
            };
        }

        Console.WriteLine($"  [ACS] Wątki CPU: {_threadCount} (dostępne rdzenie: {Environment.ProcessorCount})");
        Console.WriteLine($"  [ACS] Budowanie candidate list ({_candidateListSize} sąsiadów) dla {_n} miast...");
        BuildCandidateLists();

        var nnTour = NearestNeighborTour(0);
        double lnn = TourLength(nnTour);
        _tau0 = 1.0 / (_n * lnn);
        _pheromone.Clear();
        Console.WriteLine($"  [ACS] NN tour length = {lnn:F2}, tau0 = {_tau0:E4}");

        var globalBestPath = (int[])nnTour.Clone();
        ApplyTwoOpt(globalBestPath);
        double globalBestLength = TourLength(globalBestPath);
        Console.WriteLine($"  [ACS] NN+2opt start = {globalBestLength:F2}");

        int antCount = task.AntCount;
        int iterations = task.Iterations;
        int noImproveCount = 0;
        int maxNoImprove = Math.Max(50, iterations / 5);

        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = _threadCount
        };

        for (int iter = 0; iter < iterations; iter++)
        {
            var antResults = new (int[] path, double length)[antCount];

            Parallel.For(0, antCount, parallelOptions, ant =>
            {
                var path = ConstructSolution();
                ApplyTwoOpt(path);
                double length = TourLength(path);
                antResults[ant] = (path, length);
            });

            double iterBestLength = double.MaxValue;
            int[] iterBestPath = [];

            for (int ant = 0; ant < antCount; ant++)
            {
                if (antResults[ant].length < iterBestLength)
                {
                    iterBestLength = antResults[ant].length;
                    iterBestPath = antResults[ant].path;
                }
            }

            bool improved = false;
            if (iterBestLength < globalBestLength)
            {
                globalBestLength = iterBestLength;
                globalBestPath = iterBestPath;
                improved = true;
                noImproveCount = 0;
            }
            else
            {
                noImproveCount++;
            }

            GlobalPheromoneUpdate(globalBestPath, globalBestLength);

            if (iter % 5 == 0 || improved)
            {
                Console.WriteLine($"  [ACS] Iter {iter}/{iterations}  best={globalBestLength:F2}  " +
                    $"iterBest={iterBestLength:F2}  threads={_threadCount}  pheromoneEntries={_pheromone.Count}");
            }

            // ═══════════════════════════════════════════════════
            // Raportowanie postępu — callback do Mastera
            // ═══════════════════════════════════════════════════
            if (OnIterationComplete != null &&
                (iter % ProgressReportInterval == 0 || iter == iterations - 1 || improved))
            {
                try
                {
                    OnIterationComplete.Invoke(iter, iterations, globalBestLength);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"  [ACS] Błąd raportowania postępu: {ex.Message}");
                }
            }

            if (noImproveCount >= maxNoImprove)
            {
                Console.WriteLine($"  [ACS] Brak poprawy od {maxNoImprove} iteracji — kończę wcześniej.");
                break;
            }
        }

        return new AcoResult
        {
            BestPath = globalBestPath.ToList(),
            BestLength = globalBestLength,
            ThreadsUsed = _threadCount
        };
    }

    private void BuildCandidateLists()
    {
        int k = Math.Min(_candidateListSize, _n - 1);
        _candidates = new int[_n][];

        Parallel.For(0, _n, i =>
        {
            var dists = new (double dist, int city)[_n - 1];
            int idx = 0;
            for (int j = 0; j < _n; j++)
            {
                if (j == i) continue;
                dists[idx++] = (Distance(i, j), j);
            }
            Array.Sort(dists, (a, b) => a.dist.CompareTo(b.dist));
            _candidates[i] = new int[k];
            for (int c = 0; c < k; c++)
                _candidates[i][c] = dists[c].city;
        });
    }

    private int[] NearestNeighborTour(int start)
    {
        var tour = new int[_n];
        var visited = new bool[_n];
        tour[0] = start;
        visited[start] = true;

        for (int step = 1; step < _n; step++)
        {
            int current = tour[step - 1];
            double bestDist = double.MaxValue;
            int bestCity = -1;

            for (int j = 0; j < _n; j++)
            {
                if (visited[j]) continue;
                double d = Distance(current, j);
                if (d < bestDist) { bestDist = d; bestCity = j; }
            }

            tour[step] = bestCity;
            visited[bestCity] = true;
        }

        return tour;
    }

    private int[] ConstructSolution()
    {
        var rng = _rng.Value!;
        var tour = new int[_n];
        var visited = new bool[_n];

        int start = rng.Next(_n);
        tour[0] = start;
        visited[start] = true;

        for (int step = 1; step < _n; step++)
        {
            int current = tour[step - 1];
            int next = AcsSelectNext(current, visited, rng);
            tour[step] = next;
            visited[next] = true;

            double tau = GetPheromone(current, next);
            double newTau = (1 - _xi) * tau + _xi * _tau0;
            SetPheromone(current, next, newTau);
        }

        {
            int last = tour[_n - 1], first = tour[0];
            double tau = GetPheromone(last, first);
            double newTau = (1 - _xi) * tau + _xi * _tau0;
            SetPheromone(last, first, newTau);
        }

        return tour;
    }

    private int AcsSelectNext(int current, bool[] visited, Random rng)
    {
        double q = rng.NextDouble();
        if (q <= _q0)
            return ExploitBest(current, visited);
        else
            return ExploreProportional(current, visited, rng);
    }

    private int ExploitBest(int current, bool[] visited)
    {
        double bestVal = -1;
        int bestCity = -1;

        var cl = _candidates[current];
        for (int c = 0; c < cl.Length; c++)
        {
            int j = cl[c];
            if (visited[j]) continue;
            double d = Distance(current, j);
            if (d < 1e-10) d = 1e-10;
            double val = GetPheromone(current, j) * Math.Pow(1.0 / d, _beta);
            if (val > bestVal) { bestVal = val; bestCity = j; }
        }

        if (bestCity == -1)
        {
            for (int j = 0; j < _n; j++)
            {
                if (visited[j]) continue;
                double d = Distance(current, j);
                if (d < 1e-10) d = 1e-10;
                double val = GetPheromone(current, j) * Math.Pow(1.0 / d, _beta);
                if (val > bestVal) { bestVal = val; bestCity = j; }
            }
        }

        return bestCity;
    }

    private int ExploreProportional(int current, bool[] visited, Random rng)
    {
        double sum = 0;
        var cl = _candidates[current];
        Span<double> probs = cl.Length <= 256 ? stackalloc double[cl.Length] : new double[cl.Length];
        int validCount = 0;

        for (int c = 0; c < cl.Length; c++)
        {
            int j = cl[c];
            if (visited[j]) { probs[c] = 0; continue; }
            double d = Distance(current, j);
            if (d < 1e-10) d = 1e-10;
            double val = GetPheromone(current, j) * Math.Pow(1.0 / d, _beta);
            probs[c] = val;
            sum += val;
            validCount++;
        }

        if (validCount > 0 && sum > 0)
        {
            double r = rng.NextDouble() * sum;
            double cumulative = 0;
            for (int c = 0; c < cl.Length; c++)
            {
                if (probs[c] == 0) continue;
                cumulative += probs[c];
                if (cumulative >= r) return cl[c];
            }
            for (int c = cl.Length - 1; c >= 0; c--)
                if (probs[c] > 0) return cl[c];
        }

        sum = 0;
        var allProbs = new double[_n];
        for (int j = 0; j < _n; j++)
        {
            if (visited[j]) continue;
            double d = Distance(current, j);
            if (d < 1e-10) d = 1e-10;
            double val = GetPheromone(current, j) * Math.Pow(1.0 / d, _beta);
            allProbs[j] = val;
            sum += val;
        }

        if (sum > 0)
        {
            double r = rng.NextDouble() * sum;
            double cumulative = 0;
            for (int j = 0; j < _n; j++)
            {
                if (allProbs[j] == 0) continue;
                cumulative += allProbs[j];
                if (cumulative >= r) return j;
            }
        }

        for (int j = 0; j < _n; j++)
            if (!visited[j]) return j;
        return -1;
    }

    private void GlobalPheromoneUpdate(int[] bestPath, double bestLength)
    {
        double deposit = 1.0 / bestLength;
        lock (_pheromoneLock)
        {
            for (int i = 0; i < _n; i++)
            {
                int from = bestPath[i];
                int to = bestPath[(i + 1) % _n];
                var key = PheromoneKey(from, to);
                double oldTau = _pheromone.TryGetValue(key, out var val) ? val : _tau0;
                double newTau = (1 - _rho) * oldTau + _rho * deposit;
                if (Math.Abs(newTau - _tau0) < _tau0 * 1e-6)
                    _pheromone.Remove(key);
                else
                    _pheromone[key] = newTau;
            }
        }
    }

    private void ApplyTwoOpt(int[] tour)
    {
        var position = new int[_n];
        for (int i = 0; i < _n; i++)
            position[tour[i]] = i;

        bool improved = true;
        int maxPasses = 5;
        int pass = 0;

        while (improved && pass < maxPasses)
        {
            improved = false;
            pass++;

            for (int i = 0; i < _n - 1; i++)
            {
                int ci = tour[i];
                int ci1 = tour[i + 1];
                double dI = Distance(ci, ci1);

                foreach (int cj in _candidates[ci])
                {
                    int j = position[cj];
                    if (j <= i + 1) continue;

                    int cj1 = tour[(j + 1) % _n];

                    double oldEdges = dI + Distance(cj, cj1);
                    double newEdges = Distance(ci, cj) + Distance(ci1, cj1);
                    double gain = oldEdges - newEdges;

                    if (gain > 1e-10)
                    {
                        int left = i + 1;
                        int right = j;
                        while (left < right)
                        {
                            int tmp = tour[left];
                            tour[left] = tour[right];
                            tour[right] = tmp;
                            position[tour[left]] = left;
                            position[tour[right]] = right;
                            left++;
                            right--;
                        }
                        if (left == right)
                            position[tour[left]] = left;

                        improved = true;
                    }
                }
            }
        }
    }

    private double TourLength(int[] tour)
    {
        double total = 0;
        for (int i = 0; i < _n - 1; i++)
            total += Distance(tour[i], tour[i + 1]);
        total += Distance(tour[_n - 1], tour[0]);
        return total;
    }
}

public class TaskAssignment
{
    public int CityCount { get; set; }
    public double[] Cx { get; set; } = [];
    public double[] Cy { get; set; } = [];
    public int AntCount { get; set; }
    public int Iterations { get; set; }
}

public class AcoResult
{
    public List<int> BestPath { get; set; } = new();
    public double BestLength { get; set; } = double.MaxValue;
    public int ThreadsUsed { get; set; } = 1;
}