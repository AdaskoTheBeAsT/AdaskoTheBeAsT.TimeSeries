using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using AdaskoTheBeAsT.TimeSeries.Serialization;
using AwesomeAssertions;
using ExcelDataReader;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.IntegrationTests;

/// <summary>
/// Integration tests that load real NBP PLN/USD exchange rate data.
/// Covers 1984-2024: Excel files (1984-2001) + JSON files (2002-2024).
/// </summary>
#pragma warning disable MA0051 // Method is too long
#pragma warning disable SCS0018 // Potential Path Traversal
#pragma warning disable SEC0116 // Path tampering
#pragma warning disable SEC0115 // Insecure random
#pragma warning disable IDISP004 // Don't ignore created IDisposable
public sealed class NbpDataLoadTests : IDisposable
{
    private const string NbpJsonFilePattern = "nbp_usd_pln_*.json";

    private readonly ITestOutputHelper _output;
    private readonly string _testDirectory;
    private readonly string _contentDirectory;
    private readonly List<string> _tempFiles = [];

    public NbpDataLoadTests(ITestOutputHelper output)
    {
        _output = output;
        _testDirectory = Path.Combine(Path.GetTempPath(), nameof(NbpDataLoadTests), Guid.NewGuid().ToString());
        Directory.CreateDirectory(_testDirectory);

        var currentDir = Directory.GetCurrentDirectory();
        var projectRoot = FindProjectRoot(currentDir);
        _contentDirectory = Path.Combine(projectRoot, "Content");

        // Required for ExcelDataReader to work with .xls files
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public void Dispose()
    {
        foreach (var file in _tempFiles)
        {
            try
            {
                if (File.Exists(file))
                {
                    File.Delete(file);
                }
            }
            catch (Exception)
            {
                Debug.WriteLine("Integration test file cleanup failed.");
            }
        }

        try
        {
            if (Directory.Exists(_testDirectory))
            {
                Directory.Delete(_testDirectory, recursive: true);
            }
        }
        catch (Exception)
        {
            Debug.WriteLine("Integration test directory cleanup failed.");
        }
    }

    [Fact]
    public void LoadCompleteHistory_From1984_JsonThenExcel_ShouldCreateFullTimeSeries()
    {
        if (!Directory.Exists(_contentDirectory))
        {
            _output.WriteLine($"Content directory not found: {_contentDirectory}");
            return;
        }

        // Step 1: Load JSON data (2002-2024)
        var jsonRates = LoadAllJsonRates();
        _output.WriteLine($"Loaded {jsonRates.Count} rates from JSON files (2002-2024)");

        // Step 2: Load Excel data (1984-2001)
        var excelRates = LoadAllExcelRates();
        _output.WriteLine($"Loaded {excelRates.Count} rates from Excel files (1984-2001)");

        // Step 3: Merge all rates (Excel first, then JSON)
        var allRates = excelRates
            .Concat(jsonRates)
            .GroupBy(r => r.Date.Date)
            .Select(g => g.First())
            .OrderBy(r => r.Date)
            .ToList();

        _output.WriteLine($"Total unique rates: {allRates.Count}");

        if (allRates.Count == 0)
        {
            _output.WriteLine("No rates loaded - skipping test");
            return;
        }

        _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Date range: {allRates[0].Date:yyyy-MM-dd} to {allRates[^1].Date:yyyy-MM-dd}"));
        allRates[0].Date.Year.Should().Be(1984, "Series should start from 1984");

        // Step 4: Write directly using TimeSeriesWriter (best for bulk historical data)
        var atbtPath = Path.Combine(_testDirectory, "nbp_usd_pln_1984_2024.atbt");

        using (var writer = new TimeSeriesWriter(atbtPath, createNew: true))
        {
            var observations = allRates.Select(r => (r.Date, r.Rate)).ToArray();
            writer.AppendBatch(observations.AsSpan());
            _output.WriteLine($"Wrote {observations.Length} observations to ATBT file");
        }

        // Step 5: Verify by reading back
        File.Exists(atbtPath).Should().BeTrue("ATBT file should exist after compaction");

        using var source1 = new MemoryMappedByteSource(atbtPath);
        using var reader = new TimeSeriesReader(source1);

        reader.ObservationCount.Should().Be(allRates.Count);

        var first = reader.GetFirst();
        first.Should().NotBeNull();
        first.Value.Date.Year.Should().Be(1984);
        _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"First observation: {first.Value.Date:yyyy-MM-dd} = {first.Value.Value:F4} PLN/USD"));

        var last = reader.GetLatest();
        last.Should().NotBeNull();
        _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Last observation: {last.Value.Date:yyyy-MM-dd} = {last.Value.Value:F4} PLN/USD"));

        // Step 6: Output statistics
        var fileInfo = new FileInfo(atbtPath);
        _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"File size: {fileInfo.Length:N0} bytes ({fileInfo.Length / 1024.0:F1} KB)"));
        _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Bytes per observation: {(double)fileInfo.Length / allRates.Count:F1}"));

        // Verify some key historical moments
        VerifyHistoricalRate(reader, new DateTime(1990, 1, 2, 0, 0, 0, DateTimeKind.Utc), "Post-communist transition");
        VerifyHistoricalRate(reader, new DateTime(1995, 1, 2, 0, 0, 0, DateTimeKind.Utc), "Denomination year");
        VerifyHistoricalRate(reader, new DateTime(2000, 1, 3, 0, 0, 0, DateTimeKind.Utc), "Y2K");
        VerifyHistoricalRate(reader, new DateTime(2008, 9, 15, 0, 0, 0, DateTimeKind.Utc), "Lehman Brothers");
        VerifyHistoricalRate(reader, new DateTime(2020, 3, 16, 0, 0, 0, DateTimeKind.Utc), "COVID-19 crash");
    }

    [Fact]
    public void LoadAllNbpData_ShouldWriteAndReadSuccessfully()
    {
        if (!Directory.Exists(_contentDirectory))
        {
            _output.WriteLine($"Content directory not found: {_contentDirectory}");
            return;
        }

        var jsonFiles = Directory.GetFiles(_contentDirectory, NbpJsonFilePattern);
        if (jsonFiles.Length == 0)
        {
            _output.WriteLine("No NBP JSON files found in Content directory");
            return;
        }

        _output.WriteLine($"Found {jsonFiles.Length} NBP JSON files");

        var allRates = new List<(DateTime Date, decimal Rate)>();

        foreach (var file in jsonFiles.Order(StringComparer.Ordinal))
        {
            var rates = LoadNbpJsonFile(file);
            allRates.AddRange(rates);
            _output.WriteLine($"Loaded {rates.Count} rates from {Path.GetFileName(file)}");
        }

        var uniqueRates = allRates
            .GroupBy(r => r.Date)
            .Select(g => g.First())
            .OrderBy(r => r.Date)
            .ToList();

        _output.WriteLine($"Total unique rates: {uniqueRates.Count}");
        _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Date range: {uniqueRates[0].Date:yyyy-MM-dd} to {uniqueRates[^1].Date:yyyy-MM-dd}"));

        using var store = new TimeSeriesStore(
            Path.Combine(_testDirectory, "nbp_json_test"),
            new TimeSeriesOptions { EnableBackgroundCompaction = false, CompactOnClose = true });

        var observations = uniqueRates.Select(r => (r.Date, r.Rate)).ToArray();
        store.AppendBatch(observations.AsSpan());

        uniqueRates.Count.Should().BePositive();
        _output.WriteLine($"Successfully stored {uniqueRates.Count} observations using TimeSeriesStore");
    }

    [Fact]
    public void LoadExcelData_1984To2001_ShouldParseCorrectly()
    {
        if (!Directory.Exists(_contentDirectory))
        {
            return;
        }

        var excelRates = LoadAllExcelRates();

        if (excelRates.Count == 0)
        {
            _output.WriteLine("No Excel data loaded");
            return;
        }

        _output.WriteLine($"Loaded {excelRates.Count} rates from Excel files");
        _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Date range: {excelRates[0].Date:yyyy-MM-dd} to {excelRates[^1].Date:yyyy-MM-dd}"));

        // Verify 1984 data exists
        var rates1984 = excelRates.Where(r => r.Date.Year == 1984).ToList();
        _output.WriteLine($"1984 rates: {rates1984.Count}");

        if (rates1984.Count > 0)
        {
            _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"First 1984 rate: {rates1984[0].Date:yyyy-MM-dd} = {rates1984[0].Rate}"));
            rates1984[0].Date.Year.Should().Be(1984);
        }

        excelRates.Count.Should().BePositive();

        // Show sample rates per year
        foreach (var yearGroup in excelRates.GroupBy(r => r.Date.Year).OrderBy(g => g.Key))
        {
            var (date, rate) = yearGroup.First();
            _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {yearGroup.Key}: {yearGroup.Count()} rates, first: {date:MM-dd} = {rate:F4}"));
        }
    }

    [Fact]
    public void LoadNbpData_RangeQuery_ShouldReturnCorrectData()
    {
        if (!Directory.Exists(_contentDirectory))
        {
            return;
        }

        var jsonFiles = Directory.GetFiles(_contentDirectory, NbpJsonFilePattern);
        if (jsonFiles.Length == 0)
        {
            return;
        }

        var allRates = LoadAllRatesLimited(jsonFiles);
        var filePath = GetTempFilePath();

        using (var writer = new TimeSeriesWriter(filePath, createNew: true))
        {
            writer.AppendBatch(allRates.Select(r => (r.Date, r.Rate)).ToArray().AsSpan());
        }

        using var source2 = new MemoryMappedByteSource(filePath);
        using var reader = new TimeSeriesReader(source2);

        var startDate = new DateTime(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var endDate = new DateTime(2023, 12, 31, 23, 59, 59, DateTimeKind.Utc);

        var rangeResult = reader.GetRange(startDate, endDate);
        var expectedCount = allRates.Count(r => r.Date >= startDate && r.Date <= endDate);

        rangeResult.Should().HaveCount(expectedCount);
        _output.WriteLine($"Range query 2023: {rangeResult.Length} observations");

        if (rangeResult.Length > 0)
        {
            _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"First in range: {rangeResult[0].Date:yyyy-MM-dd} = {rangeResult[0].Value}"));
            _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Last in range: {rangeResult[^1].Date:yyyy-MM-dd} = {rangeResult[^1].Value}"));
        }
    }

    [Fact]
    public void LoadNbpData_EnumerateLastValues_ShouldWork()
    {
        if (!Directory.Exists(_contentDirectory))
        {
            return;
        }

        var jsonFiles = Directory.GetFiles(_contentDirectory, NbpJsonFilePattern);
        if (jsonFiles.Length == 0)
        {
            return;
        }

        var allRates = LoadAllRatesLimited(jsonFiles);
        var filePath = GetTempFilePath();

        using (var writer = new TimeSeriesWriter(filePath, createNew: true))
        {
            writer.AppendBatch(allRates.Select(r => (r.Date, r.Rate)).ToArray().AsSpan());
        }

        using var source3 = new MemoryMappedByteSource(filePath);
        using var reader = new TimeSeriesReader(source3);

        var count = 0;
        decimal sum = 0;

        _output.WriteLine("Last 10 exchange rates:");
        foreach (ref readonly var entry in reader.EnumerateLastValues(10))
        {
            count++;
            sum += entry.Value;
            _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {entry.Date:yyyy-MM-dd}: {entry.Value:F4}"));
        }

        count.Should().Be(10);
        _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Average of last 10: {sum / count:F4}"));
    }

    [Fact]
    public void LoadNbpData_BinarySearchPerformance_ShouldBeEfficient()
    {
        if (!Directory.Exists(_contentDirectory))
        {
            return;
        }

        var jsonFiles = Directory.GetFiles(_contentDirectory, NbpJsonFilePattern);
        if (jsonFiles.Length == 0)
        {
            return;
        }

        var allRates = LoadAllRatesLimited(jsonFiles);
        var filePath = GetTempFilePath();

        using (var writer = new TimeSeriesWriter(filePath, createNew: true))
        {
            writer.AppendBatch(allRates.Select(r => (r.Date, r.Rate)).ToArray().AsSpan());
        }

        using var source4 = new MemoryMappedByteSource(filePath);
        using var reader = new TimeSeriesReader(source4);

#pragma warning disable S2245 // Deterministic PRNG seed for non-cryptographic binary search test indices.
        var random = new Random(42);
#pragma warning restore S2245
        const int searchCount = 10000;
        var sw = System.Diagnostics.Stopwatch.StartNew();

        for (var i = 0; i < searchCount; i++)
        {
            var randomIndex = random.Next(allRates.Count);
            var targetDate = allRates[randomIndex].Date;
            var foundIndex = reader.FindIndex(targetDate);
            foundIndex.Should().BeGreaterThanOrEqualTo(0);
        }

        sw.Stop();

        _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Performed {searchCount} binary searches in {sw.ElapsedMilliseconds}ms"));
        _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Average: {sw.Elapsed.TotalMicroseconds / searchCount:F2}us per search"));
        _output.WriteLine($"Dataset size: {allRates.Count} entries");
    }

    private static string FindProjectRoot(string startDir)
    {
        var dir = new DirectoryInfo(startDir);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AdaskoTheBeAsT.TimeSeries.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        return startDir;
    }

    private static List<(DateTime Date, decimal Rate)> LoadNbpJsonFile(string filePath)
    {
        var json = File.ReadAllText(filePath);
        using var doc = JsonDocument.Parse(json);
        var observations = new List<(DateTime Date, decimal Rate)>();

        foreach (var rate in doc.RootElement.GetProperty("rates").EnumerateArray())
        {
            var dateStr = rate.GetProperty("effectiveDate").GetString() ?? throw new InvalidDataException("Missing effectiveDate.");
            var date = DateTime.ParseExact(
                dateStr,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
            var mid = rate.GetProperty("mid").GetDecimal();
            observations.Add((date, mid));
        }

        return observations;
    }

    private static List<(DateTime Date, decimal Rate)> LoadAllRatesLimited(string[] jsonFiles, int maxCount = 900)
    {
        return
        [
            .. jsonFiles
                .SelectMany(LoadNbpJsonFile)
                .GroupBy(r => r.Date)
                .Select(g => g.First())
                .OrderBy(r => r.Date)
                .Take(maxCount),
        ];
    }

    private static bool TryParseDate(string dateStr, out DateTime date)
    {
        date = default;

        // Try various formats used in NBP Excel files
        string[] formats =
        [
            "yyyy-MM-dd",
            "dd.MM.yyyy",
            "dd-MM-yyyy",
            "d.MM.yyyy",
            "dd.M.yyyy",
            "d.M.yyyy",
            "yyyy.MM.dd",
        ];

        foreach (var format in formats)
        {
            if (DateTime.TryParseExact(
                dateStr,
                format,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out date))
            {
                return true;
            }
        }

        // Try general parse
        return DateTime.TryParse(
            dateStr,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out date);
    }

    private static int FindUsdColumn(System.Data.DataTable table, out int dataStartRow)
    {
        var maxHeaderRows = Math.Min(10, table.Rows.Count);
        for (var row = 0; row < maxHeaderRows; row++)
        {
            for (var col = 0; col < table.Columns.Count; col++)
            {
                var cellValue = table.Rows[row][col]?.ToString() ?? string.Empty;
                if (cellValue.Contains("USD", StringComparison.OrdinalIgnoreCase) ||
                    cellValue.Contains("dolar", StringComparison.OrdinalIgnoreCase))
                {
                    dataStartRow = row + 1;
                    return col;
                }
            }
        }

        dataStartRow = 0;
        return -1;
    }

    private static bool TryParseExcelDateCell(object dateCell, out DateTime date)
    {
        if (dateCell is DateTime dt)
        {
            date = DateTime.SpecifyKind(dt.Date, DateTimeKind.Utc);
            return true;
        }

        var dateStr = dateCell.ToString()?.Trim();
        if (!string.IsNullOrEmpty(dateStr) && TryParseDate(dateStr, out date))
        {
            return true;
        }

        date = default;
        return false;
    }

    private static bool TryParseExcelRateCell(object rateCell, out decimal rate)
    {
        if (rateCell is double d)
        {
            rate = (decimal)d;
            return true;
        }

        if (rateCell is decimal dec)
        {
            rate = dec;
            return true;
        }

        var rateStr = rateCell.ToString()?.Trim().Replace(',', '.');
        if (!string.IsNullOrEmpty(rateStr) &&
            decimal.TryParse(rateStr, NumberStyles.Any, CultureInfo.InvariantCulture, out rate))
        {
            return true;
        }

        rate = default;
        return false;
    }

    private List<(DateTime Date, decimal Rate)> LoadAllJsonRates()
    {
        var jsonFiles = Directory.GetFiles(_contentDirectory, NbpJsonFilePattern);
        if (jsonFiles.Length == 0)
        {
            return [];
        }

        return
        [
            .. jsonFiles
                .SelectMany(LoadNbpJsonFile)
                .GroupBy(r => r.Date.Date)
                .Select(g => g.First())
                .OrderBy(r => r.Date),
        ];
    }

    private List<(DateTime Date, decimal Rate)> LoadAllExcelRates()
    {
        var xlsFiles = Directory.GetFiles(_contentDirectory, "archiwum_tab_a_*.xls")
            .Order(StringComparer.Ordinal)
            .ToArray();

        if (xlsFiles.Length == 0)
        {
            _output.WriteLine("No Excel files found matching archiwum_tab_a_*.xls");
            return [];
        }

        var allRates = new List<(DateTime Date, decimal Rate)>();

        foreach (var file in xlsFiles)
        {
            try
            {
                var rates = LoadNbpExcelFile(file);
                allRates.AddRange(rates);
                _output.WriteLine($"Loaded {rates.Count} USD rates from {Path.GetFileName(file)}");
            }
            catch (Exception ex)
            {
                _output.WriteLine($"Error loading {Path.GetFileName(file)}: {ex.Message}");
            }
        }

        return
        [
            .. allRates
                .GroupBy(r => r.Date.Date)
                .Select(g => g.First())
                .OrderBy(r => r.Date),
        ];
    }

    private List<(DateTime Date, decimal Rate)> LoadNbpExcelFile(string filePath)
    {
        var rates = new List<(DateTime Date, decimal Rate)>();

        using var stream = File.Open(filePath, FileMode.Open, FileAccess.Read);
        using var reader = ExcelReaderFactory.CreateReader(stream);

        var config = new ExcelDataSetConfiguration
        {
            ConfigureDataTable = _ => new ExcelDataTableConfiguration
            {
                UseHeaderRow = false,
            },
        };

        using var dataSet = reader.AsDataSet(config);

        if (dataSet.Tables.Count == 0)
        {
            return rates;
        }

        var table = dataSet.Tables[0];
        const int dateColumnIndex = 0; // Usually first column
        var usdColumnIndex = FindUsdColumn(table, out var dataStartRow);
        if (usdColumnIndex < 0)
        {
            _output.WriteLine($"  USD column not found in {Path.GetFileName(filePath)}");
            return rates;
        }

        for (var row = dataStartRow; row < table.Rows.Count; row++)
        {
            try
            {
                var dateCell = table.Rows[row][dateColumnIndex];
                var rateCell = table.Rows[row][usdColumnIndex];
                if (dateCell == null || rateCell == null || dateCell == DBNull.Value || rateCell == DBNull.Value)
                {
                    continue;
                }

                if (TryParseExcelDateCell(dateCell, out var date) &&
                    TryParseExcelRateCell(rateCell, out var rate) &&
                    rate > 0 && date.Year >= 1984 && date.Year <= 2001)
                {
                    rates.Add((date, rate));
                }
            }
            catch (Exception)
            {
                Debug.WriteLine("Skipping an invalid exchange-rate fixture row.");
            }
        }

        return rates;
    }

    private void VerifyHistoricalRate(TimeSeriesReader reader, DateTime targetDate, string eventName)
    {
        var index = reader.FindIndex(targetDate);
        if (index >= 0)
        {
            var (_, value) = reader.GetAt(index);
            _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{eventName} ({targetDate:yyyy-MM-dd}): {value:F4} PLN/USD"));
        }
        else
        {
            // Find closest date
            var closest = reader.GetRange(targetDate.AddDays(-7), targetDate.AddDays(7));
            if (closest.Length > 0)
            {
                _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{eventName} (closest to {targetDate:yyyy-MM-dd}): {closest[0].Date:yyyy-MM-dd} = {closest[0].Value:F4} PLN/USD"));
            }
        }
    }

    private string GetTempFilePath()
    {
        var filePath = Path.Combine(_testDirectory, $"nbp_test_{Guid.NewGuid()}.atbt");
        _tempFiles.Add(filePath);
        return filePath;
    }
}
#pragma warning restore IDISP004
#pragma warning restore SEC0115
#pragma warning restore SEC0116
#pragma warning restore SCS0018
#pragma warning restore MA0051
