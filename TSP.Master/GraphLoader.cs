using System.Globalization;
using System.IO;

namespace TSP.Master;

public class TspInstance
{
    public string Name { get; set; } = "";
    public int CityCount { get; set; }
    public double[] X { get; set; } = [];
    public double[] Y { get; set; } = [];
}

public static class GraphLoader
{
    /// <summary>
    /// Ładuje plik w formacie TSPLIB (EUC_2D).
    /// Obsługuje fi10639.tsp i inne standardowe pliki.
    /// </summary>
    public static TspInstance LoadFromFile(string path)
    {
        var xs = new List<double>();
        var ys = new List<double>();
        string name = Path.GetFileNameWithoutExtension(path);
        bool reading = false;

        foreach (var line in File.ReadLines(path))
        {
            var trimmed = line.Trim();

            if (trimmed.StartsWith("NAME"))
            {
                var parts = trimmed.Split(':');
                if (parts.Length > 1) name = parts[1].Trim();
                continue;
            }

            if (trimmed == "NODE_COORD_SECTION")
            {
                reading = true;
                continue;
            }

            if (trimmed == "EOF" || trimmed == "")
            {
                if (reading) break;
                continue;
            }

            if (reading)
            {
                var parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 3)
                {
                    xs.Add(double.Parse(parts[1], CultureInfo.InvariantCulture));
                    ys.Add(double.Parse(parts[2], CultureInfo.InvariantCulture));
                }
            }
        }

        return new TspInstance
        {
            Name = name,
            CityCount = xs.Count,
            X = xs.ToArray(),
            Y = ys.ToArray()
        };
    }

    /// <summary>
    /// Oblicza długość trasy.
    /// </summary>
    public static double TourLength(int[] tour, double[] cx, double[] cy)
    {
        double total = 0;
        int n = tour.Length;
        for (int i = 0; i < n - 1; i++)
        {
            double dx = cx[tour[i]] - cx[tour[i + 1]];
            double dy = cy[tour[i]] - cy[tour[i + 1]];
            total += Math.Sqrt(dx * dx + dy * dy);
        }
        {
            double dx = cx[tour[n - 1]] - cx[tour[0]];
            double dy = cy[tour[n - 1]] - cy[tour[0]];
            total += Math.Sqrt(dx * dx + dy * dy);
        }
        return total;
    }
}