using JASIntWeb.Persistence.Entities;
using JASIntWeb.Services;

namespace JASIntWeb.Tests.Unit;

public class SteadfastCourierTests
{
    [Test]
    public async Task BuildRecipientAddress_DeduplicatesAdjacentSegmentsAndBoundsLength()
    {
        var addr = new DeliveryAddress
        {
            CustomerName = "Nafis Rahman",
            PhoneNumber = "01711465078",
            Division = "Khulna",
            District = "Khulna",
            Thana = "Khulna Sadar",
            City = "Khulna Sadar",
            FullAddress = "House 12, Dakbangla, Khulna Sadar"
        };

        var formatted = SteadfastCourierService.BuildRecipientAddress(addr);

        await formatted.Should().BeEqualTo("House 12, Dakbangla, Khulna Sadar, Khulna");
        await (formatted.Length <= 250).Should().BeTrue();
    }

    [Test]
    public async Task ParseCreateOrderResponse_ExtractsConsignmentTrackingAndUrl()
    {
        var logistics = new CourierLogisticsService();
        var successJson = """
            {
              "status": 200,
              "message": "Consignment has been created successfully.",
              "consignment": {
                "consignment_id": 1424107,
                "invoice": "JAS-42",
                "tracking_code": "15BAEB8A",
                "status": "in_review"
              }
            }
            """;

        var result = SteadfastCourierService.ParseCreateOrderResponse(successJson, logistics);

        await result.Succeeded.Should().BeTrue();
        await result.ConsignmentId.Should().BeEqualTo("1424107");
        await result.TrackingCode.Should().BeEqualTo("15BAEB8A");
        await result.TrackingUrl.Should().BeEqualTo("https://steadfast.com.bd/t/15BAEB8A");
        await result.SteadfastStatus.Should().BeEqualTo("in_review");
    }

    [Test]
    public async Task ParseCreateOrderResponse_ExtractsValidationErrors()
    {
        var errorJson = """
            {
              "status": 400,
              "message": "Validation failed",
              "errors": {
                "invoice": ["The invoice has already been taken."]
              }
            }
            """;

        var result = SteadfastCourierService.ParseCreateOrderResponse(errorJson);

        await result.Succeeded.Should().BeFalse();
        await result.Message.Contains("already been taken").Should().BeTrue();
    }
}
