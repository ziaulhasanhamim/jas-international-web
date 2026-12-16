using JASIntWeb.Services.Meta;
using JASIntWeb.Services;
using JASIntWeb.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace JASIntWeb.Tests.Unit;

public class MetaOrderLifecycleTests
{
    private static Order CreateOrder(OrderStatus status) => new()
    {
        Status = status, DeliveryAddressId = 1, Subtotal = 690m,
        DeliveryCharge = 130m, Total = 820m, MarketingConsent = true,
        Fbp = "fb.1.1796400451596.123456789",
        Fbc = "fb.1.1796400451596.CaseSensitiveClickId",
        ClientIpAddress = "192.0.2.10", ClientUserAgent = "CustomerBrowser",
        Items = [new OrderItem
        {
            ProductVariantId = 34, ProductName = "Hoco EQ34 Plus", VariantName = "Black",
            UnitPrice = 690m, Quantity = 1, LineTotal = 690m
        }]
    };

    private static MetaConversionsApiService CreateService(MetaCapiQueue queue) => new(
        Substitute.For<IHttpClientFactory>(), new ConfigurationBuilder().Build(),
        null!, queue, NullLogger<MetaConversionsApiService>.Instance);

    private static async Task<List<MetaCapiEventPayload>> Drain(MetaCapiQueue queue)
    {
        var events = new List<MetaCapiEventPayload>();
        await using var reader = queue.ReadAllAsync(CancellationToken.None).GetAsyncEnumerator();
        while (queue.PendingCount > 0 && await reader.MoveNextAsync()) events.Add(reader.Current);
        return events;
    }

    [Test]
    [Arguments(OrderStatus.Pending)]
    [Arguments(OrderStatus.InTransit)]
    [Arguments(OrderStatus.Delivered)]
    [Arguments(OrderStatus.Cancelled)]
    public async Task Purchase_RejectsUnconfirmedDeliveredAndCancelledOrders(OrderStatus status)
    {
        var queue = new MetaCapiQueue();
        await (await CreateService(queue).EnqueuePurchaseEventAsync(CreateOrder(status))).Should().BeFalse();
        await queue.PendingCount.Should().BeEqualTo(0);
    }

    [Test]
    public async Task OrderPlacement_QueuesCustomEventWithoutPurchase()
    {
        var queue = new MetaCapiQueue();
        var order = CreateOrder(OrderStatus.Pending);
        await (await CreateService(queue).EnqueueOrderPlacedEventAsync(order)).Should().BeTrue();
        var events = await Drain(queue);
        await events.Count.Should().BeEqualTo(1);
        await events[0].EventName.Should().BeEqualTo("OrderPlaced");
        await events[0].EventId.Should().BeEqualTo($"placed_{order.PublicToken}");
        await events[0].CustomData!.Value.Should().BeEqualTo(820m);
    }

    [Test]
    public async Task Processing_QueuesPurchaseWithCustomerAttribution()
    {
        var queue = new MetaCapiQueue();
        var order = CreateOrder(OrderStatus.Processing);
        await (await CreateService(queue).EnqueuePurchaseEventAsync(order)).Should().BeTrue();
        var events = await Drain(queue);
        await events.Count.Should().BeEqualTo(1);
        var purchase = events.Single(e => e.EventName == "Purchase");
        await purchase.EventId.Should().BeEqualTo(order.PublicToken.ToString());
        await purchase.UserData.Fbc.Should().BeEqualTo(order.Fbc);
        await purchase.UserData.ClientUserAgent.Should().BeEqualTo("CustomerBrowser");
        await purchase.CustomData!.Currency.Should().BeEqualTo("BDT");
        await purchase.CustomData.Value.Should().BeEqualTo(820m);
        await order.MetaPurchaseSent.Should().BeFalse();
    }

    [Test]
    public async Task Purchase_UsesCustomerSnapshotAndOmitsMismatchedClick()
    {
        var queue = new MetaCapiQueue();
        var order = CreateOrder(OrderStatus.Processing);
        order.Fbclid = "CaseSensitiveClickId";
        order.Fbc = "fb.1.1796400451596.casesensitiveclickid";
        order.Fbp = null;
        order.TrackingVisitorId = "vid_original_customer";
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        context.Request.Headers.Cookie = "_fbc=fb.1.1796400451596.AdminClick; _fbp=fb.1.1796400451596.987654321";

        await (await CreateService(queue).EnqueuePurchaseEventAsync(order, httpContext: context)).Should().BeTrue();
        var purchase = (await Drain(queue)).Single().UserData;
        await purchase.Fbc.Should().BeNull();
        await purchase.Fbp.Should().BeNull();
        await purchase.ExternalId.Should().BeEqualTo("vid_original_customer");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Delivery_NeverQueuesAnotherPurchase(bool sent)
    {
        var queue = new MetaCapiQueue();
        var order = CreateOrder(OrderStatus.Delivered);
        order.MetaPurchaseSent = sent;
        await (await CreateService(queue).EnqueueDeliveredEventAsync(order)).Should().BeTrue();
        var events = await Drain(queue);
        await events.Count.Should().BeEqualTo(1);
        await events[0].EventName.Should().BeEqualTo("OrderDelivered");
    }

    [Test]
    public async Task Processing_DoesNotResendAcknowledgedPurchase()
    {
        var queue = new MetaCapiQueue();
        var order = CreateOrder(OrderStatus.Processing);
        order.MetaPurchaseSent = true;
        await (await CreateService(queue).EnqueuePurchaseEventAsync(order)).Should().BeFalse();
        await queue.PendingCount.Should().BeEqualTo(0);
    }

    [Test]
    public async Task Cancellation_QueuesCancellationWithoutPurchase()
    {
        var queue = new MetaCapiQueue();
        var order = CreateOrder(OrderStatus.Cancelled);
        await (await CreateService(queue).EnqueueCancelledEventAsync(order)).Should().BeTrue();
        var events = await Drain(queue);
        await events.Count.Should().BeEqualTo(1);
        await events[0].EventName.Should().BeEqualTo("OrderCancelled");
        await events[0].EventId.Should().BeEqualTo($"cancel_{order.PublicToken}");
        await events[0].CustomData!.OrderId.Should().BeEqualTo(order.Id.ToString());
    }

    [Test]
    public async Task Lifecycle_RejectsStatusMismatchesAndOptedOutOrders()
    {
        var queue = new MetaCapiQueue();
        var service = CreateService(queue);
        await (await service.EnqueueCancelledEventAsync(CreateOrder(OrderStatus.Pending))).Should().BeFalse();
        await (await service.EnqueueDeliveredEventAsync(CreateOrder(OrderStatus.Pending))).Should().BeFalse();
        var optedOut = CreateOrder(OrderStatus.Delivered);
        optedOut.MarketingConsent = false;
        await (await service.EnqueueDeliveredEventAsync(optedOut)).Should().BeFalse();
        await queue.PendingCount.Should().BeEqualTo(0);
    }

    [Test]
    [Arguments(OrderStatus.Pending, false, "OrderPlaced")]
    [Arguments(OrderStatus.Processing, false, "Purchase")]
    [Arguments(OrderStatus.Processing, true, null)]
    [Arguments(OrderStatus.InTransit, false, null)]
    [Arguments(OrderStatus.Delivered, false, null)]
    [Arguments(OrderStatus.Cancelled, false, null)]
    [Arguments(OrderStatus.Delivered, true, null)]
    public async Task Confirmation_OnlyRendersPurchaseDuringProcessing(OrderStatus status, bool sent, string? eventName)
    {
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var order = CreateOrder(status);
        order.MetaPurchaseSent = sent;
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var component = await renderer.RenderComponentAsync<JASIntWeb.Components.Common.MetaPurchaseEvent>(
                ParameterView.FromDictionary(new Dictionary<string, object?> { ["Order"] = order }));
            return component.ToHtmlString();
        });
        if (eventName == null)
            await html.Contains("data-meta-event").Should().BeFalse();
        else
            await html.Contains($"data-meta-event=\"{eventName}\"").Should().BeTrue();
    }

    [Test]
    [Arguments(1, null, true)]
    [Arguments(0, null, false)]
    [Arguments(1, "TEST123", false)]
    public async Task Worker_OnlyMarksPurchaseSentAfterCompleteLiveAcknowledgement(int received, string? testCode, bool expectedSent)
    {
        var collection = new ServiceCollection();
        collection.AddLogging();
        collection.AddHybridCache();
        var databaseName = Guid.NewGuid().ToString();
        collection.AddDbContextFactory<AppDbContext>(options => options.UseInMemoryDatabase(databaseName)
            .ReplaceService<IModelCustomizer, LifecycleModelCustomizer>());
        collection.AddScoped<DeliverySettingsService>();
        await using var services = collection.BuildServiceProvider();
        var factory = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        var order = CreateOrder(OrderStatus.Delivered);
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Orders.Add(order);
            db.DeliverySettings.Add(new DeliverySettings { MetaTrackingEnabled = true });
            await db.SaveChangesAsync();
        }

        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new AcknowledgementHandler(received, finished);
        var clients = Substitute.For<IHttpClientFactory>();
        clients.CreateClient("MetaCAPI").Returns(_ => new HttpClient(handler, disposeHandler: false));
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Meta:PixelId"] = "123", ["Meta:AccessToken"] = "test-only-token", ["Meta:TestEventCode"] = testCode
        }).Build();
        var queue = new MetaCapiQueue();
        await queue.EnqueueAsync(new MetaCapiEventPayload
        {
            EventName = "Purchase", EventId = order.PublicToken.ToString(), UserData = new MetaUserData()
        });
        using var worker = new MetaCapiBackgroundWorker(queue, services.GetRequiredService<IServiceScopeFactory>(),
            clients, config, NullLogger<MetaCapiBackgroundWorker>.Instance);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await using var db = await factory.CreateDbContextAsync();
            var saved = await db.Orders.SingleAsync();
            await saved.MetaPurchaseSent.Should().BeEqualTo(expectedSent);
            await saved.MetaEventId.Should().BeEqualTo(expectedSent ? order.PublicToken.ToString() : null);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    private sealed class AcknowledgementHandler(int received, TaskCompletionSource finished) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ObservedContent($"{{\"events_received\":{received}}}", finished)
            });
    }

    private sealed class ObservedContent(string json, TaskCompletionSource finished)
        : StringContent(json, System.Text.Encoding.UTF8, "application/json")
    {
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) finished.TrySetResult();
        }
    }

    public sealed class LifecycleModelCustomizer(ModelCustomizerDependencies dependencies) : ModelCustomizer(dependencies)
    {
        public override void Customize(ModelBuilder modelBuilder, DbContext context)
        {
            base.Customize(modelBuilder, context);
            // PostgreSQL full-text search is unrelated to order event acknowledgement.
            modelBuilder.Entity<Product>().Ignore("SearchVector");
        }
    }
}
