using TSP.Shared;

namespace TSP.Worker;

public class AcoResult
{
    public List<int> BestPath { get; set; } = new();
    public double BestLength { get; set; } = double.MaxValue;
}

public class AcoSolver
{
    private readonly double _alpha = 1.0;   // wpływ feromonów
    private readonly double _beta = 2.0;    // wpływ odległości
    private readonly double _evaporation = 0.5;
    private readonly Random _rng = new();

    public AcoResult Solve(TaskRequest task)
    {
        int n = task.CityCount;
        int antCount = task.AntCount;
        int iterations = task.Iterations;

        // Odtwórz macierz odległości
        var dist = new double[n, n];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
                dist[i, j] = task.DistanceFlat[i * n + j];

        // Odtwórz macierz feromonów
        var pheromone = new double[n, n];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
                pheromone[i, j] = task.PheromoneFlat[i * n + j];

        var bestResult = new AcoResult();

        for (int iter = 0; iter < iterations; iter++)
        {
            var allPaths = new List<(List<int> path, double length)>();

            for (int ant = 0; ant < antCount; ant++)
            {
                var path = BuildPath(n, dist, pheromone);
                double length = CalculatePathLength(path, dist);
                allPaths.Add((path, length));

                if (length < bestResult.BestLength)
                {
                    bestResult.BestLength = length;
                    bestResult.BestPath = new List<int>(path);
                }
            }

            // Odparowanie feromonów
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                    pheromone[i, j] *= (1 - _evaporation);

            // Depozyt feromonów
            foreach (var (path, length) in allPaths)
            {
                double deposit = 1.0 / length;
                for (int k = 0; k < path.Count - 1; k++)
                {
                    pheromone[path[k], path[k + 1]] += deposit;
                    pheromone[path[k + 1], path[k]] += deposit;
                }
                // Zamknij cykl
                pheromone[path[^1], path[0]] += deposit;
                pheromone[path[0], path[^1]] += deposit;
            }

            if (iter % 10 == 0)
                Console.WriteLine($"  [ACO] Iteracja {iter}/{iterations}, najlepsza: {bestResult.BestLength:F2}");
        }

        return bestResult;
    }

    private List<int> BuildPath(int n, double[,] dist, double[,] pheromone)
    {
        var visited = new bool[n];
        var path = new List<int>(n);

        int start = _rng.Next(n);
        path.Add(start);
        visited[start] = true;

        for (int step = 1; step < n; step++)
        {
            int current = path[^1];
            int next = SelectNext(current, visited, n, dist, pheromone);
            path.Add(next);
            visited[next] = true;
        }

        return path;
    }

    private int SelectNext(int current, bool[] visited, int n, double[,] dist, double[,] pheromone)
    {
        var probabilities = new double[n];
        double sum = 0;

        for (int j = 0; j < n; j++)
        {
            if (visited[j]) continue;

            double d = dist[current, j];
            if (d == 0) d = 0.0001;

            double tau = Math.Pow(pheromone[current, j], _alpha);
            double eta = Math.Pow(1.0 / d, _beta);
            probabilities[j] = tau * eta;
            sum += probabilities[j];
        }

        if (sum == 0)
        {
            // Fallback: wybierz losowe nieodwiedzone
            var unvisited = Enumerable.Range(0, n).Where(j => !visited[j]).ToList();
            return unvisited[_rng.Next(unvisited.Count)];
        }

        double r = _rng.NextDouble() * sum;
        double cumulative = 0;
        for (int j = 0; j < n; j++)
        {
            if (visited[j]) continue;
            cumulative += probabilities[j];
            if (cumulative >= r) return j;
        }

        // Fallback
        return Enumerable.Range(0, n).First(j => !visited[j]);
    }

    private static double CalculatePathLength(List<int> path, double[,] dist)
    {
        double total = 0;
        for (int i = 0; i < path.Count - 1; i++)
            total += dist[path[i], path[i + 1]];
        total += dist[path[^1], path[0]]; // powrót
        return total;
    }
}