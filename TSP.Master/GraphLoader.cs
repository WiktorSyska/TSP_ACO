using System.IO;

namespace TSP.Master;

public class City
{
    public int Id { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
}

public class Graph
{
    public int CityCount { get; set; }
    public City[] Cities { get; set; } = [];
}

public static class GraphLoader
{
    public static Graph LoadFromFile(string path)
    {
        var cities = new List<City>();
        bool reading = false;

        foreach (var line in File.ReadLines(path))
        {
            var trimmed = line.Trim();

            if (trimmed == "NODE_COORD_SECTION") { reading = true; continue; }
            if (trimmed == "EOF" || trimmed == "") { reading = false; continue; }

            if (reading)
            {
                var parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 3)
                {
                    cities.Add(new City
                    {
                        Id = int.Parse(parts[0]) - 1,
                        X = double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture),
                        Y = double.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture)
                    });
                }
            }
        }

        return new Graph { CityCount = cities.Count, Cities = cities.ToArray() };
    }

    public static double[,] BuildDistanceMatrix(Graph graph)
    {
        int n = graph.CityCount;
        var dist = new double[n, n];
        for (int i = 0; i < n; i++)
            for (int j = i + 1; j < n; j++)
            {
                double dx = graph.Cities[i].X - graph.Cities[j].X;
                double dy = graph.Cities[i].Y - graph.Cities[j].Y;
                double d = Math.Sqrt(dx * dx + dy * dy);
                dist[i, j] = d;
                dist[j, i] = d;
            }
        return dist;
    }

    public static double[] FlattenMatrix(double[,] matrix, int n)
    {
        var flat = new double[n * n];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
                flat[i * n + j] = matrix[i, j];
        return flat;
    }

    public static double[,] UnflattenMatrix(IList<double> flat, int n)
    {
        var matrix = new double[n, n];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
                matrix[i, j] = flat[i * n + j];
        return matrix;
    }
}