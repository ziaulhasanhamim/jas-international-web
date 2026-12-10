namespace JASIntWeb.Services;

public sealed record BiDateRange(string Preset, DateOnly Start, DateOnly End, DateTimeOffset StartUtc, DateTimeOffset EndUtc);

public sealed record ProfitLossSummary(
    int DeliveredOrders,
    int UnitsSold,
    decimal GrossProductSales,
    decimal DiscountsGiven,
    decimal NetProductSales,
    decimal DeliveryFeesCollected,
    decimal TotalRevenue,
    decimal CostOfGoodsSold,
    decimal GrossProfit,
    decimal GrossMarginPct,
    decimal AverageOrderValue,
    int CancelledOrdersInRange,
    decimal CancelledOrderValue);

public sealed record MonthlyPnlRow(
    int Year,
    int Month,
    string MonthLabel,
    int Orders,
    int Units,
    decimal NetSales,
    decimal Discounts,
    decimal DeliveryFees,
    decimal Cost,
    decimal GrossProfit,
    decimal MarginPct);

public sealed record DimensionSalesRow(
    int Id,
    string Name,
    int Orders,
    int UnitsSold,
    decimal NetSales,
    decimal Cost,
    decimal GrossProfit,
    decimal MarginPct,
    decimal RevenueSharePct,
    int CurrentStockUnits,
    decimal TiedUpStockCost);

public sealed record MarginMatrixRow(
    int ProductId,
    string ProductName,
    string CategoryName,
    string BrandName,
    int UnitsSold,
    decimal NetSales,
    decimal Cost,
    decimal GrossProfit,
    decimal MarginPct,
    string Quadrant);

public sealed record SalesTimingBucket(
    int Index,
    string Label,
    int Orders,
    int Cancelled,
    decimal NetSales);

public sealed record SalesTimingSummary(
    IReadOnlyList<SalesTimingBucket> Weekdays,
    IReadOnlyList<SalesTimingBucket> Hours,
    string PeakWeekday,
    string PeakHourLabel);

public sealed record ChannelPerformanceRow(
    string Channel,
    int TotalOrders,
    int DeliveredOrders,
    int CancelledOrders,
    decimal CancellationRatePct,
    decimal NetSales,
    decimal AverageOrderValue);

public sealed record CourierCodSummaryRow(
    string CourierName,
    int InTransitOrders,
    decimal CodReceivable);

public sealed record AdvanceMethodSummaryRow(
    string MethodLabel,
    int PaymentCount,
    decimal AmountCollected);

public sealed record CodAndChannelsSummary(
    IReadOnlyList<ChannelPerformanceRow> Channels,
    int InTransitOrderCount,
    decimal InTransitCodReceivable,
    int ProcessingOrderCount,
    decimal ProcessingCodExpected,
    int PendingVerificationCount,
    decimal PendingVerificationValue,
    IReadOnlyList<AdvanceMethodSummaryRow> AdvanceByMethod,
    IReadOnlyList<CourierCodSummaryRow> Couriers);

public sealed record BusinessIntelligenceReport(
    BiDateRange Range,
    ProfitLossSummary ProfitLoss,
    IReadOnlyList<MonthlyPnlRow> MonthlyBreakdown,
    IReadOnlyList<DimensionSalesRow> Categories,
    IReadOnlyList<DimensionSalesRow> Brands,
    IReadOnlyList<MarginMatrixRow> MarginMatrix,
    int MedianMatrixUnits,
    decimal MedianMatrixMarginPct,
    SalesTimingSummary SalesTiming,
    CodAndChannelsSummary CodAndChannels);

public sealed record InventoryValuationSummary(
    int TotalVariants,
    int TotalOnHandUnits,
    int TotalReservedUnits,
    int TotalAvailableUnits,
    int OutOfStockCount,
    int LowStockCount,
    int ReorderAlertCount,
    int DeadStock30Count,
    int DeadStock60Count,
    int DeadStock90Count,
    decimal TotalCostValuation,
    decimal TotalRetailValuation,
    decimal PotentialGrossProfit,
    decimal DeadStockCapitalAtCost);

public sealed record StockIntelligenceRow(
    int VariantId,
    int ProductId,
    string ProductName,
    string VariantLabel,
    string Sku,
    string CategoryName,
    string BrandName,
    int OnHand,
    int Reserved,
    int Available,
    decimal CostPrice,
    decimal SellingPrice,
    decimal StockCostValue,
    int UnitsSold30d,
    int UnitsSold90d,
    decimal DailyVelocity,
    int? DaysOfCover,
    int SuggestedReorderQty,
    int DaysSinceLastSale,
    string Status,
    int WaitlistCount);

public sealed record StockIntelligenceReport(
    InventoryValuationSummary Valuation,
    int DeadStockDays,
    IReadOnlyList<StockIntelligenceRow> Rows);

public sealed class AdminBusinessIntelligenceService(IDbContextFactory<AppDbContext> dbFactory)
{
    public static BiDateRange ResolveRange(string? preset, DateOnly? start, DateOnly? end, DateTimeOffset? nowOverride = null)
    {
        var bdNow = BangladeshTime.ToBdt(nowOverride ?? DateTimeOffset.UtcNow);
        var today = DateOnly.FromDateTime(bdNow.DateTime);

        var normalizedPreset = (preset ?? "30d").Trim().ToLowerInvariant();
        if (start.HasValue || end.HasValue)
        {
            var s = start ?? today.AddDays(-29);
            var e = end ?? today;
            if (e < s) (s, e) = (e, s);
            if (e.DayNumber - s.DayNumber > 366) s = e.AddDays(-366);
            return ToRange("custom", s, e);
        }

        return normalizedPreset switch
        {
            "7d" => ToRange("7d", today.AddDays(-6), today),
            "this-month" => ToRange("this-month", new DateOnly(today.Year, today.Month, 1), today),
            "last-month" => ResolveLastMonth(today),
            "year" => ToRange("year", new DateOnly(today.Year, 1, 1), today),
            "all" => ToRange("all", new DateOnly(2024, 1, 1), today),
            _ => ToRange("30d", today.AddDays(-29), today)
        };

        static BiDateRange ResolveLastMonth(DateOnly today)
        {
            var firstThisMonth = new DateOnly(today.Year, today.Month, 1);
            var lastMonthEnd = firstThisMonth.AddDays(-1);
            var lastMonthStart = new DateOnly(lastMonthEnd.Year, lastMonthEnd.Month, 1);
            return ToRange("last-month", lastMonthStart, lastMonthEnd);
        }

        static BiDateRange ToRange(string p, DateOnly s, DateOnly e)
        {
            var startUtc = new DateTimeOffset(s.ToDateTime(TimeOnly.MinValue), BangladeshTime.Offset).ToUniversalTime();
            var endUtc = new DateTimeOffset(e.AddDays(1).ToDateTime(TimeOnly.MinValue), BangladeshTime.Offset).ToUniversalTime();
            return new BiDateRange(p, s, e, startUtc, endUtc);
        }
    }

    public static string ClassifyQuadrant(int unitsSold, decimal marginPct, int medianUnits, decimal medianMargin) =>
        (unitsSold >= medianUnits, marginPct >= medianMargin) switch
        {
            (true, true) => "Star",
            (true, false) => "Cash Cow",
            (false, true) => "Opportunity",
            (false, false) => "Review"
        };

    public async Task<BusinessIntelligenceReport> GetBusinessIntelligenceAsync(
        string? preset = "30d",
        DateOnly? start = null,
        DateOnly? end = null,
        CancellationToken ct = default)
    {
        var range = ResolveRange(preset, start, end);
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var orders = await db.Orders.AsNoTracking()
            .Select(o => new
            {
                o.Id,
                o.CreatedAt,
                o.UpdatedAt,
                o.DeliveredAt,
                o.Status,
                o.Subtotal,
                o.DeliveryCharge,
                o.DiscountAmount,
                o.Total,
                o.PaidAmount,
                o.CourierName,
                o.UtmSource,
                o.UtmMedium,
                o.SenderPhoneNumber,
                o.TransactionId,
                Items = o.Items.Select(i => new
                {
                    i.ProductVariantId,
                    i.ProductName,
                    i.Quantity,
                    i.UnitCost,
                    i.LineTotal,
                    ProductId = i.ProductVariant != null ? i.ProductVariant.ProductId : 0,
                    CategoryId = i.ProductVariant != null && i.ProductVariant.Product != null ? i.ProductVariant.Product.CategoryId : 0,
                    CategoryName = i.ProductVariant != null && i.ProductVariant.Product != null && i.ProductVariant.Product.Category != null
                        ? i.ProductVariant.Product.Category.Name
                        : "Uncategorized",
                    BrandId = i.ProductVariant != null && i.ProductVariant.Product != null && i.ProductVariant.Product.BrandId != null
                        ? i.ProductVariant.Product.BrandId.Value
                        : 0,
                    BrandName = i.ProductVariant != null && i.ProductVariant.Product != null && i.ProductVariant.Product.Brand != null
                        ? i.ProductVariant.Product.Brand.Name
                        : "Unbranded"
                }).ToList(),
                Payments = o.Payments.Select(p => new { p.Method, p.Status, p.Amount }).ToList()
            })
            .ToListAsync(ct);

        var inventoryLookup = await db.InventoryItems.AsNoTracking()
            .Where(i => i.ProductVariant != null && !i.ProductVariant.IsDeleted
                && i.ProductVariant.Product != null && !i.ProductVariant.Product.IsDeleted)
            .Select(i => new
            {
                i.QuantityOnHand,
                CostPrice = i.ProductVariant!.CostPrice,
                CategoryId = i.ProductVariant.Product!.CategoryId,
                CategoryName = i.ProductVariant.Product.Category != null ? i.ProductVariant.Product.Category.Name : "Uncategorized",
                BrandId = i.ProductVariant.Product.BrandId ?? 0,
                BrandName = i.ProductVariant.Product.Brand != null ? i.ProductVariant.Product.Brand.Name : "Unbranded"
            })
            .ToListAsync(ct);

        bool InRange(DateTimeOffset utc) => utc >= range.StartUtc && utc < range.EndUtc;

        var deliveredInRange = orders
            .Where(o => o.Status == OrderStatus.Delivered && InRange(o.DeliveredAt ?? o.UpdatedAt ?? o.CreatedAt))
            .ToList();

        var placedInRange = orders
            .Where(o => InRange(o.CreatedAt))
            .ToList();

        var cancelledInRange = placedInRange.Where(o => o.Status == OrderStatus.Cancelled).ToList();

        var grossProductSales = deliveredInRange.Sum(o => o.Items.Sum(i => i.LineTotal));
        var discountsGiven = deliveredInRange.Sum(o => o.DiscountAmount);
        var netProductSales = Math.Max(0m, grossProductSales - discountsGiven);
        var deliveryFees = deliveredInRange.Sum(o => o.DeliveryCharge);
        var totalRevenue = netProductSales + deliveryFees;
        var cogs = deliveredInRange.Sum(o => o.Items.Sum(i => i.UnitCost * i.Quantity));
        var grossProfit = netProductSales - cogs;
        var grossMarginPct = netProductSales > 0m ? decimal.Round(grossProfit / netProductSales * 100m, 1) : 0m;
        var unitsSold = deliveredInRange.Sum(o => o.Items.Sum(i => i.Quantity));
        var avgOrderValue = deliveredInRange.Count > 0 ? decimal.Round(netProductSales / deliveredInRange.Count, 2) : 0m;

        var profitLoss = new ProfitLossSummary(
            DeliveredOrders: deliveredInRange.Count,
            UnitsSold: unitsSold,
            GrossProductSales: grossProductSales,
            DiscountsGiven: discountsGiven,
            NetProductSales: netProductSales,
            DeliveryFeesCollected: deliveryFees,
            TotalRevenue: totalRevenue,
            CostOfGoodsSold: cogs,
            GrossProfit: grossProfit,
            GrossMarginPct: grossMarginPct,
            AverageOrderValue: avgOrderValue,
            CancelledOrdersInRange: cancelledInRange.Count,
            CancelledOrderValue: cancelledInRange.Sum(o => o.Total));

        // Monthly P&L breakdown
        var monthlyBreakdown = deliveredInRange
            .GroupBy(o =>
            {
                var bdt = BangladeshTime.ToBdt(o.DeliveredAt ?? o.UpdatedAt ?? o.CreatedAt);
                return (bdt.Year, bdt.Month);
            })
            .OrderByDescending(g => g.Key.Year)
            .ThenByDescending(g => g.Key.Month)
            .Select(g =>
            {
                var gross = g.Sum(o => o.Items.Sum(i => i.LineTotal));
                var disc = g.Sum(o => o.DiscountAmount);
                var net = Math.Max(0m, gross - disc);
                var deliv = g.Sum(o => o.DeliveryCharge);
                var cost = g.Sum(o => o.Items.Sum(i => i.UnitCost * i.Quantity));
                var profit = net - cost;
                var margin = net > 0m ? decimal.Round(profit / net * 100m, 1) : 0m;
                var label = new DateOnly(g.Key.Year, g.Key.Month, 1).ToString("MMM yyyy");
                return new MonthlyPnlRow(
                    g.Key.Year, g.Key.Month, label, g.Count(),
                    g.Sum(o => o.Items.Sum(i => i.Quantity)), net, disc, deliv, cost, profit, margin);
            })
            .ToList();

        // Allocate order-level discount proportionally across line items for fair category/brand/product attribution
        var allocatedLines = new List<(
            int OrderId,
            int ProductId,
            string ProductName,
            int CategoryId,
            string CategoryName,
            int BrandId,
            string BrandName,
            int Quantity,
            decimal NetSales,
            decimal Cost)>();

        foreach (var o in deliveredInRange)
        {
            var rawLineSum = o.Items.Sum(i => i.LineTotal);
            var targetNet = Math.Max(0m, rawLineSum - o.DiscountAmount);
            var ratio = rawLineSum > 0m ? targetNet / rawLineSum : 1m;

            foreach (var item in o.Items)
            {
                var lineNet = decimal.Round(item.LineTotal * ratio, 2);
                allocatedLines.Add((
                    o.Id,
                    item.ProductId,
                    item.ProductName,
                    item.CategoryId,
                    item.CategoryName,
                    item.BrandId,
                    item.BrandName,
                    item.Quantity,
                    lineNet,
                    item.UnitCost * item.Quantity));
            }
        }

        var categoryStock = inventoryLookup
            .GroupBy(i => i.CategoryName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (
                Units: g.Sum(x => Math.Max(0, x.QuantityOnHand)),
                Cost: g.Sum(x => Math.Max(0, x.QuantityOnHand) * x.CostPrice)), StringComparer.OrdinalIgnoreCase);

        var brandStock = inventoryLookup
            .GroupBy(i => i.BrandName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (
                Units: g.Sum(x => Math.Max(0, x.QuantityOnHand)),
                Cost: g.Sum(x => Math.Max(0, x.QuantityOnHand) * x.CostPrice)), StringComparer.OrdinalIgnoreCase);

        var totalCatSales = Math.Max(0m, allocatedLines.Sum(l => l.NetSales));

        var categories = allocatedLines
            .GroupBy(l => l.CategoryName, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var net = g.Sum(x => x.NetSales);
                var cost = g.Sum(x => x.Cost);
                var profit = net - cost;
                var stock = categoryStock.GetValueOrDefault(g.Key);
                return new DimensionSalesRow(
                    Id: g.First().CategoryId,
                    Name: g.Key,
                    Orders: g.Select(x => x.OrderId).Distinct().Count(),
                    UnitsSold: g.Sum(x => x.Quantity),
                    NetSales: net,
                    Cost: cost,
                    GrossProfit: profit,
                    MarginPct: net > 0m ? decimal.Round(profit / net * 100m, 1) : 0m,
                    RevenueSharePct: totalCatSales > 0m ? decimal.Round(net / totalCatSales * 100m, 1) : 0m,
                    CurrentStockUnits: stock.Units,
                    TiedUpStockCost: stock.Cost);
            })
            .OrderByDescending(c => c.NetSales)
            .ToList();

        var brands = allocatedLines
            .GroupBy(l => l.BrandName, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var net = g.Sum(x => x.NetSales);
                var cost = g.Sum(x => x.Cost);
                var profit = net - cost;
                var stock = brandStock.GetValueOrDefault(g.Key);
                return new DimensionSalesRow(
                    Id: g.First().BrandId,
                    Name: g.Key,
                    Orders: g.Select(x => x.OrderId).Distinct().Count(),
                    UnitsSold: g.Sum(x => x.Quantity),
                    NetSales: net,
                    Cost: cost,
                    GrossProfit: profit,
                    MarginPct: net > 0m ? decimal.Round(profit / net * 100m, 1) : 0m,
                    RevenueSharePct: totalCatSales > 0m ? decimal.Round(net / totalCatSales * 100m, 1) : 0m,
                    CurrentStockUnits: stock.Units,
                    TiedUpStockCost: stock.Cost);
            })
            .OrderByDescending(b => b.NetSales)
            .ToList();

        // Profit Margin Matrix
        var productGroups = allocatedLines
            .GroupBy(l => new { l.ProductId, l.ProductName, l.CategoryName, l.BrandName })
            .Select(g =>
            {
                var net = g.Sum(x => x.NetSales);
                var cost = g.Sum(x => x.Cost);
                var profit = net - cost;
                var margin = net > 0m ? decimal.Round(profit / net * 100m, 1) : 0m;
                return new
                {
                    g.Key.ProductId,
                    g.Key.ProductName,
                    g.Key.CategoryName,
                    g.Key.BrandName,
                    UnitsSold = g.Sum(x => x.Quantity),
                    NetSales = net,
                    Cost = cost,
                    GrossProfit = profit,
                    MarginPct = margin
                };
            })
            .ToList();

        var medianUnits = 0;
        var medianMargin = 0m;
        if (productGroups.Count > 0)
        {
            var sortedUnits = productGroups.Select(p => p.UnitsSold).Order().ToList();
            medianUnits = sortedUnits[sortedUnits.Count / 2];
            var sortedMargins = productGroups.Select(p => p.MarginPct).Order().ToList();
            medianMargin = sortedMargins[sortedMargins.Count / 2];
        }

        var marginMatrix = productGroups
            .Select(p => new MarginMatrixRow(
                p.ProductId,
                p.ProductName,
                p.CategoryName,
                p.BrandName,
                p.UnitsSold,
                p.NetSales,
                p.Cost,
                p.GrossProfit,
                p.MarginPct,
                ClassifyQuadrant(p.UnitsSold, p.MarginPct, medianUnits, medianMargin)))
            .OrderByDescending(p => p.GrossProfit)
            .ToList();

        // Sales Timing (BDT)
        string[] dayNames = ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"];
        var weekdayTotals = new (int Orders, int Cancelled, decimal NetSales)[7];
        var hourTotals = new (int Orders, int Cancelled, decimal NetSales)[24];

        foreach (var o in placedInRange)
        {
            var bdt = BangladeshTime.ToBdt(o.CreatedAt);
            var wd = ((int)bdt.DayOfWeek + 6) % 7;
            var hr = bdt.Hour;
            var isCancelled = o.Status == OrderStatus.Cancelled;
            var netOrderVal = isCancelled ? 0m : Math.Max(0m, o.Total - o.DeliveryCharge);

            weekdayTotals[wd] = (
                weekdayTotals[wd].Orders + (isCancelled ? 0 : 1),
                weekdayTotals[wd].Cancelled + (isCancelled ? 1 : 0),
                weekdayTotals[wd].NetSales + netOrderVal);

            hourTotals[hr] = (
                hourTotals[hr].Orders + (isCancelled ? 0 : 1),
                hourTotals[hr].Cancelled + (isCancelled ? 1 : 0),
                hourTotals[hr].NetSales + netOrderVal);
        }

        var weekdayBuckets = Enumerable.Range(0, 7)
            .Select(i => new SalesTimingBucket(i, dayNames[i], weekdayTotals[i].Orders, weekdayTotals[i].Cancelled, weekdayTotals[i].NetSales))
            .ToList();
        var hourBuckets = Enumerable.Range(0, 24)
            .Select(h => new SalesTimingBucket(h, $"{h:00}:00–{h:00}:59", hourTotals[h].Orders, hourTotals[h].Cancelled, hourTotals[h].NetSales))
            .ToList();

        var peakDay = weekdayBuckets.OrderByDescending(w => w.NetSales).ThenByDescending(w => w.Orders).FirstOrDefault()?.Label ?? "N/A";
        var peakHour = hourBuckets.OrderByDescending(h => h.NetSales).ThenByDescending(h => h.Orders).FirstOrDefault()?.Label ?? "N/A";

        // Channel performance (in range)
        string ChannelLabelFor(string? utmSource, string? utmMedium) =>
            OrderChannelHelper.GetDisplayLabel(new Order
            {
                Status = OrderStatus.Pending,
                DeliveryAddressId = 0,
                Subtotal = 0m,
                DeliveryCharge = 0m,
                Total = 0m,
                UtmSource = utmSource,
                UtmMedium = utmMedium
            });

        var channels = placedInRange
            .GroupBy(o => ChannelLabelFor(o.UtmSource, o.UtmMedium))
            .Select(g =>
            {
                var totalCount = g.Count();
                var cancelled = g.Count(x => x.Status == OrderStatus.Cancelled);
                var active = g.Where(x => x.Status != OrderStatus.Cancelled).ToList();
                var delivered = g.Count(x => x.Status == OrderStatus.Delivered);
                var net = active.Sum(x => Math.Max(0m, x.Total - x.DeliveryCharge));
                return new ChannelPerformanceRow(
                    Channel: g.Key,
                    TotalOrders: totalCount,
                    DeliveredOrders: delivered,
                    CancelledOrders: cancelled,
                    CancellationRatePct: totalCount > 0 ? decimal.Round(cancelled / (decimal)totalCount * 100m, 1) : 0m,
                    NetSales: net,
                    AverageOrderValue: active.Count > 0 ? decimal.Round(net / active.Count, 2) : 0m);
            })
            .OrderByDescending(c => c.TotalOrders)
            .ThenByDescending(c => c.NetSales)
            .ToList();

        // Live COD Clearing pipeline (across all open/active orders)
        decimal AdvancePaidFor(dynamic o)
        {
            decimal adv = 0m;
            foreach (var p in o.Payments)
            {
                if (p.Status == PaymentStatus.Completed && OrderPaymentState.IsAdvanceMethod(p.Method))
                {
                    adv += p.Amount > 0m ? (decimal)p.Amount : (p.Method == PaymentMethod.Bkash && o.PaidAmount > 0m ? (decimal)o.PaidAmount : 0m);
                }
            }
            return adv;
        }

        var inTransitOrders = orders.Where(o => o.Status == OrderStatus.InTransit).ToList();
        var processingOrders = orders.Where(o => o.Status == OrderStatus.Processing).ToList();
        var pendingVerifications = orders.Where(o =>
            o.Status != OrderStatus.Cancelled && o.Status != OrderStatus.Delivered
            && o.PaidAmount == 0m
            && o.Payments.Any(p => p.Method == PaymentMethod.Bkash && p.Status == PaymentStatus.Pending
                && (p.Amount > 0m || !string.IsNullOrWhiteSpace(o.TransactionId) || !string.IsNullOrWhiteSpace(o.SenderPhoneNumber))))
            .ToList();

        var inTransitCod = inTransitOrders.Sum(o => Math.Max(0m, o.Total - AdvancePaidFor(o)));
        var processingCod = processingOrders.Sum(o => Math.Max(0m, o.Total - AdvancePaidFor(o)));

        var couriers = inTransitOrders
            .GroupBy(o => string.IsNullOrWhiteSpace(o.CourierName) ? "Unassigned / Direct" : o.CourierName.Trim())
            .Select(g => new CourierCodSummaryRow(
                CourierName: g.Key,
                InTransitOrders: g.Count(),
                CodReceivable: g.Sum(o => Math.Max(0m, o.Total - AdvancePaidFor(o)))))
            .OrderByDescending(c => c.CodReceivable)
            .ToList();

        var advanceInRange = placedInRange
            .Where(o => o.Status != OrderStatus.Cancelled)
            .SelectMany(o => o.Payments
                .Where(p => p.Status == PaymentStatus.Completed && OrderPaymentState.IsAdvanceMethod(p.Method))
                .Select(p => new
                {
                    Method = OrderPaymentState.MethodLabel(p.Method),
                    Amount = p.Amount > 0m ? p.Amount : (p.Method == PaymentMethod.Bkash && o.PaidAmount > 0m ? o.PaidAmount : 0m)
                }))
            .GroupBy(x => x.Method)
            .Select(g => new AdvanceMethodSummaryRow(g.Key, g.Count(), g.Sum(x => x.Amount)))
            .OrderByDescending(a => a.AmountCollected)
            .ToList();

        var codSummary = new CodAndChannelsSummary(
            Channels: channels,
            InTransitOrderCount: inTransitOrders.Count,
            InTransitCodReceivable: inTransitCod,
            ProcessingOrderCount: processingOrders.Count,
            ProcessingCodExpected: processingCod,
            PendingVerificationCount: pendingVerifications.Count,
            PendingVerificationValue: pendingVerifications.Sum(o => o.Total),
            AdvanceByMethod: advanceInRange,
            Couriers: couriers);

        return new BusinessIntelligenceReport(
            Range: range,
            ProfitLoss: profitLoss,
            MonthlyBreakdown: monthlyBreakdown,
            Categories: categories,
            Brands: brands,
            MarginMatrix: marginMatrix,
            MedianMatrixUnits: medianUnits,
            MedianMatrixMarginPct: medianMargin,
            SalesTiming: new SalesTimingSummary(weekdayBuckets, hourBuckets, peakDay, peakHour),
            CodAndChannels: codSummary);
    }

    public async Task<StockIntelligenceReport> GetStockIntelligenceAsync(
        string? filter = null,
        string? query = null,
        int deadStockDays = 30,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var now = DateTimeOffset.UtcNow;
        var bdNow = BangladeshTime.ToBdt(now);
        var since30 = now.AddDays(-30);
        var since90 = now.AddDays(-90);

        var variants = await db.ProductVariants.AsNoTracking()
            .Where(v => v.IsActive && !v.IsDeleted && v.Product != null && !v.Product.IsDeleted)
            .Select(v => new
            {
                v.Id,
                v.ProductId,
                ProductName = v.Product!.Name,
                v.SKU,
                v.CostPrice,
                v.SellingPrice,
                v.CreatedAt,
                CategoryName = v.Product.Category != null ? v.Product.Category.Name : "Uncategorized",
                BrandName = v.Product.Brand != null ? v.Product.Brand.Name : "Unbranded",
                Options = v.Options
                    .OrderBy(o => o.ProductAttributeOption!.ProductAttributeDefinition!.SortOrder)
                    .ThenBy(o => o.ProductAttributeDefinitionId)
                    .Select(o => o.ProductAttributeOption!.Value)
                    .ToList(),
                OnHand = db.InventoryItems.Where(i => i.ProductVariantId == v.Id).Select(i => (int?)i.QuantityOnHand).FirstOrDefault() ?? 0,
                Reserved = db.InventoryItems.Where(i => i.ProductVariantId == v.Id).Select(i => (int?)i.QuantityReserved).FirstOrDefault() ?? 0,
                Waitlist = db.StockNotifications.Count(n => n.ProductVariantId == v.Id
                    && (n.Status == StockNotificationStatus.Active || n.Status == StockNotificationStatus.Pending))
            })
            .ToListAsync(ct);

        var salesLines = await db.OrderItems.AsNoTracking()
            .Where(i => i.Order != null && i.Order.Status != OrderStatus.Cancelled)
            .Select(i => new
            {
                i.ProductVariantId,
                i.Quantity,
                SoldAt = i.Order!.CreatedAt
            })
            .ToListAsync(ct);

        var salesByVariant = salesLines
            .GroupBy(x => x.ProductVariantId)
            .ToDictionary(g => g.Key, g => new
            {
                Units30 = g.Where(x => x.SoldAt >= since30).Sum(x => x.Quantity),
                Units90 = g.Where(x => x.SoldAt >= since90).Sum(x => x.Quantity),
                LastSoldAt = g.Max(x => (DateTimeOffset?)x.SoldAt)
            });

        var allRows = new List<StockIntelligenceRow>(variants.Count);
        foreach (var v in variants)
        {
            var avail = v.OnHand - v.Reserved;
            var label = string.Join(" / ", v.Options.Where(o => !string.IsNullOrWhiteSpace(o)));
            if (string.IsNullOrWhiteSpace(label)) label = "Standard";

            var sales = salesByVariant.GetValueOrDefault(v.Id);
            var units30 = sales?.Units30 ?? 0;
            var units90 = sales?.Units90 ?? 0;
            var velocity = units30 > 0 ? units30 / 30m : units90 / 90m;

            int? daysCover = velocity > 0m
                ? (int)Math.Floor(Math.Max(0, avail) / velocity)
                : null;

            var lastDate = sales?.LastSoldAt ?? v.CreatedAt;
            var daysSinceLastSale = Math.Max(0, (int)Math.Floor((bdNow - BangladeshTime.ToBdt(lastDate)).TotalDays));

            var suggestedReorder = 0;
            if (velocity > 0m)
            {
                var targetStock30d = (int)Math.Ceiling(velocity * 30m);
                if (avail <= 0 || (daysCover.HasValue && daysCover.Value < 14))
                {
                    suggestedReorder = Math.Max(1, targetStock30d - Math.Max(0, avail));
                }
            }
            else if (avail <= 0 && v.Waitlist > 0)
            {
                suggestedReorder = Math.Max(5, v.Waitlist * 2);
            }

            var status = avail <= 0 ? "Out of Stock"
                : daysCover is <= 7 ? "Critical (<7d)"
                : daysCover is <= 14 || avail <= 5 ? "Reorder Soon"
                : units30 == 0 && daysSinceLastSale >= deadStockDays ? "Dead Stock"
                : velocity > 0m && velocity < 0.1m ? "Slow Mover"
                : "Healthy";

            allRows.Add(new StockIntelligenceRow(
                VariantId: v.Id,
                ProductId: v.ProductId,
                ProductName: v.ProductName,
                VariantLabel: label,
                Sku: string.IsNullOrWhiteSpace(v.SKU) ? $"V{v.Id}" : v.SKU,
                CategoryName: v.CategoryName,
                BrandName: v.BrandName,
                OnHand: v.OnHand,
                Reserved: v.Reserved,
                Available: avail,
                CostPrice: v.CostPrice,
                SellingPrice: v.SellingPrice,
                StockCostValue: Math.Max(0, v.OnHand) * v.CostPrice,
                UnitsSold30d: units30,
                UnitsSold90d: units90,
                DailyVelocity: decimal.Round(velocity, 2),
                DaysOfCover: daysCover,
                SuggestedReorderQty: suggestedReorder,
                DaysSinceLastSale: daysSinceLastSale,
                Status: status,
                WaitlistCount: v.Waitlist));
        }

        var valuation = new InventoryValuationSummary(
            TotalVariants: allRows.Count,
            TotalOnHandUnits: allRows.Sum(r => Math.Max(0, r.OnHand)),
            TotalReservedUnits: allRows.Sum(r => Math.Max(0, r.Reserved)),
            TotalAvailableUnits: allRows.Sum(r => Math.Max(0, r.Available)),
            OutOfStockCount: allRows.Count(r => r.Available <= 0),
            LowStockCount: allRows.Count(r => r.Available is > 0 and <= 5),
            ReorderAlertCount: allRows.Count(r => r.SuggestedReorderQty > 0),
            DeadStock30Count: allRows.Count(r => r.OnHand > 0 && r.UnitsSold30d == 0 && r.DaysSinceLastSale >= 30),
            DeadStock60Count: allRows.Count(r => r.OnHand > 0 && r.UnitsSold30d == 0 && r.DaysSinceLastSale >= 60),
            DeadStock90Count: allRows.Count(r => r.OnHand > 0 && r.UnitsSold90d == 0 && r.DaysSinceLastSale >= 90),
            TotalCostValuation: allRows.Sum(r => r.StockCostValue),
            TotalRetailValuation: allRows.Sum(r => Math.Max(0, r.OnHand) * r.SellingPrice),
            PotentialGrossProfit: allRows.Sum(r => Math.Max(0, r.OnHand) * (r.SellingPrice - r.CostPrice)),
            DeadStockCapitalAtCost: allRows
                .Where(r => r.OnHand > 0 && r.UnitsSold30d == 0 && r.DaysSinceLastSale >= deadStockDays)
                .Sum(r => r.StockCostValue));

        IEnumerable<StockIntelligenceRow> filtered = allRows;
        filtered = (filter ?? "all").Trim().ToLowerInvariant() switch
        {
            "reorder" => filtered.Where(r => r.SuggestedReorderQty > 0),
            "out" => filtered.Where(r => r.Available <= 0),
            "low" => filtered.Where(r => r.Available is > 0 and <= 5),
            "dead30" => filtered.Where(r => r.OnHand > 0 && r.UnitsSold30d == 0 && r.DaysSinceLastSale >= 30),
            "dead60" => filtered.Where(r => r.OnHand > 0 && r.UnitsSold30d == 0 && r.DaysSinceLastSale >= 60),
            "dead90" => filtered.Where(r => r.OnHand > 0 && r.UnitsSold90d == 0 && r.DaysSinceLastSale >= 90),
            "fast" => filtered.Where(r => r.UnitsSold30d > 0),
            _ => filtered
        };

        if (!string.IsNullOrWhiteSpace(query))
        {
            var q = query.Trim();
            filtered = filtered.Where(r =>
                r.ProductName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || r.VariantLabel.Contains(q, StringComparison.OrdinalIgnoreCase)
                || r.Sku.Contains(q, StringComparison.OrdinalIgnoreCase)
                || r.CategoryName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || r.BrandName.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        var ordered = (filter ?? "all").Trim().ToLowerInvariant() switch
        {
            "dead30" or "dead60" or "dead90" => filtered.OrderByDescending(r => r.StockCostValue).ThenByDescending(r => r.DaysSinceLastSale),
            "fast" => filtered.OrderByDescending(r => r.UnitsSold30d).ThenByDescending(r => r.DailyVelocity),
            _ => filtered.OrderByDescending(r => r.SuggestedReorderQty > 0)
                .ThenByDescending(r => r.WaitlistCount)
                .ThenBy(r => r.Available)
                .ThenByDescending(r => r.UnitsSold30d)
        };

        return new StockIntelligenceReport(
            Valuation: valuation,
            DeadStockDays: deadStockDays,
            Rows: ordered.ToList());
    }
}
