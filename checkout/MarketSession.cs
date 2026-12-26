using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using System;
using System.IO;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ZecClient;

// Authentication stays in an ephemeral, first-party WebView2 profile. No host
// objects, DOM scraping, credential export or web-to-wallet messages.
internal sealed class MarketSession(WebView2 view) : IDisposable
{
    const string Origin = "https://zilkroad.com";
    const string Start = Origin + "/account";
    readonly DirectoryInfo profile = Directory.CreateTempSubdirectory("zec-checkout-");
    readonly CancellationTokenSource closed = new();
    CoreWebView2? browser;
    bool busy, openingOrder;

    internal static bool Allowed(string? source) =>
        Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.GetLeftPart(UriPartial.Authority) == Origin &&
        uri.AbsolutePath is "/account" or "/account/" && uri.UserInfo.Length == 0;

    internal async Task StartAsync()
    {
        var env = await CoreWebView2Environment.CreateAsync(null, profile.FullName);
        var options = env.CreateCoreWebView2ControllerOptions();
        options.IsInPrivateModeEnabled = true;
        await view.EnsureCoreWebView2Async(env, options);
        closed.Token.ThrowIfCancellationRequested();
        browser = view.CoreWebView2;
        var settings = browser.Settings;
        settings.AreHostObjectsAllowed = settings.IsWebMessageEnabled = false;
        settings.AreDevToolsEnabled = settings.AreDefaultContextMenusEnabled = false;
        settings.IsPasswordAutosaveEnabled = settings.IsGeneralAutofillEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = settings.IsBuiltInErrorPageEnabled = false;
        browser.NewWindowRequested += (_, e) => e.Handled = true;
        browser.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        browser.DownloadStarting += (_, e) => e.Cancel = true;
        browser.NavigationStarting += (_, e) => e.Cancel = busy || !Allowed(e.Uri);
        browser.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        browser.AddWebResourceRequestedFilter(Origin + "/api/market/*", CoreWebView2WebResourceContext.All,
            CoreWebView2WebResourceRequestSourceKinds.All);
        browser.WebResourceRequested += (_, e) =>
        {
            if (e.Request.Method == "GET") return;
            if (openingOrder && e.Request.Method == "POST" && e.Request.Uri == Origin + "/api/market/orders")
            {
                openingOrder = false;
                return;
            }
            e.Response = env.CreateWebResourceResponse(null, 403, "Forbidden", "");
        };
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        browser.NavigationCompleted += (_, e) => ready.TrySetResult(e.IsSuccess && Allowed(browser.Source));
        browser.Navigate(Start);
        if (!await ready.Task.WaitAsync(TimeSpan.FromSeconds(35), closed.Token)) throw new IOException();
    }

    internal Task<JsonElement> Account() => Request("/me");
    internal Task<JsonElement> Item(Listing listing) => Request(FormattableString.Invariant($"/snarks/{listing.Item}"));
    internal Task<JsonElement> Open(Listing listing, Buyer buyer) =>
        Request("/market/orders", new { listingId = listing.Id, buyerAddress = buyer.Address });
    internal Task<JsonElement> Read(Order order) => Request("/market/orders/" + Uri.EscapeDataString(order.Code));

    async Task<JsonElement> Request(string path, object? payload = null)
    {
        if (busy || browser == null || !Allowed(browser.Source)) throw new IOException();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(18));
        var token = limit.Token;
        string url = Origin + "/api" + path;
        string method = payload == null ? "GET" : "POST";
        var reply = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool received = false;
        async void Receive(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs args)
        {
            try
            {
                if (received || args.Request.Uri != url || args.Request.Method != method) return;
                received = true;
                if (args.Response.StatusCode is < 200 or >= 300 || !Allowed(browser.Source) ||
                    !args.Response.Headers.GetHeader("Content-Type").StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException();
                using var stream = await args.Response.GetContentAsync();
                using var buffer = new MemoryStream();
                byte[] chunk = new byte[16384];
                while (await stream.ReadAsync(chunk, token) is int count && count != 0)
                {
                    if (buffer.Length + count > 1048576) throw new InvalidDataException();
                    buffer.Write(chunk, 0, count);
                }
                using var doc = JsonDocument.Parse(buffer.GetBuffer().AsMemory(0, (int)buffer.Length),
                    new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 24 });
                reply.TrySetResult(doc.RootElement.Clone());
            }
            catch (Exception) { reply.TrySetException(new IOException()); }
        }

        busy = true;
        openingOrder = payload != null;
        browser.WebResourceResponseReceived += Receive;
        try
        {
            var options = JsonSerializer.Serialize(new
            {
                method, credentials = "same-origin", cache = "no-store", redirect = "error", mode = "same-origin",
                headers = payload == null ? null : new Dictionary<string, string> { ["Content-Type"] = "application/json" },
                body = payload == null ? null : JsonSerializer.Serialize(payload)
            }, new JsonSerializerOptions {
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
            });
            // Consume the browser response too. Leaving its body unread can stall
            // GetContentAsync even after the response headers have arrived.
            await browser.ExecuteScriptAsync("void fetch(" + JsonSerializer.Serialize(url) + "," + options + ").then(r => r.arrayBuffer()).catch(() => {})")
                .WaitAsync(token);
            return await reply.Task.WaitAsync(token);
        }
        finally
        {
            openingOrder = busy = false;
            if (!closed.IsCancellationRequested) browser.WebResourceResponseReceived -= Receive;
        }
    }

    public void Dispose()
    {
        closed.Cancel();
        view.Dispose();
        // The runtime can keep files open briefly after the last control closes.
        if (profile.Parent?.FullName != Path.TrimEndingDirectorySeparator(Path.GetTempPath()) ||
            !profile.Name.StartsWith("zec-checkout-", StringComparison.Ordinal)) return;
        for (int i = 0; i < 12; i++)
        {
            try { profile.Delete(true); return; }
            catch (DirectoryNotFoundException) { return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(80); }
        }
    }
}
