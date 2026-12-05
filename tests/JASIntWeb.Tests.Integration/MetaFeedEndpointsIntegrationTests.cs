using System.Net;
using System.Xml.Linq;
using JASIntWeb.Tests.Integration.Infrastructure;

namespace JASIntWeb.Tests.Integration;

public class MetaFeedEndpointsIntegrationTests : JasIntegrationTestBase
{
    [Test]
    [Arguments("/feeds/meta.xml")]
    [Arguments("/api/feeds/meta-products.xml")]
    [Arguments("/feeds/google.xml")]
    public async Task CatalogXml_HttpBytesParseWithMatchingUtf8Declaration(string path)
    {
        var response = await Factory.CreateClient().GetAsync(path);
        await ((int)response.StatusCode).Should().BeEqualTo(200);
        await response.Content.Headers.ContentType!.CharSet.Should().BeEqualTo("utf-8");
        // Parse raw bytes: decoding to a .NET string first conceals declaration mismatches.
        await using var stream = await response.Content.ReadAsStreamAsync();
        var doc = XDocument.Load(stream);
        await doc.Declaration!.Encoding.Should().BeEqualTo("utf-8");
        await doc.Root!.Name.LocalName.Should().BeEqualTo("rss");
        await doc.Descendants("title").Any(x => x.Value.Contains("JAS International ·")).Should().BeTrue();
    }

    [Test]
    public async Task GetMetaProductsXml_ReturnsOkWithValidRssAndGoogleMerchantElements()
    {
        var client = Factory.CreateClient();
        var response = await client.GetAsync("/api/feeds/meta-products.xml");

        await ((int)response.StatusCode).Should().BeEqualTo(200);
        await response.Content.Headers.ContentType!.MediaType.Should().BeEqualTo("application/xml");

        var content = await response.Content.ReadAsStringAsync();
        await content.Should().Contain("<rss");
        await content.Should().Contain("xmlns:g=\"http://base.google.com/ns/1.0\"");
        await content.Should().Contain("<channel>");
        await content.Should().Contain("<title>JAS International · Meta Advantage+ Catalog</title>");
        await content.Should().Contain("<g:id>");
        await content.Should().Contain("<g:title>");
        await content.Should().Contain("<g:link>");
        await content.Should().Contain("<g:price>");
        await content.Should().Contain("<g:availability>");
    }

    [Test]
    public async Task GetMetaProductsCsv_ReturnsOkWithValidCsvHeaders()
    {
        var client = Factory.CreateClient();
        var response = await client.GetAsync("/api/feeds/meta-products.csv");

        await ((int)response.StatusCode).Should().BeEqualTo(200);
        await response.Content.Headers.ContentType!.MediaType.Should().BeEqualTo("text/csv");

        var content = await response.Content.ReadAsStringAsync();
        await content.Should().StartWith("id,title,description,availability,condition,price,link,image_link,brand,item_group_id");
    }

    [Test]
    public async Task GetGoogleMerchantXml_ReturnsOkWithShippingRules()
    {
        var client = Factory.CreateClient();
        var response = await client.GetAsync("/feeds/google.xml");

        await ((int)response.StatusCode).Should().BeEqualTo(200);
        await response.Content.Headers.ContentType!.MediaType.Should().BeEqualTo("application/xml");

        var content = await response.Content.ReadAsStringAsync();
        await content.Should().Contain("<rss");
        await content.Should().Contain("xmlns:g=\"http://base.google.com/ns/1.0\"");
        await content.Should().Contain("JAS International · Google Merchant Center Feed");
        await content.Should().Contain("<g:shipping>");
        await content.Should().Contain("Standard Delivery");
        await content.Should().Contain("120.00 BDT");
    }

    [Test]
    public async Task GetFeedsMetaXmlAndCsv_ReturnOk()
    {
        var client = Factory.CreateClient();
        var xmlResp = await client.GetAsync("/feeds/meta.xml");
        await ((int)xmlResp.StatusCode).Should().BeEqualTo(200);

        var csvResp = await client.GetAsync("/feeds/meta.csv");
        await ((int)csvResp.StatusCode).Should().BeEqualTo(200);
    }
}
