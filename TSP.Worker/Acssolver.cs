using TSP.Shared;

namespace TSP.Worker;

/// <summary>
/// Ant Colony System (ACS) - Dorigo & Gambardella 1997
/// Zoptymalizowany pod duże instancje (10 000+ miast):
///   - Candidate lists (nearest neighbors) zamiast pełnej macierzy
///   - Odległości liczone inline (brak macierzy n×n w pamięci)
///   - Pseudo-random proportional rule (q0)
///   - Local pheromone update (po każdym kroku mrówki)
///   - Global pheromone update (tylko global-best)
///   - 2-opt local search po każdej trasie
/// </summary>
public class AcsSolver
{
    // ── Parametry ACS (Dorigo & Gambardella 1997) ──
    private readonly double _beta;
    private readonly double _q0;
    private readonly double _rho;
    private readonly double _xi;
    private readonly int _candidateListSize;

    // ── Dane instancji ──
    private double[] _cx = [];
    private double[] _cy = [];
    private int _n;

    // ── Feromony (sparse) ──
    private double _tau0;
    private Dictionary<long, double> _pheromone = new();

    // ── Candidate lists ──
    private int[][] _candidates = [];

    private readonly Random _rng = new();

    public AcsSolver(
        double beta = 2.0,
        double q0 = 0.9,
        double rho = 0.1,
        double xi = 0.1,
        int candidateListSize = 20)
    {
        _beta = beta;
        _q0 = q0;
        _rho = rho;
        _xi = xi;
        _candidateListSize = candidateListSize;
    }

    // ── Feromon (sparse) ──
    private long PheromoneKey(int i, int j) => i < j ? (long)i * _n + j : (long)j * _n + i;

    private double GetPheromone(int i, int j)
    {
        var key = PheromoneKey(i, j);
        return _pheromone.TryGetValue(key, out var val) ? val : _tau0;
    }

    private void SetPheromone(int i, int j, double val)
    {
        var key = PheromoneKey(i, j);
        if (Math.Abs(val - _tau0) < _tau0 * 1e-6)
            _pheromone.Remove(key);
        else
            _pheromone[key] = val;
    }

    private double Distance(int i, int j)
    {
        double dx = _cx[i] - _cx[j];
        double dy = _cy[i] - _cy[j];
        return Math.Sqrt(dx * dx + dy * dy);
    }

    // ══════════════════════════════════════════════════════
    //  SOLVE
    // ══════════════════════════════════════════════════════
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
                BestLength = 0
            };
        }

        // ── 1. Buduj candidate lists ──
        Console.WriteLine($"  [ACS] Budowanie candidate list ({_candidateListSize} sąsiadów) dla {_n} miast...");
        BuildCandidateLists();

        // ── 2. Początkowy feromon: tau0 = 1 / (n * Lnn) ──
        var nnTour = NearestNeighborTour(0);
        double lnn = TourLength(nnTour);
        _tau0 = 1.0 / (_n * lnn);
        _pheromone.Clear();
        Console.WriteLine($"  [ACS] NN tour length = {lnn:F2}, tau0 = {_tau0:E4}");

        // ── 3. Inicjuj globalnie najlepszą trasę z NN+2opt ──
        var globalBestPath = (int[])nnTour.Clone();
        ApplyTwoOpt(globalBestPath);
        double globalBestLength = TourLength(globalBestPath);
        Console.WriteLine($"  [ACS] NN+2opt start = {globalBestLength:F2}");

        // ── 4. Pętla iteracji ACS ──
        int antCount = task.AntCount;
        int iterations = task.Iterations;
        int noImproveCount = 0;
        int maxNoImprove = Math.Max(50, iterations / 5);

        for (int iter = 0; iter < iterations; iter++)
        {
            double iterBestLength = double.MaxValue;
            int[] iterBestPath = [];

            for (int ant = 0; ant < antCount; ant++)
            {
                var path = ConstructSolution();
                ApplyTwoOpt(path);
                double length = TourLength(path);

                if (length < iterBestLength)
                {
                    iterBestLength = length;
                    iterBestPath = path;
                }
            }

            // Global pheromone update — tylko global-best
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
                Console.WriteLine($"  [ACS] Iter {iter}/{iterations}  best={globalBestLength:F2}  iterBest={iterBestLength:F2}  pheromoneEntries={_pheromone.Count}");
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
            BestLength = globalBestLength
        };
    }

    // ══════════════════════════════════════════════════════
    //  Candidate Lists
    // ══════════════════════════════════════════════════════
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

            // Partial sort: potrzebujemy tylko k najmniejszych
            // Dla małych k vs dużych n, Array.Sort jest ok (O(n log n))
            // ale moglibyśmy użyć QuickSelect dla O(n) — zostawiamy sort dla prostoty
            Array.Sort(dists, (a, b) => a.dist.CompareTo(b.dist));
            _candidates[i] = new int[k];
            for (int c = 0; c < k; c++)
                _candidates[i][c] = dists[c].city;
        });
    }

    // ══════════════════════════════════════════════════════
    //  Nearest Neighbor
    // ══════════════════════════════════════════════════════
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

    // ══════════════════════════════════════════════════════
    //  ACS Solution Construction
    // ══════════════════════════════════════════════════════
    private int[] ConstructSolution()
    {
        var tour = new int[_n];
        var visited = new bool[_n];

        int start = _rng.Next(_n);
        tour[0] = start;
        visited[start] = true;

        for (int step = 1; step < _n; step++)
        {
            int current = tour[step - 1];
            int next = AcsSelectNext(current, visited);
            tour[step] = next;
            visited[next] = true;

            // Local pheromone update (ACS)
            double tau = GetPheromone(current, next);
            double newTau = (1 - _xi) * tau + _xi * _tau0;
            SetPheromone(current, next, newTau);
        }

        // Local update na zamykającej krawędzi
        {
            int last = tour[_n - 1], first = tour[0];
            double tau = GetPheromone(last, first);
            double newTau = (1 - _xi) * tau + _xi * _tau0;
            SetPheromone(last, first, newTau);
        }

        return tour;
    }

    private int AcsSelectNext(int current, bool[] visited)
    {
        double q = _rng.NextDouble();

        if (q <= _q0)
            return ExploitBest(current, visited);
        else
            return ExploreProportional(current, visited);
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

    private int ExploreProportional(int current, bool[] visited)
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
            double r = _rng.NextDouble() * sum;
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

        // Wszyscy kandydaci odwiedzeni — full scan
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
            double r = _rng.NextDouble() * sum;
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

    // ══════════════════════════════════════════════════════
    //  Global Pheromone Update
    // ══════════════════════════════════════════════════════
    private void GlobalPheromoneUpdate(int[] bestPath, double bestLength)
    {
        double deposit = 1.0 / bestLength;

        for (int i = 0; i < _n; i++)
        {
            int from = bestPath[i];
            int to = bestPath[(i + 1) % _n];

            double oldTau = GetPheromone(from, to);
            double newTau = (1 - _rho) * oldTau + _rho * deposit;
            SetPheromone(from, to, newTau);
        }
    }

    // ══════════════════════════════════════════════════════
    //  2-opt Local Search (poprawiony)
    //  - Tablica position[] do O(1) lookup pozycji miasta
    //  - Długość trasy przeliczana od nowa po zakończeniu
    //    (eliminuje kumulację błędów numerycznych)
    // ══════════════════════════════════════════════════════
    private void ApplyTwoOpt(int[] tour)
    {
        // position[city] = index w tour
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

                    // j musi być > i+1, żeby segment [i+1..j] miał sens
                    // Jeśli j <= i+1, pomijamy (brak segmentu do odwrócenia)
                    if (j <= i + 1) continue;

                    // Dla j == _n-1, "j+1" to zamknięcie cyklu = tour[0]
                    int cj1 = tour[(j + 1) % _n];

                    // Gain: usuwamy (ci—ci1) + (cj—cj1), dodajemy (ci—cj) + (ci1—cj1)
                    double oldEdges = dI + Distance(cj, cj1);
                    double newEdges = Distance(ci, cj) + Distance(ci1, cj1);
                    double gain = oldEdges - newEdges;

                    if (gain > 1e-10)
                    {
                        // Odwróć segment [i+1 .. j]
                        int left = i + 1;
                        int right = j;
                        while (left < right)
                        {
                            // Swap tour[left] i tour[right]
                            int tmp = tour[left];
                            tour[left] = tour[right];
                            tour[right] = tmp;

                            // Zaktualizuj position[]
                            position[tour[left]] = left;
                            position[tour[right]] = right;

                            left++;
                            right--;
                        }
                        // Jeśli left == right (środkowy element), position się nie zmienił
                        if (left == right)
                            position[tour[left]] = left;

                        improved = true;
                    }
                }
            }
        }
    }

    // ══════════════════════════════════════════════════════
    //  Tour Length
    // ══════════════════════════════════════════════════════
    private double TourLength(int[] tour)
    {
        double total = 0;
        for (int i = 0; i < _n - 1; i++)
            total += Distance(tour[i], tour[i + 1]);
        total += Distance(tour[_n - 1], tour[0]);
        return total;
    }
}

/// <summary>
/// Dane zadania przekazywane do solvera.
/// </summary>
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
}