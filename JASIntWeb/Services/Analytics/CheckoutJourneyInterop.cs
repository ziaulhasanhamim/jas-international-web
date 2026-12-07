using Microsoft.JSInterop;

namespace JASIntWeb.Services.Analytics;

public sealed class CheckoutJourneyInterop(IJSRuntime js) : IAsyncDisposable
{
    private IJSObjectReference? module;
    public async ValueTask TrackAsync(string eventName, string? detail)
    {
        try
        {
            module ??= await js.InvokeAsync<IJSObjectReference>("import", "./Components/Pages/Checkout.razor.js");
            await module.InvokeVoidAsync("trackCheckout", eventName, detail);
        }
        catch (JSException) { }
        catch (OperationCanceledException) { }
        catch (InvalidOperationException) { }
    }
    public async ValueTask<JourneyIdentity?> ReadIdentityAsync()
    {
        try
        {
            module ??= await js.InvokeAsync<IJSObjectReference>("import", "./Components/Pages/Checkout.razor.js");
            return await module.InvokeAsync<JourneyIdentity?>("readIdentity");
        }
        catch (JSException) { return null; }
        catch (OperationCanceledException) { return null; }
        catch (InvalidOperationException) { return null; }
    }
    public sealed record JourneyIdentity(string? VisitorId, string? SessionId, bool Allowed = true);
    public async ValueTask DisposeAsync()
    {
        try { if (module is not null) await module.DisposeAsync(); }
        catch (JSException) { }
        catch (OperationCanceledException) { }
    }
}
