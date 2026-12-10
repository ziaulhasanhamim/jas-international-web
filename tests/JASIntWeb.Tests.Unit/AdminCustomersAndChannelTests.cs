using JASIntWeb.Persistence.Entities;
using JASIntWeb.Services;

namespace JASIntWeb.Tests.Unit;

public class AdminCustomersAndChannelTests
{
    [Test]
    public async Task NormalizePhone_NormalizesBangladeshFormatsConsistently()
    {
        await AdminCustomerDirectoryService.NormalizePhone("01711465078").Should().BeEqualTo("01711465078");
        await AdminCustomerDirectoryService.NormalizePhone("+8801711-465078").Should().BeEqualTo("01711465078");
        await AdminCustomerDirectoryService.NormalizePhone("8801711465078").Should().BeEqualTo("01711465078");
        await AdminCustomerDirectoryService.NormalizePhone("1711465078").Should().BeEqualTo("01711465078");
        await AdminCustomerDirectoryService.ToWhatsAppDigits("01711465078").Should().BeEqualTo("8801711465078");
    }

    [Test]
    public async Task BuildCustomerKey_GroupsNormalizedPhoneEmailAndUserFallback()
    {
        var key1 = AdminCustomerDirectoryService.BuildCustomerKey("+8801711-465078", null, null, 10);
        var key2 = AdminCustomerDirectoryService.BuildCustomerKey("01711465078", "other@example.com", 5, 20);
        await key1.Should().BeEqualTo("p-01711465078");
        await key2.Should().BeEqualTo(key1);

        var emailKey1 = AdminCustomerDirectoryService.BuildCustomerKey("", "Customer@Example.com", null, 30);
        var emailKey2 = AdminCustomerDirectoryService.BuildCustomerKey("", " customer@example.com ", null, 31);
        await emailKey1.Should().StartWith("e-");
        await emailKey2.Should().BeEqualTo(emailKey1);

        var userKey = AdminCustomerDirectoryService.BuildCustomerKey(null, null, 42, 32);
        await userKey.Should().BeEqualTo("u-42");

        var orderKey = AdminCustomerDirectoryService.BuildCustomerKey(null, null, null, 99);
        await orderKey.Should().BeEqualTo("o-99");
    }

    [Test]
    public async Task OrderChannelHelper_DetectsManualChannelsAndDefaultsWebsite()
    {
        await OrderChannelHelper.NormalizeSlug("WHATSAPP").Should().BeEqualTo("whatsapp");
        await OrderChannelHelper.NormalizeSlug("phone").Should().BeEqualTo("phone");
        await OrderChannelHelper.NormalizeSlug("messenger").Should().BeEqualTo("messenger");
        await OrderChannelHelper.NormalizeSlug("showroom").Should().BeEqualTo("showroom");
        await OrderChannelHelper.NormalizeSlug("unknown").Should().BeEqualTo("admin_manual");

        var whatsappOrder = new Order
        {
            Status = OrderStatus.Processing,
            DeliveryAddressId = 1,
            Subtotal = 1000m,
            DeliveryCharge = 0m,
            Total = 1000m,
            UtmSource = "whatsapp",
            UtmMedium = "admin_order"
        };
        var channel = OrderChannelHelper.GetManualChannel(whatsappOrder);
        await channel.Should().NotBeNull();
        await channel!.Label.Should().BeEqualTo("WhatsApp");
        await OrderChannelHelper.GetDisplayLabel(whatsappOrder).Should().BeEqualTo("WhatsApp");

        var webOrder = new Order
        {
            Status = OrderStatus.Pending,
            DeliveryAddressId = 1,
            Subtotal = 1000m,
            DeliveryCharge = 60m,
            Total = 1060m,
            UtmSource = "meta_ads",
            UtmMedium = "paid_social"
        };
        await OrderChannelHelper.GetManualChannel(webOrder).Should().BeNull();
        await OrderChannelHelper.GetDisplayLabel(webOrder).Should().BeEqualTo("Website");
    }

    [Test]
    public async Task CrmHelpers_BuildBackInStockWhatsAppUrlAndParseTags()
    {
        var tags = AdminCustomerDirectoryService.ParseTags("VIP, Showroom, vip, Wholesale , ");
        await tags.Count.Should().BeEqualTo(3);
        await tags[0].Should().BeEqualTo("VIP");

        var url = AdminCustomerDirectoryService.BuildBackInStockWhatsAppUrl(
            "01711465078",
            "Karim",
            "Amazfit GTR 4",
            isBackInStock: true,
            availableStock: 4);
        await url.Should().StartWith("https://wa.me/8801711465078?text=");
        await Uri.UnescapeDataString(url).Should().Contain("back in stock");
        await Uri.UnescapeDataString(url).Should().Contain("Amazfit GTR 4");
        await Uri.UnescapeDataString(url).Should().Contain("4 available");
    }
}
