using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using ClosedXML.Excel;

namespace TSP.Master;

public static class ComparisonChartExporter
{
    public static void Export(
        IEnumerable<string> detailsCsvPaths,
        string outputXlsxPath,
        IEnumerable<string>? labels = null)
    {
        var paths = detailsCsvPaths.ToList();
        var labelList = labels?.ToList() ?? paths.Select(ExtractLabel).ToList();

        if (paths.Count == 0)
            throw new ArgumentException("Podaj co najmniej jeden plik CSV.");

        var sessions = paths.Zip(labelList, (p, l) => LoadSession(p, l)).ToList();

        using var wb = new XLWorkbook();
        wb.Style.Font.FontName = "Calibri";
        wb.Style.Font.FontSize = 11;

        var wsData = BuildDataSheet(wb, sessions);
        BuildSummarySheet(wb, sessions);

        wb.Worksheet("Podsumowanie").Position = 1;

        wb.SaveAs(outputXlsxPath);
    }


    private class SessionData
    {
        public string Label { get; set; } = "";
        public string InstanceName { get; set; } = "";
        public string SessionId { get; set; } = "";
        public string Granularity { get; set; } = "";
        public int AntsPerRound { get; set; }
        public int IterationsPerWorker { get; set; }
        public int CityCount { get; set; }
        public int WorkerCount { get; set; }

        public List<int> Rounds { get; set; } = new();
        public List<double> BestRunning { get; set; } = new();   // narastająco
        public List<double> AvgTotalMs { get; set; } = new();
        public List<double> AvgComputeMs { get; set; } = new();
        public List<double> AvgCommMs { get; set; } = new();

        public double GlobalBest { get; set; }
        public double SessionAvgTotal { get; set; }
        public double SessionAvgCompute { get; set; }
        public double SessionAvgComm { get; set; }
        public double ComputePct { get; set; }
        public double CommPct { get; set; }
        public int TotalTasks { get; set; }
        public int FailedTasks { get; set; }
    }


    private static SessionData LoadSession(string path, string label)
    {
        var inv = CultureInfo.InvariantCulture;
        var rows = new List<Dictionary<string, string>>();

        using var sr = new StreamReader(path);
        string? headerLine = sr.ReadLine();
        if (headerLine == null) throw new InvalidDataException($"Pusty plik: {path}");

        var headers = headerLine.Split(';');
        while (!sr.EndOfStream)
        {
            var line = sr.ReadLine();
            if (string.IsNullOrWhiteSpace(line)) continue;
            var vals = line.Split(';');
            var row = new Dictionary<string, string>();
            for (int i = 0; i < headers.Length && i < vals.Length; i++)
                row[headers[i].Trim()] = vals[i].Trim();
            rows.Add(row);
        }

        double D(Dictionary<string, string> r, string col) =>
            double.TryParse(r.GetValueOrDefault(col, "0"), NumberStyles.Any, inv, out var v) ? v : 0;
        int I(Dictionary<string, string> r, string col) =>
            int.TryParse(r.GetValueOrDefault(col, "0"), out var v) ? v : 0;

        var ok = rows.Where(r => I(r, "failed") == 0).ToList();
        if (ok.Count == 0) throw new InvalidDataException($"Brak pomyślnych zadań w: {path}");

        var byRound = ok.GroupBy(r => I(r, "round"))
                        .OrderBy(g => g.Key)
                        .ToList();

        var roundNumbers = byRound.Select(g => g.Key).ToList();
        var bestPerRound = byRound.Select(g => g.Min(r => D(r, "best_length_task"))).ToList();
        var avgTotal = byRound.Select(g => g.Average(r => D(r, "total_ms"))).ToList();
        var avgCompute = byRound.Select(g => g.Average(r => D(r, "computation_ms"))).ToList();
        var avgComm = byRound.Select(g => g.Average(r => D(r, "communication_ms"))).ToList();

        // Best narastająco
        double cur = double.MaxValue;
        var bestRunning = bestPerRound.Select(b =>
        {
            if (b < cur) cur = b;
            return Math.Round(cur, 2);
        }).ToList();

        double sessAvgTotal = ok.Average(r => D(r, "total_ms"));
        double sessAvgCompute = ok.Average(r => D(r, "computation_ms"));
        double sessAvgComm = ok.Average(r => D(r, "communication_ms"));

        var first = ok[0];
        string instanceName = ExtractInstanceFromPath(path);

        return new SessionData
        {
            Label = label,
            InstanceName = instanceName,
            SessionId = ExtractSessionId(path),
            Granularity = label,
            AntsPerRound = I(first, "ant_count"),
            IterationsPerWorker = I(first, "iterations"),
            CityCount = I(first, "city_count"),
            WorkerCount = ok.Select(r => r.GetValueOrDefault("worker_id", "")).Distinct().Count(),
            Rounds = roundNumbers,
            BestRunning = bestRunning,
            AvgTotalMs = avgTotal,
            AvgComputeMs = avgCompute,
            AvgCommMs = avgComm,
            GlobalBest = bestRunning.LastOrDefault(),
            SessionAvgTotal = sessAvgTotal,
            SessionAvgCompute = sessAvgCompute,
            SessionAvgComm = sessAvgComm,
            ComputePct = sessAvgTotal > 0 ? sessAvgCompute / sessAvgTotal * 100 : 0,
            CommPct = sessAvgTotal > 0 ? sessAvgComm / sessAvgTotal * 100 : 0,
            TotalTasks = rows.Count,
            FailedTasks = rows.Count(r => I(r, "failed") == 1),
        };
    }

    private static IXLWorksheet BuildDataSheet(XLWorkbook wb, List<SessionData> sessions)
    {
        var ws = wb.Worksheets.Add("Dane");

        ws.Cell("A1").Value = "Dane surowe — agregaty per runda";
        ws.Cell("A1").Style.Font.Bold = true;
        ws.Cell("A1").Style.Font.FontSize = 13;
        ws.Range("A1:A1").Style.Font.FontColor = XLColor.FromHtml("#1F4E79");

        int col = 1; // A
        int headerRow = 3;

        var sessionColStart = new List<int>(); 

        foreach (var s in sessions)
        {
            sessionColStart.Add(col);
            int c = col;

            var sessionLabel = ws.Cell(headerRow - 1, c);
            sessionLabel.Value = s.Label;
            sessionLabel.Style.Font.Bold = true;
            sessionLabel.Style.Font.FontColor = XLColor.White;
            sessionLabel.Style.Fill.BackgroundColor = XLColor.FromHtml("#1F4E79");
            sessionLabel.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

            var mergeRange = ws.Range(headerRow - 1, c, headerRow - 1, c + 4);
            mergeRange.Merge();
            mergeRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#1F4E79");

            string[] colHeaders = { "Runda", "Best (narastająco)", "Avg Total (ms)", "Avg Obliczenia (ms)", "Avg Komunikacja (ms)" };
            for (int i = 0; i < colHeaders.Length; i++)
            {
                var cell = ws.Cell(headerRow, c + i);
                cell.Value = colHeaders[i];
                cell.Style.Font.Bold = true;
                cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#D6E4F0");
                cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                cell.Style.Border.BottomBorder = XLBorderStyleValues.Medium;
            }

            int maxRounds = s.Rounds.Count;
            for (int r = 0; r < maxRounds; r++)
            {
                int row = headerRow + 1 + r;
                ws.Cell(row, c).Value = s.Rounds[r];
                ws.Cell(row, c + 1).Value = s.BestRunning[r];
                ws.Cell(row, c + 2).Value = Math.Round(s.AvgTotalMs[r], 2);
                ws.Cell(row, c + 3).Value = Math.Round(s.AvgComputeMs[r], 2);
                ws.Cell(row, c + 4).Value = Math.Round(s.AvgCommMs[r], 2);
                if (r % 2 == 0)
                {
                    ws.Range(row, c, row, c + 4).Style.Fill.BackgroundColor = XLColor.FromHtml("#F5FAFF");
                }
            }

            ws.Range(headerRow + 1, c + 1, headerRow + maxRounds, c + 4)
              .Style.NumberFormat.Format = "#,##0.00";

            ws.Column(c).Width = 9;
            ws.Column(c + 1).Width = 20;
            ws.Column(c + 2).Width = 18;
            ws.Column(c + 3).Width = 22;
            ws.Column(c + 4).Width = 22;

            col += 6;
        }

        ws.SheetView.FreezeRows(headerRow);
        return ws;
    }
    

    private static void BuildSummarySheet(XLWorkbook wb, List<SessionData> sessions)
    {
        var ws = wb.Worksheets.Add("Podsumowanie");

        ws.Cell("A1").Value = "Porównanie sesji testowych — TSP Distributed ACS";
        ws.Cell("A1").Style.Font.Bold = true;
        ws.Cell("A1").Style.Font.FontSize = 16;
        ws.Cell("A1").Style.Font.FontColor = XLColor.FromHtml("#1F4E79");
        ws.Row(1).Height = 30;
        ws.Cell("A1").Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;

        ws.Cell("A2").Value =
            $"Instancja: {sessions[0].InstanceName}  |  Wygenerowano: {DateTime.Now:yyyy-MM-dd HH:mm}";
        ws.Cell("A2").Style.Font.Italic = true;
        ws.Cell("A2").Style.Font.FontColor = XLColor.Gray;
        ws.Row(3).Height = 8; 
        int row = 4;
        var metaHeaders = new[] { "Parametr", }.Concat(sessions.Select(s => s.Label)).ToArray();
        WriteTableRow(ws, row++, metaHeaders, isHeader: true, headerColor: "#1F4E79");

        var metaRows = new[]
        {
            new[] { "Ziarnistość" }.Concat(sessions.Select(s => s.Granularity)).ToArray(),
            new[] { "Mrówki / rundę" }.Concat(sessions.Select(s => s.AntsPerRound.ToString())).ToArray(),
            new[] { "Iteracje / worker" }.Concat(sessions.Select(s => s.IterationsPerWorker.ToString())).ToArray(),
            new[] { "Liczba miast" }.Concat(sessions.Select(s => s.CityCount.ToString())).ToArray(),
            new[] { "Workerów" }.Concat(sessions.Select(s => s.WorkerCount.ToString())).ToArray(),
            new[] { "Rund łącznie" }.Concat(sessions.Select(s => s.Rounds.Count.ToString())).ToArray(),
            new[] { "Zadań (ok/błędy)" }.Concat(sessions.Select(s => $"{s.TotalTasks - s.FailedTasks}/{s.FailedTasks}")).ToArray(),
        };

        foreach (var mr in metaRows)
            WriteTableRow(ws, row++, mr, altRow: row % 2 == 0);

        row++; 

        WriteTableRow(ws, row++, metaHeaders, isHeader: true, headerColor: "#1F3864");

        var resultRows = new[]
        {
            new[] { "Najlepsza trasa" }.Concat(sessions.Select(s => $"{s.GlobalBest:N2}")).ToArray(),
            new[] { "Śr. czas całkowity (ms)" }.Concat(sessions.Select(s => $"{s.SessionAvgTotal:N2}")).ToArray(),
            new[] { "Śr. czas obliczeń (ms)" }.Concat(sessions.Select(s => $"{s.SessionAvgCompute:N2}")).ToArray(),
            new[] { "Śr. czas komunikacji (ms)" }.Concat(sessions.Select(s => $"{s.SessionAvgComm:N2}")).ToArray(),
            new[] { "Obliczenia (% czasu)" }.Concat(sessions.Select(s => $"{s.ComputePct:N1}%")).ToArray(),
            new[] { "Komunikacja (% czasu)" }.Concat(sessions.Select(s => $"{s.CommPct:N1}%")).ToArray(),
        };

        foreach (var rr in resultRows)
            WriteTableRow(ws, row++, rr, altRow: row % 2 == 0);

        ws.Column(1).Width = 30;
        for (int s = 0; s < sessions.Count; s++)
            ws.Column(2 + s).Width = 22;

        ws.Range(4, 1, row - 1, 1 + sessions.Count)
          .Style.Border.OutsideBorder = XLBorderStyleValues.Medium;

        ws.SheetView.FreezeRows(1);
    }
    

    private static void SetSheetHeader(IXLWorksheet ws, string title, string subtitle)
    {
        ws.Cell("A1").Value = title;
        ws.Cell("A1").Style.Font.Bold = true;
        ws.Cell("A1").Style.Font.FontSize = 14;
        ws.Cell("A1").Style.Font.FontColor = XLColor.FromHtml("#1F4E79");
        ws.Row(1).Height = 26;

        ws.Cell("A2").Value = subtitle;
        ws.Cell("A2").Style.Font.Italic = true;
        ws.Cell("A2").Style.Font.FontColor = XLColor.Gray;
        ws.Cell("A2").Style.Font.FontSize = 10;
        ws.Row(3).Height = 6;
    }

    private static void WriteTableRow(IXLWorksheet ws, int row, string[] values,
        bool isHeader = false, bool altRow = false, string headerColor = "#1F4E79")
    {
        for (int c = 0; c < values.Length; c++)
        {
            var cell = ws.Cell(row, c + 1);
            cell.Value = values[c];
            if (isHeader)
            {
                cell.Style.Font.Bold = true;
                cell.Style.Font.FontColor = XLColor.White;
                cell.Style.Fill.BackgroundColor = XLColor.FromHtml(headerColor);
                cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            }
            else if (altRow)
            {
                cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#EBF5FB");
            }

            cell.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
            cell.Style.Border.BottomBorderColor = XLColor.FromHtml("#BDC3C7");
        }
    }
    
    private static string ExtractLabel(string path)
    {
        var fname = Path.GetFileNameWithoutExtension(path); 
        var m = Regex.Match(fname, @"(fine|medium|coarse|custom)", RegexOptions.IgnoreCase);
        if (m.Success) return m.Value;

        var m2 = Regex.Match(fname, @"_(\d{8}_\d{6})_");
        return m2.Success ? m2.Groups[1].Value : Path.GetFileNameWithoutExtension(path);
    }

    private static string ExtractInstanceFromPath(string path)
    {
        var fname = Path.GetFileNameWithoutExtension(path);
        var m = Regex.Match(fname, @"tsp_test_(.+?)_\d{8}");
        return m.Success ? m.Groups[1].Value : "unknown";
    }

    private static string ExtractSessionId(string path)
    {
        var fname = Path.GetFileNameWithoutExtension(path);
        var m = Regex.Match(fname, @"(\d{8}_\d{6})");
        return m.Success ? m.Groups[1].Value : "";
    }
}
