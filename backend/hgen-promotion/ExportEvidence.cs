using System.Globalization;
using System.Text.Json;

namespace StockExchange.HgenPromotion;

internal static class ExportEvidence
{
    public static async Task<ExportManifest> LoadAndValidateAsync(PromotionOptions options, CancellationToken token)
    {
        var directory = options.ExportDirectory;
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory))
            throw new PromotionGateException("safety", "--exports must be an absolute path.");
        if (!Directory.Exists(directory))
            throw new PromotionGateException("checksum", "Export directory does not exist: " + directory);
        if (new DirectoryInfo(directory).LinkTarget != null)
            throw new PromotionGateException("checksum", "Export directory must not be a symlink.");

        var computedHashes = new Dictionary<string, string>(StringComparer.Ordinal);
        var evidenceFiles = new List<ExportEvidenceFile>();
        foreach (var file in PromotionConstants.ExportFileNames)
        {
            var path = Path.Combine(directory, file);
            var info = new FileInfo(path);
            if (!info.Exists)
                throw new PromotionGateException("checksum", "Missing export file: " + file);
            if (info.LinkTarget != null)
                throw new PromotionGateException("checksum", "Export file must not be a symlink: " + file);
            var hash = await RowHashing.Sha256FileAsync(path, token);
            computedHashes[file] = hash;
            evidenceFiles.Add(new ExportEvidenceFile(file, hash, info.Length));
        }

        var expectedSummary = (options.ExpectedSummarySha256 ?? "").Trim().ToLowerInvariant();
        if (expectedSummary.Length != 64 || !expectedSummary.All(Uri.IsHexDigit))
            throw new PromotionGateException("safety", "--expected-summary-sha256 must be a 64-character hex SHA-256.");
        var summaryHash = computedHashes["summary.json"];
        if (!string.Equals(summaryHash, expectedSummary, StringComparison.Ordinal))
            throw new PromotionGateException("checksum",
                $"summary.json SHA-256 mismatch: expected {expectedSummary}, got {summaryHash}.");

        if (options.Profile == PromotionProfile.Production &&
            !string.Equals(summaryHash, PromotionConstants.ProductionSummarySha256, StringComparison.Ordinal))
            throw new PromotionGateException("checksum",
                $"Production summary hash must be {PromotionConstants.ProductionSummarySha256}, got {summaryHash}.");

        using var summaryDoc = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(directory, "summary.json"), token));
        var root = RequireObject(summaryDoc.RootElement, "summary.json root");
        var planVersion = RequireString(root, "planVersion", "summary.json");
        var planHash = RequireString(root, "planHash", "summary.json");
        if (planVersion != PromotionConstants.PlanVersion)
            throw new PromotionGateException("source-mismatch", $"Unexpected planVersion: {planVersion}");
        if (planHash != PromotionConstants.PlanHash)
            throw new PromotionGateException("source-mismatch", $"Unexpected planHash: {planHash}");

        var checkpoint = RequireObject(RequireProperty(root, "checkpoint", "summary.json"), "checkpoint");
        var checkpointStage = RequireString(checkpoint, "stage", "checkpoint");
        if (checkpointStage != "complete")
            throw new PromotionGateException("source-mismatch", $"Checkpoint stage must be complete, got {checkpointStage}.");

        var verification = RequireObject(RequireProperty(root, "verification", "summary.json"), "verification");
        if (!RequireBool(verification, "passed", "verification"))
            throw new PromotionGateException("source-mismatch", "Export verification.passed must be true.");
        if (!RequireBool(root, "summaryWrittenLast", "summary.json"))
            throw new PromotionGateException("source-mismatch", "summaryWrittenLast must be true.");

        var filesArray = RequireProperty(root, "files", "summary.json");
        if (filesArray.ValueKind != JsonValueKind.Array)
            throw new PromotionGateException("source-mismatch", "summary.files must be an array.");
        var listedFiles = filesArray.EnumerateArray().Select(e => e.GetString() ?? "").ToList();
        if (listedFiles.Count != PromotionConstants.ExportFileNames.Length ||
            !new HashSet<string>(listedFiles, StringComparer.Ordinal).SetEquals(PromotionConstants.ExportFileNames))
            throw new PromotionGateException("source-mismatch", "summary.files does not list the exact export file set.");

        var fileHashesElement = RequireObject(RequireProperty(root, "fileHashes", "summary.json"), "fileHashes");
        var summaryFileHashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var prop in fileHashesElement.EnumerateObject())
            summaryFileHashes[prop.Name] = prop.Value.GetString() ?? "";
        if (!new HashSet<string>(summaryFileHashes.Keys, StringComparer.Ordinal).SetEquals(PromotionConstants.DataExportFileNames))
            throw new PromotionGateException("source-mismatch", "summary.fileHashes must contain exactly the seven data export files.");
        foreach (var file in PromotionConstants.DataExportFileNames)
        {
            if (!summaryFileHashes.TryGetValue(file, out var declared) || declared != computedHashes[file])
                throw new PromotionGateException("checksum",
                    $"Export file hash mismatch for {file}: summary declares {declared ?? "<missing>"}, actual {computedHashes[file]}.");
        }

        var totals = ReadNumericObject(RequireObject(RequireProperty(verification, "totals", "verification"), "verification.totals"), "verification.totals");
        var rootTotals = ReadNumericObject(RequireObject(RequireProperty(root, "totals", "summary.json"), "summary.totals"), "summary.totals");
        foreach (var key in PromotionConstants.RequiredTotalKeys)
        {
            if (!totals.ContainsKey(key))
                throw new PromotionGateException("source-mismatch", "Missing export total: " + key);
            if (!rootTotals.TryGetValue(key, out var rootValue) || rootValue != totals[key])
                throw new PromotionGateException("source-mismatch", "summary.totals disagrees with verification.totals for " + key);
        }

        var companyElement = RequireObject(RequireProperty(root, "company", "summary.json"), "company");
        var company = new CompanyExpectation(
            RequireString(companyElement, "name", "company"),
            RequireString(companyElement, "symbol", "company"),
            RequireString(companyElement, "sector", "company"),
            RequireLong(companyElement, "totalShares", "company"),
            RequireDecimal(companyElement, "pricePerShare", "company"),
            RequireLong(companyElement, "minimumApplicationShares", "company"),
            RequireString(companyElement, "status", "company"),
            RequireLong(companyElement, "applicationsSubmitted", "company"),
            RequireLong(companyElement, "sharesRequested", "company"),
            RequireLong(companyElement, "sharesAllotted", "company"),
            RequireDecimal(companyElement, "proceedsNpr", "company"),
            RequireDecimal(companyElement, "refundsNpr", "company"),
            RequireBool(companyElement, "oversubscribed", "company"));
        ValidateCompany(company, totals);

        if (options.Profile == PromotionProfile.Production)
            ValidateProductionProfile(summaryHash, totals, company);

        var candles = await ReadCandlesAsync(Path.Combine(directory, "daily-candles.json"), totals, token);
        if (options.Profile == PromotionProfile.Production)
        {
            if (candles.Count != 679 || candles[^1].Close != PromotionConstants.ProductionFinalClose)
                throw new PromotionGateException("source-mismatch",
                    $"Production daily-candles must end at {PromotionConstants.ProductionFinalClose} with 679 rows.");
        }

        await ValidateHoldingsExportAsync(Path.Combine(directory, "holdings.json"), totals, token);
        await ValidateApplicationsExportAsync(Path.Combine(directory, "applications.json"), totals, company, token);
        ValidateArrayCount(Path.Combine(directory, "trades.json"), "trades.json", totals["trades"]);
        ValidateArrayCount(Path.Combine(directory, "investor-ledger.json"), "investor-ledger.json", totals["ledgerEntries"]);
        ValidateArrayCount(Path.Combine(directory, "news.json"), "news.json", totals["newsItems"]);
        ValidateArrayCount(Path.Combine(directory, "actions.json"), "actions.json", totals["actions"]);

        return new ExportManifest
        {
            SummarySha256 = summaryHash,
            PlanVersion = planVersion,
            PlanHash = planHash,
            CheckpointStage = checkpointStage,
            VerificationPassed = true,
            SummaryWrittenLast = true,
            Totals = totals,
            Company = company,
            Candles = candles,
            FileHashes = computedHashes,
            Files = evidenceFiles
        };
    }

    private static void ValidateCompany(CompanyExpectation company, Dictionary<string, decimal> totals)
    {
        if (company.Symbol != PromotionConstants.Symbol)
            throw new PromotionGateException("source-mismatch", "Company symbol must be HGEN.");
        if (company.Status != "Allotted")
            throw new PromotionGateException("source-mismatch", "IPO status must be Allotted.");
        if (company.ApplicationsSubmitted != totals["ipoApplications"] ||
            company.SharesRequested != totals["ipoSharesRequested"] ||
            company.SharesAllotted != totals["ipoSharesAllotted"] ||
            company.ProceedsNpr != totals["ipoProceedsNpr"] ||
            company.RefundsNpr != totals["ipoRefundsNpr"])
            throw new PromotionGateException("source-mismatch", "Company summary disagrees with verification totals.");
        if (company.TotalShares != totals["holdingsShares"])
            throw new PromotionGateException("source-mismatch", "Company totalShares disagrees with holdingsShares.");
        if (company.Oversubscribed != (company.SharesRequested > company.TotalShares))
            throw new PromotionGateException("source-mismatch", "Company oversubscribed flag is inconsistent.");
    }

    private static void ValidateProductionProfile(string summaryHash, Dictionary<string, decimal> totals,
        CompanyExpectation company)
    {
        if (summaryHash != PromotionConstants.ProductionSummarySha256)
            throw new PromotionGateException("checksum", "Production summary hash mismatch.");
        foreach (var (key, expected) in PromotionConstants.ProductionTotals)
        {
            if (!totals.TryGetValue(key, out var actual) || actual != expected)
                throw new PromotionGateException("source-mismatch",
                    $"Production total {key} expected {expected}, got {(totals.TryGetValue(key, out var v) ? v.ToString(CultureInfo.InvariantCulture) : "<missing>")}.");
        }
        if (company.Name != PromotionConstants.ProductionCompanyName ||
            company.Sector != PromotionConstants.ProductionSector ||
            company.TotalShares != PromotionConstants.ProductionIpoShares ||
            company.PricePerShare != PromotionConstants.ProductionIpoPrice ||
            company.SharesRequested != PromotionConstants.ProductionSharesRequested ||
            company.SharesAllotted != PromotionConstants.ProductionSharesAllotted ||
            company.ProceedsNpr != PromotionConstants.ProductionProceeds ||
            company.RefundsNpr != PromotionConstants.ProductionRefunds)
            throw new PromotionGateException("source-mismatch", "Production company expectations do not match summary.");
    }

    private static async Task<List<CandleExpectation>> ReadCandlesAsync(string path, Dictionary<string, decimal> totals,
        CancellationToken token)
    {
        using var doc = JsonDocument.Parse(await File.ReadAllBytesAsync(path, token));
        var root = RequireObject(doc.RootElement, "daily-candles.json");
        if (RequireString(root, "symbol", "daily-candles") != PromotionConstants.Symbol)
            throw new PromotionGateException("source-mismatch", "daily-candles symbol must be HGEN.");
        if (RequireLong(root, "intervalSeconds", "daily-candles") != 86400)
            throw new PromotionGateException("source-mismatch", "daily-candles intervalSeconds must be 86400.");
        if (!RequireBool(root, "deep", "daily-candles"))
            throw new PromotionGateException("source-mismatch", "daily-candles deep must be true.");
        if (RequireBool(root, "inventedBars", "daily-candles"))
            throw new PromotionGateException("source-mismatch", "daily-candles inventedBars must be false.");
        var count = RequireLong(root, "count", "daily-candles");
        var array = RequireProperty(root, "candles", "daily-candles");
        if (array.ValueKind != JsonValueKind.Array)
            throw new PromotionGateException("source-mismatch", "daily-candles candles must be an array.");
        var candles = new List<CandleExpectation>();
        foreach (var item in array.EnumerateArray())
        {
            var obj = RequireObject(item, "candle");
            var startedAt = ParseUtc(RequireString(obj, "startedAt", "candle"), "candle.startedAt");
            var open = RequireDecimal(obj, "open", "candle");
            var high = RequireDecimal(obj, "high", "candle");
            var low = RequireDecimal(obj, "low", "candle");
            var close = RequireDecimal(obj, "close", "candle");
            var volume = RequireLong(obj, "volume", "candle");
            if (high < low || high < open || high < close || low > open || low > close)
                throw new PromotionGateException("source-mismatch", "daily-candles OHLC bounds are invalid.");
            candles.Add(new CandleExpectation(startedAt, open, high, low, close, volume));
        }
        if (count != candles.Count || count != totals["dailyCandles"])
            throw new PromotionGateException("source-mismatch", "daily-candles count disagrees with summary.");
        for (var i = 1; i < candles.Count; i++)
        {
            if (candles[i].StartedAtUtc <= candles[i - 1].StartedAtUtc)
                throw new PromotionGateException("source-mismatch", "daily-candles must be strictly ascending by startedAt.");
        }
        return candles;
    }

    private static async Task ValidateHoldingsExportAsync(string path, Dictionary<string, decimal> totals, CancellationToken token)
    {
        using var doc = JsonDocument.Parse(await File.ReadAllBytesAsync(path, token));
        var root = RequireObject(doc.RootElement, "holdings.json");
        if (RequireString(root, "symbol", "holdings") != PromotionConstants.Symbol)
            throw new PromotionGateException("source-mismatch", "holdings symbol must be HGEN.");
        if (RequireLong(root, "totalShares", "holdings") != totals["holdingsShares"])
            throw new PromotionGateException("source-mismatch", "holdings totalShares disagrees with summary.");
        var array = RequireProperty(root, "holdings", "holdings");
        if (array.ValueKind != JsonValueKind.Array)
            throw new PromotionGateException("source-mismatch", "holdings.holdings must be an array.");
        long count = 0, shares = 0;
        foreach (var item in array.EnumerateArray())
        {
            var obj = RequireObject(item, "holding");
            count++;
            shares += RequireLong(obj, "quantity", "holding");
            _ = RequireDecimal(obj, "averageBuyPrice", "holding");
        }
        if (count != totals["holdingsRows"] || shares != totals["holdingsShares"])
            throw new PromotionGateException("source-mismatch", "holdings export disagrees with summary totals.");
    }

    private static async Task ValidateApplicationsExportAsync(string path, Dictionary<string, decimal> totals,
        CompanyExpectation company, CancellationToken token)
    {
        using var doc = JsonDocument.Parse(await File.ReadAllBytesAsync(path, token));
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            throw new PromotionGateException("source-mismatch", "applications.json must be an array.");
        long count = 0, requested = 0, allotted = 0;
        decimal paid = 0, refund = 0;
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var obj = RequireObject(item, "application");
            count++;
            requested += RequireLong(obj, "sharesRequested", "application");
            var sharesAllotted = RequireLong(obj, "sharesAllotted", "application");
            allotted += sharesAllotted;
            var amountPaid = RequireDecimal(obj, "amountPaid", "application");
            var refundAmount = RequireDecimal(obj, "refundAmount", "application");
            paid += amountPaid;
            refund += refundAmount;
            if (refundAmount != amountPaid - sharesAllotted * company.PricePerShare)
                throw new PromotionGateException("source-mismatch", "Application refund amount disagrees with allotment.");
            if (RequireString(obj, "status", "application") != "Allotted")
                throw new PromotionGateException("source-mismatch", "Application status must be Allotted.");
        }
        if (count != totals["ipoApplications"] || requested != totals["ipoSharesRequested"] ||
            allotted != totals["ipoSharesAllotted"] || paid != totals["ipoProceedsNpr"] + totals["ipoRefundsNpr"] ||
            refund != totals["ipoRefundsNpr"])
            throw new PromotionGateException("source-mismatch", "applications.json disagrees with summary totals.");
    }

    private static void ValidateArrayCount(string path, string label, decimal expected)
    {
        var count = CountJsonArrayItems(path);
        if (count != expected)
            throw new PromotionGateException("source-mismatch", $"{label} item count {count} disagrees with summary {expected}.");
    }

    // Sync helper: Utf8JsonReader is a ref struct and cannot be used in an async method on C# 12/.NET 8.
    private static long CountJsonArrayItems(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.SequentialScan);
        var buffer = new byte[64 * 1024];
        var buffered = 0;
        var final = false;
        var state = new JsonReaderState(new JsonReaderOptions
        {
            CommentHandling = JsonCommentHandling.Disallow,
            AllowTrailingCommas = false,
            MaxDepth = 64
        });
        long count = 0;
        var depth = 0;
        var sawRoot = false;
        while (!final)
        {
            if (buffered == buffer.Length)
                Array.Resize(ref buffer, buffer.Length * 2);
            var read = stream.Read(buffer, buffered, buffer.Length - buffered);
            if (read == 0) final = true;
            buffered += read;
            var reader = new Utf8JsonReader(buffer.AsSpan(0, buffered), final, state);
            while (reader.Read())
            {
                if (!sawRoot)
                {
                    sawRoot = true;
                    if (reader.TokenType != JsonTokenType.StartArray)
                        throw new PromotionGateException("export-mismatch", Path.GetFileName(path) + " must be a JSON array.");
                }
                switch (reader.TokenType)
                {
                    case JsonTokenType.StartArray:
                        depth++;
                        break;
                    case JsonTokenType.EndArray:
                        depth--;
                        break;
                    case JsonTokenType.StartObject:
                        if (depth == 1) count++;
                        depth++;
                        break;
                    case JsonTokenType.EndObject:
                        depth--;
                        break;
                }
            }
            var consumed = checked((int)reader.BytesConsumed);
            var remaining = buffered - consumed;
            if (remaining > 0 && !final)
                Buffer.BlockCopy(buffer, consumed, buffer, 0, remaining);
            buffered = final ? 0 : remaining;
            state = reader.CurrentState;
            if (final) break;
        }
        if (!sawRoot || depth != 0)
            throw new PromotionGateException("export-mismatch", Path.GetFileName(path) + " is not a complete JSON array.");
        return count;
    }

    private static Dictionary<string, decimal> ReadNumericObject(JsonElement element, string label)
    {
        var result = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var prop in element.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.Number || !prop.Value.TryGetDecimal(out var value))
                throw new PromotionGateException("source-mismatch", $"{label}.{prop.Name} must be numeric.");
            result[prop.Name] = value;
        }
        return result;
    }

    private static JsonElement RequireProperty(JsonElement obj, string name, string label)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var value))
            throw new PromotionGateException("source-mismatch", $"{label} is missing property {name}.");
        return value;
    }

    private static JsonElement RequireObject(JsonElement element, string label)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new PromotionGateException("source-mismatch", label + " must be a JSON object.");
        return element;
    }

    private static string RequireString(JsonElement obj, string name, string label)
    {
        var value = RequireProperty(obj, name, label);
        if (value.ValueKind != JsonValueKind.String)
            throw new PromotionGateException("source-mismatch", $"{label}.{name} must be a string.");
        return value.GetString() ?? "";
    }

    private static bool RequireBool(JsonElement obj, string name, string label)
    {
        var value = RequireProperty(obj, name, label);
        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new PromotionGateException("source-mismatch", $"{label}.{name} must be a boolean.");
        return value.GetBoolean();
    }

    private static long RequireLong(JsonElement obj, string name, string label)
    {
        var value = RequireProperty(obj, name, label);
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var result))
            throw new PromotionGateException("source-mismatch", $"{label}.{name} must be an integer.");
        return result;
    }

    private static decimal RequireDecimal(JsonElement obj, string name, string label)
    {
        var value = RequireProperty(obj, name, label);
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var result))
            throw new PromotionGateException("source-mismatch", $"{label}.{name} must be a number.");
        return result;
    }

    public static DateTime ParseUtc(string text, string label)
    {
        if (!DateTime.TryParse(text, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            throw new PromotionGateException("source-mismatch", $"Invalid UTC timestamp for {label}: {text}");
        return DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
    }
}
