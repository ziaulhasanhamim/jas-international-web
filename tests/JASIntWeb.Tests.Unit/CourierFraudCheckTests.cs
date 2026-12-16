using JASIntWeb.Services;

namespace JASIntWeb.Tests.Unit;

public class CourierFraudCheckTests
{
    [Test]
    public async Task NormalizeBangladeshPhone_HandlesLocal880FormattingAndRejectsInvalid()
    {
        await CourierFraudCheckService.NormalizeBangladeshPhone("01711465078").Should().BeEqualTo("01711465078");
        await CourierFraudCheckService.NormalizeBangladeshPhone("+8801711-465078").Should().BeEqualTo("01711465078");
        await CourierFraudCheckService.NormalizeBangladeshPhone("8801812 345 678").Should().BeEqualTo("01812345678");
        await CourierFraudCheckService.NormalizeBangladeshPhone("01212345678").Should().BeNull();
        await CourierFraudCheckService.NormalizeBangladeshPhone("12345").Should().BeNull();
    }

    [Test]
    public async Task Parsers_ExtractMetricsAcrossSteadfastPathaoAndRedxFormats()
    {
        var steadfast = CourierFraudCheckService.ParseSteadfastScore("""
            { "status": 200, "delivery_ratio": 92, "cancellation_ratio": 8, "volume_band": "high", "delivered_count": 23, "cancelled_count": 2 }
            """);
        await steadfast.Status.Should().BeEqualTo("ok");
        await steadfast.DeliveredParcels.Should().BeEqualTo(23);
        await steadfast.CancelledParcels.Should().BeEqualTo(2);
        await steadfast.TotalParcels.Should().BeEqualTo(25);
        await steadfast.SuccessRate.Should().BeEqualTo(92m);
        await steadfast.Rating.Should().BeEqualTo("high");

        var pathao = CourierFraudCheckService.ParsePathaoSuccess("""
            { "data": { "customer_rating": "good_customer", "total": 12, "success": 11, "cancel": 1 } }
            """);
        await pathao.Status.Should().BeEqualTo("ok");
        await pathao.TotalParcels.Should().BeEqualTo(12);
        await pathao.DeliveredParcels.Should().BeEqualTo(11);
        await pathao.CancelledParcels.Should().BeEqualTo(1);
        await pathao.Rating.Should().BeEqualTo("good_customer");

        var redx = CourierFraudCheckService.ParseRedxRate("""
            { "data": { "deliveredParcels": 9, "returnedParcels": 1, "totalParcels": 10, "deliveryPercentage": 90 } }
            """);
        await redx.Status.Should().BeEqualTo("ok");
        await redx.TotalParcels.Should().BeEqualTo(10);
        await redx.DeliveredParcels.Should().BeEqualTo(9);
        await redx.SuccessRate.Should().BeEqualTo(90m);
    }

    [Test]
    public async Task BuildReport_AggregatesDirectCouriersAndScoresRisk()
    {
        var external = new List<CourierProviderStat>
        {
            new("steadfast", "Steadfast Courier", "Direct API", "ok", 10, 9, 1, 90m),
            new("pathao", "Pathao Courier", "Direct API", "ok", 10, 1, 9, 10m)
        };
        var report = CourierFraudCheckService.BuildReport(
            "01711465078",
            DateTimeOffset.UtcNow,
            false,
            2,
            new(0, 0, 0, 0, 0m, null, false, null, "p-01711465078"),
            external);

        await report.TotalParcels.Should().BeEqualTo(20);
        await report.TotalDelivered.Should().BeEqualTo(10);
        await report.TotalCancelled.Should().BeEqualTo(10);
        await report.OverallSuccessRate.Should().BeEqualTo(50.0m);
        await report.RiskLevel.Should().BeEqualTo("High Risk");
    }

    [Test]
    public async Task SteadfastRatioOnlyResponse_ScoresRiskWithoutMisleadingZeroCounts()
    {
        var steadfast = CourierFraudCheckService.ParseSteadfastScore("""
            { "status": 200, "delivery_ratio": 91, "cancellation_ratio": 9, "volume_band": "high", "volume_range": "20+", "delivered_count": null, "cancelled_count": null, "total_reports": 0, "doubtful_reports": false }
            """);
        await steadfast.HasCounts.Should().BeFalse();
        await steadfast.SuccessRate.Should().BeEqualTo(91m);
        await steadfast.CancellationRatio.Should().BeEqualTo(9m);
        await steadfast.VolumeRange.Should().BeEqualTo("20+");

        var report = CourierFraudCheckService.BuildReport(
            "01711465078",
            DateTimeOffset.UtcNow,
            false,
            1,
            new(0, 0, 0, 0, 0m, null, false, null, "p-01711465078"),
            [steadfast]);

        await report.OverallSuccessRate.Should().BeEqualTo(91m);
        await report.RiskLevel.Should().BeEqualTo("Low Risk");
    }
}
