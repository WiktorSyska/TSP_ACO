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
    private readonly double _beta;          // wpływ heurystyki (odległości), domyślnie 2
    private readonly double _q0;            // próg eksploatacji vs eksploracji, domyślnie 0.9
    private readonly double _rho;           // evaporation rate dla global update, domyślnie 0.1
    private readonly double _xi;            // decay rate dla local update, domyślnie 0.1
    private readonly int _candidateListSize; // ile najbliższych sąsiadów, domyślnie 20

    // ── Dane instancji ──
    private double[] _cx = [];  // współrzędne X miast
    private double[] _cy = [];  // współrzędne Y miast
    private int _n;             // liczba miast

    // ── Feromony ──
    // Dla 10639 miast pełna macierz feromonów = 900 MB
    // Zamiast tego: sparse — Dictionary trzyma TYLKO krawędzie z niedomyślnym feromonem
    private double _tau0;       // początkowy/domyślny poziom feromonów
    private Dictionary<long, double> _pheromone = new();

    // ── Candidate lists ──
    private int[][] _candidates = [];  // _candidates[i] = K najbliższych sąsiadów miasta i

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

    // ── Kluczowy accessor feromonów (sparse) ──
    private long PheromoneKey(int i, int j) => i < j ? (long)i * _n + j : (long)j * _n + i;

    private double GetPheromone(int i, int j)
    {
        var key = PheromoneKey(i, j);
        return _pheromone.TryGetValue(key, out var val) ? val : _tau0;
    }

    private void SetPheromone(int i, int j, double val)
    {
        var key = PheromoneKey(i, j);
        // Jeśli val ≈ tau0, usuń z dictionary (oszczędność pamięci)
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
    //  SOLVE — punkt wejścia
    // ══════════════════════════════════════════════════════
    public AcoResult Solve(TaskAssignment task)
    {
        _n = task.CityCount;
        _cx = task.Cx;
        _cy = task.Cy;

        // ── 1. Buduj candidate lists ──
        Console.WriteLine($"  [ACS] Budowanie candidate list ({_candidateListSize} sąsiadów) dla {_n} miast...");
        BuildCandidateLists();

        // ── 2. Początkowy feromon: tau0 = 1 / (n * Lnn) ──
        double lnn = NearestNeighborTourLength();
        _tau0 = 1.0 / (_n * lnn);
        _pheromone.Clear();
        Console.WriteLine($"  [ACS] NN tour length = {lnn:F2}, tau0 = {_tau0:E4}");

        // ── 3. Inicjuj globalnie najlepszą trasę z NN ──
        var globalBestPath = NearestNeighborTour(0);
        double globalBestLength = TourLength(globalBestPath);
        ApplyTwoOpt(globalBestPath, ref globalBestLength);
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
                double length = TourLength(path);

                // 2-opt local search
                ApplyTwoOpt(path, ref length);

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

            // Early stopping jeśli brak poprawy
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
    //  Candidate Lists — K najbliższych sąsiadów
    // ══════════════════════════════════════════════════════
    private void BuildCandidateLists()
    {
        int k = Math.Min(_candidateListSize, _n - 1);
        _candidates = new int[_n][];

        // Parallel budowanie — każde miasto niezależnie
        Parallel.For(0, _n, i =>
        {
            // Użyj partial sort (selection) zamiast sortowania wszystkiego
            var dists = new (double dist, int city)[_n - 1];
            int idx = 0;
            for (int j = 0; j < _n; j++)
            {
                if (j == i) continue;
                dists[idx++] = (Distance(i, j), j);
            }

            // Partial sort: znajdź K najmniejszych
            Array.Sort(dists, (a, b) => a.dist.CompareTo(b.dist));
            _candidates[i] = new int[k];
            for (int c = 0; c < k; c++)
                _candidates[i][c] = dists[c].city;
        });
    }

    // ══════════════════════════════════════════════════════
    //  Nearest Neighbor — do inicjalizacji tau0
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

    private double NearestNeighborTourLength()
    {
        var tour = NearestNeighborTour(0);
        return TourLength(tour);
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
        {
            // ── Exploitation: wybierz argmax tau * eta^beta ──
            return ExploitBest(current, visited);
        }
        else
        {
            // ── Biased exploration: losuj proporcjonalnie ──
            return ExploreProportional(current, visited);
        }
    }

    private int ExploitBest(int current, bool[] visited)
    {
        double bestVal = -1;
        int bestCity = -1;

        // Najpierw sprawdź candidate list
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

        // Jeśli wszyscy kandydaci odwiedzeni — szukaj wśród reszty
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
        // Najpierw próbuj z candidate list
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
            // Fallback: zwróć ostatniego niezwiedzonego kandydata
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

        // Absolutny fallback
        for (int j = 0; j < _n; j++)
            if (!visited[j]) return j;
        return -1; // nie powinno się zdarzyć
    }

    // ══════════════════════════════════════════════════════
    //  Global Pheromone Update — tylko global-best
    // ══════════════════════════════════════════════════════
    private void GlobalPheromoneUpdate(int[] bestPath, double bestLength)
    {
        double deposit = 1.0 / bestLength;

        // Evaporation + deposit na krawędziach global-best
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
    //  2-opt Local Search
    // ══════════════════════════════════════════════════════
    private void ApplyTwoOpt(int[] tour, ref double tourLength)
    {
        bool improved = true;
        int maxPasses = 5; // Limit przejść dla dużych instancji
        int pass = 0;

        while (improved && pass < maxPasses)
        {
            improved = false;
            pass++;

            for (int i = 0; i < _n - 1; i++)
            {
                // Optymalizacja: sprawdzaj tylko sąsiadów z candidate list
                int ci = tour[i];
                int ci1 = tour[i + 1];
                double dI = Distance(ci, ci1);

                foreach (int cj in _candidates[ci])
                {
                    // Znajdź pozycję cj w tourze
                    // Zamiast szukać — sprawdź tylko j > i+1
                    // Użyjemy prostszej wersji: iterate j blisko
                    int j = -1;
                    for (int jj = i + 2; jj < _n; jj++)
                    {
                        if (tour[jj] == cj) { j = jj; break; }
                    }
                    if (j == -1) continue;

                    int cj1 = tour[(j + 1) % _n];

                    double gain = dI + Distance(tour[j], cj1)
                                - Distance(ci, tour[j]) - Distance(ci1, cj1);

                    if (gain > 1e-10)
                    {
                        // Odwróć segment [i+1, j]
                        Array.Reverse(tour, i + 1, j - i);
                        tourLength -= gain;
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
/// Dane zadania przekazywane do solvera — lżejsze niż pełne gRPC TaskRequest.
/// Master wysyła współrzędne miast, nie macierz odległości.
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