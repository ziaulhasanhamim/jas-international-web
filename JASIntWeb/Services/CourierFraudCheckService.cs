using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Hybrid;

namespace JASIntWeb.Services;

public sealed record CourierFraudCredentials(
    string BdCourierApiUrl,
    string? BdCourierApiKey,
    string? SteadfastApiKey,
    string? SteadfastSecretKey,
    string? PathaoEmail,
    string? PathaoPassword,
    string? PathaoAccessToken,
    string? RedxAccessToken)
{
    public bool HasBdCourier => !string.IsNullOrWhiteSpace(BdCourierApiKey);
    public bool HasSteadfast => !string.IsNullOrWhiteSpace(SteadfastApiKey) && !string.IsNullOrWhiteSpace(SteadfastSecretKey);
    public bool HasPathao => !string.IsNullOrWhiteSpace(PathaoAccessToken)
        || (!string.IsNullOrWhiteSpace(PathaoEmail) && !string.IsNullOrWhiteSpace(PathaoPassword));
    public bool HasRedx => !string.IsNullOrWhiteSpace(RedxAccessToken);

    public int ConfiguredExternalProviderCount =>
        (HasBdCourier ? 1 : 0) + (HasSteadfast ? 1 : 0) + (HasPathao ? 1 : 0) + (HasRedx ? 1 : 0);
}

public sealed record CourierProviderStat(
    string ProviderKey,
    string ProviderName,
    string SourceLabel,
    string Status,
    int TotalParcels,
    int DeliveredParcels,
    int CancelledParcels,
    decimal? SuccessRate,
    string? Rating = null,
    string? ErrorMessage = null);

public sealed record StoreCustomerHistorySummary(
    int OrderCount,
    int DeliveredCount,
    int CancelledCount,
    int ActiveCount,
    decimal TotalSpent,
    DateTimeOffset? LastOrderAt,
    bool IsVip,
    string? ContactNotes,
    string CustomerKey);

public sealed record CourierFraudReport(
    string NormalizedPhone,
    DateTimeOffset CheckedAtUtc,
    bool FromCache,
    string RiskLevel,
    string RiskBadgeClass,
    string Recommendation,
    int TotalParcels,
    int TotalDelivered,
    int TotalCancelled,
    decimal? OverallSuccessRate,
    StoreCustomerHistorySummary StoreHistory,
    IReadOnlyList<CourierProviderStat> Couriers,
    int ConfiguredExternalProviders)
{
    public bool IsInvalidPhone => string.IsNullOrEmpty(NormalizedPhone);
}

public sealed partial class CourierFraudCheckService(
    HttpClient http,
    IDbContextFactory<AppDbContext> dbFactory,
    HybridCache cache,
    IConfiguration configuration,
    ILogger<CourierFraudCheckService> logger)
{
    public const string DefaultBdCourierApiUrl = "https://api.bdcourier.com/courier-check";
    private const string SteadfastScoreUrlPrefix = "https://portal.packzy.com/api/v1/fraud_check/score/";
    private const string PathaoSuccessUrl = "https://merchant.pathao.com/api/v1/user/success";
    private const string PathaoLoginUrl = "https://merchant.pathao.com/api/v1/login";
    private const string RedxCustomerRatePrefix = "https://redx.com.bd/api/redx_se/admin/parcel/customer-success-return-rate?phoneNumber=88";

    [GeneratedRegex(@"^01[3-9]\d{8}$")]
    private static partial Regex BdMobileRegex();

    public static string? NormalizeBangladeshPhone(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var digits = new string(raw.Where(char.IsDigit).ToArray());
        if (digits.StartsWith("8801", StringComparison.Ordinal) && digits.Length == 13)
        {
            digits = digits[2..];
        }
        else if (digits.StartsWith("88", StringComparison.Ordinal) && digits.Length == 13 && digits[2..].StartsWith("01", StringComparison.Ordinal))
        {
            digits = digits[2..];
        }

        return BdMobileRegex().IsMatch(digits) ? digits : null;
    }

    public async Task<CourierFraudCredentials> GetCredentialsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var settings = await db.DeliverySettings.AsNoTracking().FirstOrDefaultAsync(ct);
        return ResolveCredentials(settings?.Customization, configuration);
    }

    public static CourierFraudCredentials ResolveCredentials(AppCustomization? custom, IConfiguration config)
    {
        static string? Pick(params string?[] candidates) =>
            candidates.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

        return new CourierFraudCredentials(
            BdCourierApiUrl: Pick(custom?.BdCourierApiUrl, config["CourierFraud:BdCourierApiUrl"], DefaultBdCourierApiUrl)!,
            BdCourierApiKey: Pick(custom?.BdCourierApiKey, config["CourierFraud:BdCourierApiKey"], config["BDCOURIER_API_KEY"]),
            SteadfastApiKey: Pick(custom?.SteadfastApiKey, config["CourierFraud:SteadfastApiKey"], config["STEADFAST_API_KEY"]),
            SteadfastSecretKey: Pick(custom?.SteadfastSecretKey, config["CourierFraud:SteadfastSecretKey"], config["STEADFAST_SECRET_KEY"]),
            PathaoEmail: Pick(custom?.PathaoEmail, config["CourierFraud:PathaoEmail"], config["PATHAO_EMAIL"]),
            PathaoPassword: Pick(custom?.PathaoPassword, config["CourierFraud:PathaoPassword"], config["PATHAO_PASSWORD"]),
            PathaoAccessToken: Pick(custom?.PathaoAccessToken, config["CourierFraud:PathaoAccessToken"], config["PATHAO_ACCESS_TOKEN"]),
            RedxAccessToken: Pick(custom?.RedxAccessToken, config["CourierFraud:RedxAccessToken"], config["REDX_ACCESS_TOKEN"]));
    }

    public async Task<CourierFraudReport> CheckPhoneAsync(string? rawPhone, bool forceRefresh = false, CancellationToken ct = default)
    {
        var normalized = NormalizeBangladeshPhone(rawPhone);
        if (normalized is null)
        {
            return new CourierFraudReport(
                NormalizedPhone: "",
                CheckedAtUtc: DateTimeOffset.UtcNow,
                FromCache: false,
                RiskLevel: "Invalid Phone",
                RiskBadgeClass: "badge-slate",
                Recommendation: "Enter a valid 11-digit Bangladeshi mobile number starting with 01 (e.g. 01712345678).",
                TotalParcels: 0,
                TotalDelivered: 0,
                TotalCancelled: 0,
                OverallSuccessRate: null,
                StoreHistory: new(0, 0, 0, 0, 0m, null, false, null, ""),
                Couriers: [],
                ConfiguredExternalProviders: 0);
        }

        var credentials = await GetCredentialsAsync(ct);
        var storeHistoryTask = LoadStoreHistoryAsync(normalized, ct);

        IReadOnlyList<CourierProviderStat> externalStats;
        var fromCache = false;
        var cacheKey = $"courier-fraud:{normalized}:{credentials.ConfiguredExternalProviderCount}";

        if (credentials.ConfiguredExternalProviderCount == 0)
        {
            externalStats = [];
        }
        else if (forceRefresh)
        {
            externalStats = await QueryAllConfiguredCouriersAsync(normalized, credentials, ct);
            await cache.SetAsync(
                cacheKey,
                externalStats.ToList(),
                new HybridCacheEntryOptions { Expiration = TimeSpan.FromMinutes(15), LocalCacheExpiration = TimeSpan.FromMinutes(15) },
                cancellationToken: ct);
        }
        else
        {
            var missed = false;
            externalStats = await cache.GetOrCreateAsync(
                cacheKey,
                async token =>
                {
                    missed = true;
                    return (await QueryAllConfiguredCouriersAsync(normalized, credentials, token)).ToList();
                },
                new HybridCacheEntryOptions { Expiration = TimeSpan.FromMinutes(15), LocalCacheExpiration = TimeSpan.FromMinutes(15) },
                cancellationToken: ct);
            fromCache = !missed;
        }

        var storeHistory = await storeHistoryTask;
        return BuildReport(normalized, DateTimeOffset.UtcNow, fromCache, credentials.ConfiguredExternalProviderCount, storeHistory, externalStats);
    }

    public static CourierFraudReport BuildReport(
        string normalizedPhone,
        DateTimeOffset checkedAtUtc,
        bool fromCache,
        int configuredExternalProviders,
        StoreCustomerHistorySummary storeHistory,
        IReadOnlyList<CourierProviderStat> externalStats)
    {
        // Deduplicate by ProviderKey when both a direct courier API (Steadfast/Pathao/RedX) and BD Courier return rows.
        // Direct API stats take precedence for summary totals if they returned Status == "ok".
        var directOkKeys = externalStats
            .Where(s => s.SourceLabel != "BD Courier" && s.Status == "ok")
            .Select(s => s.ProviderKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var summaryRows = externalStats
            .Where(s => s.Status == "ok" && !(s.SourceLabel == "BD Courier" && directOkKeys.Contains(s.ProviderKey)))
            .ToList();

        var totalDelivered = summaryRows.Sum(r => r.DeliveredParcels);
        var totalCancelled = summaryRows.Sum(r => r.CancelledParcels);
        var totalParcels = summaryRows.Sum(r => r.TotalParcels);
        if (totalParcels == 0 && (totalDelivered > 0 || totalCancelled > 0))
        {
            totalParcels = totalDelivered + totalCancelled;
        }

        var effectiveTotal = totalParcels + storeHistory.DeliveredCount + storeHistory.CancelledCount;
        var effectiveDelivered = totalDelivered + storeHistory.DeliveredCount;
        var effectiveCancelled = totalCancelled + storeHistory.CancelledCount;

        decimal? overallRate = totalParcels > 0
            ? Math.Round(totalDelivered * 100m / totalParcels, 1)
            : (effectiveTotal > 0 ? Math.Round(effectiveDelivered * 100m / effectiveTotal, 1) : null);

        var (riskLevel, badgeClass, recommendation) = EvaluateRisk(
            configuredExternalProviders,
            externalStats,
            totalParcels,
            totalDelivered,
            totalCancelled,
            overallRate,
            storeHistory);

        return new CourierFraudReport(
            NormalizedPhone: normalizedPhone,
            CheckedAtUtc: checkedAtUtc,
            FromCache: fromCache,
            RiskLevel: riskLevel,
            RiskBadgeClass: badgeClass,
            Recommendation: recommendation,
            TotalParcels: totalParcels,
            TotalDelivered: totalDelivered,
            TotalCancelled: totalCancelled,
            OverallSuccessRate: overallRate,
            StoreHistory: storeHistory,
            Couriers: externalStats,
            ConfiguredExternalProviders: configuredExternalProviders);
    }

    private static (string RiskLevel, string BadgeClass, string Recommendation) EvaluateRisk(
        int configuredExternalProviders,
        IReadOnlyList<CourierProviderStat> externalStats,
        int externalTotal,
        int externalDelivered,
        int externalCancelled,
        decimal? overallRate,
        StoreCustomerHistorySummary store)
    {
        var hasHighRiskRating = externalStats.Any(s =>
            s.Status == "ok"
            && (string.Equals(s.Rating, "high", StringComparison.OrdinalIgnoreCase)
                || string.Equals(s.Rating, "high_risk", StringComparison.OrdinalIgnoreCase)
                || string.Equals(s.Rating, "fraud", StringComparison.OrdinalIgnoreCase)));

        if (externalTotal == 0 && store.OrderCount == 0)
        {
            if (configuredExternalProviders == 0)
            {
                return ("Not Configured", "badge-slate",
                    "No past JAS Store orders for this number. Configure Steadfast, Pathao, RedX, or BD Courier API credentials to view nationwide delivery ratios.");
            }

            var hasErrors = externalStats.Any(s => s.Status == "error");
            return hasErrors
                ? ("Check Unavailable", "badge-amber", "One or more courier API requests failed. Review credentials or retry below.")
                : ("New / No History", "badge-blue", "No courier parcel history found across connected providers. Confirm address and advance rules by phone.");
        }

        if (externalTotal == 0 && store.OrderCount > 0)
        {
            if (store.CancelledCount >= 2 && store.CancelledCount > store.DeliveredCount)
            {
                return ("High Risk", "badge-rose",
                    $"Internal store history shows {store.CancelledCount} cancelled out of {store.OrderCount} orders. Require full delivery/advance payment.");
            }
            if (store.DeliveredCount > 0)
            {
                return ("Trusted (Store)", "badge-emerald",
                    $"Repeat JAS International buyer ({store.DeliveredCount} delivered, {store.CancelledCount} cancelled). External courier APIs {(configuredExternalProviders == 0 ? "not configured" : "reported 0 parcels")}.");
            }
            return ("Store History Only", "badge-blue",
                $"{store.OrderCount} order(s) recorded in JAS Store ({store.ActiveCount} active). Connect external courier APIs for nationwide history.");
        }

        var combinedSuccess = overallRate ?? (externalTotal > 0 ? Math.Round(externalDelivered * 100m / externalTotal, 1) : 0m);

        if (hasHighRiskRating || combinedSuccess < 60m || (externalCancelled >= 3 && combinedSuccess < 75m))
        {
            return ("High Risk", "badge-rose",
                $"High return/cancellation ratio ({combinedSuccess:0.#}% delivered across {externalTotal} parcels). Require advance bKash payment and confirm by phone before dispatch.");
        }

        if (combinedSuccess < 82m || (externalTotal <= 2 && externalCancelled >= 1))
        {
            return ("Moderate Caution", "badge-amber",
                $"Mixed delivery history ({combinedSuccess:0.#}% success, {externalCancelled} cancelled out of {externalTotal}). Verify shipping details on phone and collect advance.");
        }

        if (externalTotal >= 3 && combinedSuccess >= 85m)
        {
            return ("Low Risk", "badge-emerald",
                $"Strong courier delivery record ({combinedSuccess:0.#}% success across {externalTotal} parcels). Safe for standard COD/advance policy.");
        }

        return ("Low Risk", "badge-emerald",
            $"Positive delivery history ({combinedSuccess:0.#}% success across {externalTotal} parcels).");
    }

    private async Task<StoreCustomerHistorySummary> LoadStoreHistoryAsync(string normalizedPhone, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var variants = new[] { normalizedPhone, "88" + normalizedPhone, "+88" + normalizedPhone };

        var orders = await db.Orders.AsNoTracking()
            .Where(o => o.DeliveryAddress != null && variants.Contains(o.DeliveryAddress.PhoneNumber))
            .Select(o => new { o.Status, o.Total, o.CreatedAt })
            .ToListAsync(ct);

        var contact = await db.CustomerContacts.AsNoTracking()
            .FirstOrDefaultAsync(c => c.NormalizedPhone == normalizedPhone, ct);

        return new StoreCustomerHistorySummary(
            OrderCount: orders.Count,
            DeliveredCount: orders.Count(o => o.Status == OrderStatus.Delivered),
            CancelledCount: orders.Count(o => o.Status == OrderStatus.Cancelled),
            ActiveCount: orders.Count(o => o.Status is OrderStatus.Pending or OrderStatus.Processing or OrderStatus.InTransit),
            TotalSpent: orders.Where(o => o.Status != OrderStatus.Cancelled).Sum(o => o.Total),
            LastOrderAt: orders.OrderByDescending(o => o.CreatedAt).Select(o => (DateTimeOffset?)o.CreatedAt).FirstOrDefault(),
            IsVip: contact?.IsVip ?? false,
            ContactNotes: contact?.Notes,
            CustomerKey: $"p-{normalizedPhone}");
    }

    private async Task<IReadOnlyList<CourierProviderStat>> QueryAllConfiguredCouriersAsync(
        string normalizedPhone,
        CourierFraudCredentials creds,
        CancellationToken ct)
    {
        List<Task<IReadOnlyList<CourierProviderStat>>> tasks = [];

        if (creds.HasBdCourier)
        {
            tasks.Add(QueryBdCourierAsync(normalizedPhone, creds.BdCourierApiUrl, creds.BdCourierApiKey!, ct));
        }

        if (creds.HasSteadfast)
        {
            tasks.Add(QuerySteadfastAsync(normalizedPhone, creds.SteadfastApiKey!, creds.SteadfastSecretKey!, ct));
        }

        if (creds.HasPathao)
        {
            tasks.Add(QueryPathaoAsync(normalizedPhone, creds, ct));
        }

        if (creds.HasRedx)
        {
            tasks.Add(QueryRedxAsync(normalizedPhone, creds.RedxAccessToken!, ct));
        }

        if (tasks.Count == 0) return [];

        var groups = await Task.WhenAll(tasks);
        return groups.SelectMany(x => x).ToList();
    }

    private async Task<IReadOnlyList<CourierProviderStat>> QuerySteadfastAsync(
        string phone, string apiKey, string secretKey, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, SteadfastScoreUrlPrefix + phone);
            req.Headers.TryAddWithoutValidation("Api-Key", apiKey);
            req.Headers.TryAddWithoutValidation("Secret-Key", secretKey);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var res = await http.SendAsync(req, ct);
            var body = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
            {
                return [new("steadfast", "Steadfast Courier", "Direct API", "error", 0, 0, 0, null, null, $"HTTP {(int)res.StatusCode}")];
            }

            return [ParseSteadfastScore(body)];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Steadfast fraud check failed for {Phone}", phone);
            return [new("steadfast", "Steadfast Courier", "Direct API", "error", 0, 0, 0, null, null, ex.Message)];
        }
    }

    private async Task<IReadOnlyList<CourierProviderStat>> QueryPathaoAsync(
        string phone, CourierFraudCredentials creds, CancellationToken ct)
    {
        try
        {
            var token = creds.PathaoAccessToken;
            if (string.IsNullOrWhiteSpace(token)
                && !string.IsNullOrWhiteSpace(creds.PathaoEmail)
                && !string.IsNullOrWhiteSpace(creds.PathaoPassword))
            {
                token = await GetOrLoginPathaoTokenAsync(creds.PathaoEmail, creds.PathaoPassword, ct);
            }

            if (string.IsNullOrWhiteSpace(token))
            {
                return [new("pathao", "Pathao Courier", "Direct API", "error", 0, 0, 0, null, null, "Pathao authentication failed")];
            }

            using var req = new HttpRequestMessage(HttpMethod.Post, PathaoSuccessUrl);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", StripBearer(token));
            req.Content = JsonContent.Create(new { phone });

            using var res = await http.SendAsync(req, ct);
            var body = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
            {
                return [new("pathao", "Pathao Courier", "Direct API", "error", 0, 0, 0, null, null, $"HTTP {(int)res.StatusCode}")];
            }

            return [ParsePathaoSuccess(body)];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Pathao fraud check failed for {Phone}", phone);
            return [new("pathao", "Pathao Courier", "Direct API", "error", 0, 0, 0, null, null, ex.Message)];
        }
    }

    private async Task<string?> GetOrLoginPathaoTokenAsync(string email, string password, CancellationToken ct)
    {
        return await cache.GetOrCreateAsync(
            $"pathao-merchant-token:{email.ToLowerInvariant()}",
            async token =>
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, PathaoLoginUrl)
                {
                    Content = JsonContent.Create(new { username = email, password })
                };
                using var res = await http.SendAsync(req, token);
                if (!res.IsSuccessStatusCode) return null;
                var json = await res.Content.ReadAsStringAsync(token);
                using var doc = JsonDocument.Parse(json);
                return ReadString(doc.RootElement, "access_token", "token")
                    ?? (doc.RootElement.TryGetProperty("data", out var d) ? ReadString(d, "access_token", "token") : null);
            },
            new HybridCacheEntryOptions { Expiration = TimeSpan.FromHours(6), LocalCacheExpiration = TimeSpan.FromHours(6) },
            cancellationToken: ct);
    }

    private async Task<IReadOnlyList<CourierProviderStat>> QueryRedxAsync(string phone, string tokenOrCookie, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, RedxCustomerRatePrefix + phone);
            var trimmed = tokenOrCookie.Trim();
            if (trimmed.Contains('=', StringComparison.Ordinal) && !trimmed.StartsWith("eyJ", StringComparison.Ordinal))
            {
                req.Headers.TryAddWithoutValidation("Cookie", trimmed);
            }
            else
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", StripBearer(trimmed));
            }
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var res = await http.SendAsync(req, ct);
            var body = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
            {
                return [new("redx", "RedX Logistics", "Direct API", "error", 0, 0, 0, null, null, $"HTTP {(int)res.StatusCode}")];
            }

            return [ParseRedxRate(body)];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "RedX fraud check failed for {Phone}", phone);
            return [new("redx", "RedX Logistics", "Direct API", "error", 0, 0, 0, null, null, ex.Message)];
        }
    }

    private async Task<IReadOnlyList<CourierProviderStat>> QueryBdCourierAsync(
        string phone, string apiUrl, string apiKey, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, apiUrl);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", StripBearer(apiKey));
            req.Headers.TryAddWithoutValidation("X-API-Key", apiKey);
            req.Content = JsonContent.Create(new { phone });

            using var res = await http.SendAsync(req, ct);
            var body = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
            {
                return [new("bdcourier", "BD Courier API", "BD Courier", "error", 0, 0, 0, null, null, $"HTTP {(int)res.StatusCode}")];
            }

            return ParseBdCourierResponse(body);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "BD Courier API check failed for {Phone}", phone);
            return [new("bdcourier", "BD Courier API", "BD Courier", "error", 0, 0, 0, null, null, ex.Message)];
        }
    }

    public static CourierProviderStat ParseSteadfastScore(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var delivered = ReadInt(root, "delivered_count", "total_delivered", "success_parcel", "success") ?? 0;
        var cancelled = ReadInt(root, "cancelled_count", "total_cancelled", "cancelled_parcel", "cancel") ?? 0;
        var total = ReadInt(root, "total_parcels", "total_parcel", "total") ?? (delivered + cancelled);
        var deliveryRatio = ReadDecimal(root, "delivery_ratio", "success_ratio", "successRate");
        var cancelRatio = ReadDecimal(root, "cancellation_ratio", "return_ratio");
        if (!deliveryRatio.HasValue && cancelRatio.HasValue && total > 0)
        {
            deliveryRatio = Math.Max(0m, 100m - cancelRatio.Value);
        }
        if (!deliveryRatio.HasValue && total > 0)
        {
            deliveryRatio = Math.Round(delivered * 100m / total, 1);
        }

        var band = ReadString(root, "volume_band", "status");
        var status = total > 0 || deliveryRatio.HasValue ? "ok" : "no_data";
        return new("steadfast", "Steadfast Courier", "Direct API", status, total, delivered, cancelled, deliveryRatio, band);
    }

    public static CourierProviderStat ParsePathaoSuccess(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var node = doc.RootElement;
        if (node.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
        {
            node = data.TryGetProperty("customer", out var cust) && cust.ValueKind == JsonValueKind.Object ? cust : data;
        }

        var delivered = ReadInt(node, "successful_delivery", "delivered", "success_parcel", "success") ?? 0;
        var total = ReadInt(node, "total_delivery", "total_parcel", "total") ?? delivered;
        var cancelled = ReadInt(node, "cancelled_delivery", "returned", "cancelled_parcel", "cancel") ?? Math.Max(0, total - delivered);
        if (total == 0 && (delivered > 0 || cancelled > 0)) total = delivered + cancelled;

        var rate = ReadDecimal(node, "success_rate", "success_ratio", "delivery_ratio")
            ?? (total > 0 ? Math.Round(delivered * 100m / total, 1) : null);
        var rating = ReadString(node, "customer_rating", "risk_level", "rating");
        var status = total > 0 || rate.HasValue || !string.IsNullOrWhiteSpace(rating) ? "ok" : "no_data";

        return new("pathao", "Pathao Courier", "Direct API", status, total, delivered, cancelled, rate, rating);
    }

    public static CourierProviderStat ParseRedxRate(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var node = doc.RootElement;
        if (node.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
        {
            node = data;
        }

        var delivered = ReadInt(node, "deliveredParcels", "delivered", "success_parcel", "success") ?? 0;
        var cancelled = ReadInt(node, "returnedParcels", "returned", "cancelled_parcel", "cancel") ?? 0;
        var total = ReadInt(node, "totalParcels", "total_parcel", "total") ?? (delivered + cancelled);
        var rate = ReadDecimal(node, "deliveryPercentage", "success_rate", "success_ratio")
            ?? (total > 0 ? Math.Round(delivered * 100m / total, 1) : null);
        var returnRate = ReadDecimal(node, "returnPercentage");
        if (!rate.HasValue && returnRate.HasValue && total > 0)
        {
            rate = Math.Max(0m, 100m - returnRate.Value);
        }

        var status = total > 0 || rate.HasValue ? "ok" : "no_data";
        return new("redx", "RedX Logistics", "Direct API", status, total, delivered, cancelled, rate);
    }

    public static IReadOnlyList<CourierProviderStat> ParseBdCourierResponse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var dataNode = root;

        if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
        {
            dataNode = data;
            if (data.TryGetProperty("Summaries", out var summaries) && summaries.ValueKind == JsonValueKind.Object)
            {
                dataNode = summaries;
            }
        }
        else if (root.TryGetProperty("courierData", out var courierData) && courierData.ValueKind == JsonValueKind.Object)
        {
            dataNode = courierData;
        }

        List<CourierProviderStat> list = [];
        if (dataNode.ValueKind != JsonValueKind.Object) return list;

        foreach (var prop in dataNode.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.Object) continue;
            if (string.Equals(prop.Name, "summary", StringComparison.OrdinalIgnoreCase)
                || string.Equals(prop.Name, "totalSummary", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var item = prop.Value;
            var key = NormalizeProviderKey(prop.Name);
            var displayName = ReadString(item, "name") ?? FormatProviderName(prop.Name);
            var delivered = ReadInt(item, "success_parcel", "delivered", "success", "successful_delivery") ?? 0;
            var cancelled = ReadInt(item, "cancelled_parcel", "cancel", "returned", "cancelled") ?? 0;
            var total = ReadInt(item, "total_parcel", "total", "total_delivery") ?? (delivered + cancelled);
            var ratio = ReadDecimal(item, "success_ratio", "success_rate", "successRate")
                ?? (total > 0 ? Math.Round(delivered * 100m / total, 1) : null);
            var rating = ReadString(item, "customer_rating", "risk_level", "rating");
            var status = total > 0 || ratio.HasValue || !string.IsNullOrWhiteSpace(rating) ? "ok" : "no_data";

            list.Add(new(key, displayName, "BD Courier", status, total, delivered, cancelled, ratio, rating));
        }

        return list;
    }

    private static string NormalizeProviderKey(string raw)
    {
        var lower = raw.Trim().ToLowerInvariant();
        if (lower.Contains("steadfast")) return "steadfast";
        if (lower.Contains("pathao")) return "pathao";
        if (lower.Contains("redx")) return "redx";
        if (lower.Contains("paperfly")) return "paperfly";
        if (lower.Contains("carrybee")) return "carrybee";
        if (lower.Contains("parceldex")) return "parceldex";
        return lower;
    }

    private static string FormatProviderName(string raw) => NormalizeProviderKey(raw) switch
    {
        "steadfast" => "Steadfast Courier",
        "pathao" => "Pathao Courier",
        "redx" => "RedX Logistics",
        "paperfly" => "Paperfly Courier",
        "carrybee" => "Carrybee",
        "parceldex" => "Parceldex",
        _ => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(raw.Replace('_', ' ').ToLowerInvariant())
    };

    private static string StripBearer(string token)
    {
        var trimmed = token.Trim();
        return trimmed.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? trimmed["Bearer ".Length..].Trim()
            : trimmed;
    }

    private static int? ReadInt(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (!obj.TryGetProperty(name, out var prop)) continue;
            if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var val)) return val;
            if (prop.ValueKind == JsonValueKind.String && int.TryParse(prop.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)) return parsed;
        }
        return null;
    }

    private static decimal? ReadDecimal(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (!obj.TryGetProperty(name, out var prop)) continue;
            if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDecimal(out var val)) return val;
            if (prop.ValueKind == JsonValueKind.String)
            {
                var str = prop.GetString()?.Trim().TrimEnd('%');
                if (decimal.TryParse(str, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)) return parsed;
            }
        }
        return null;
    }

    private static string? ReadString(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (!obj.TryGetProperty(name, out var prop)) continue;
            if (prop.ValueKind == JsonValueKind.String)
            {
                var value = prop.GetString();
                if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
            }
        }
        return null;
    }
}
