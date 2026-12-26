using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using System.Windows;
using System.Windows.Controls;

namespace ZecClient;

public partial class Terminal
{
    CollectionBook? book;
    readonly HashSet<int> savedItems = new();
    const int PageSize = 6;
    Collectible[] results = [], visible = [];
    int itemFilter, offset;
    bool newest;

    void SortItems(object sender, RoutedEventArgs e)
    {
        newest = !newest;
        SortListings.Content = newest ? "Lowest ask" : "Newest";
        SortListings.ToolTip = newest ? "Sort by price, lowest first" : "Sort by listing time, most recent first";
        SortHint.Text = newest ? "Newest listings first. Undated items follow dated listings." :
            "Search by number or trait. Lowest asking price first.";
        FilterItems(true);
    }
    Task gallery = Task.CompletedTask;
    CancellationTokenSource? artJob;
    readonly Dictionary<int, BitmapSource> artCache = new();
    Collectible? checkedItem;
    long checkedAt;

    async void LoadCollection(object sender, RoutedEventArgs e) => await RefreshCollection();

    Task RefreshCollection(Collectible? check = null)
    {
        ClearCheckout();
        StopGallery();
        ShowPortrait(Collectibles.SelectedItem as Collectible);
        return Run("Reading the zkSNARKs collection from Zilk Road…",
            "Missing, stale or invalid market data. No purchase started.", async token =>
        {
            var fresh = await data.ReadCollection(token);
            token.ThrowIfCancellationRequested();
            if (book != null && fresh.At < book.At) return "Discarded an older market snapshot.";
            book = fresh;
            FloorPrice.Text = "FLOOR    " + (book.Listed == 0 ? "·" : Collectible.Price(book.Items[0].Ask) + " ZEC");
            CollectionStats.Text = $"{book.Listed:N0} for sale   /   {book.Items.Length:N0} active";
            FilterItems(newest && check == null);
            if (check == null) return "Zilk Road snapshot. Prices can change. No wallet connected.";
            if (!fresh.Matches(check, DateTimeOffset.UtcNow) ||
                Collectibles.SelectedItem is not Collectible selected || selected.Id != check.Id)
                return "Listing changed or unavailable. Review the current results.";
            checkedItem = selected;
            checkedAt = Environment.TickCount64;
            Checkout.Content = "Review in ZEC Client";
            CheckoutHelp.Text = $"Review {selected.Number} at {selected.Offer} ZEC. You’ll sign in before placing an order.";
            return "Listing checked. Open checkout within 30 seconds. No payment has been made.";
        });
    }

    void ClearCheckout()
    {
        checkedItem = null;
        Checkout.Content = "Check listing";
        Checkout.IsEnabled = Collectibles.SelectedItem is Collectible { Available: true };
        CheckoutHelp.Text = "Check the price first. Your sign-in memo arrives in Wallet › Activity.";
    }

    internal Collectible? TakeCheckout(DateTimeOffset now, long tick)
    {
        var item = checkedItem;
        ClearCheckout();
        return item != null && ReferenceEquals(item, Collectibles.SelectedItem)
            && tick - checkedAt is >= 0 and < 30000 && book?.Matches(item, now) == true ? item : null;
    }

    async void CheckoutClick(object sender, RoutedEventArgs e)
    {
        if (pending != null || Collectibles.SelectedItem is not Collectible { Available: true } item) return;
        var checkedListing = TakeCheckout(DateTimeOffset.UtcNow, Environment.TickCount64);
        if (checkedListing == null)
        {
            await RefreshCollection(item);
            return;
        }
        if (Window.GetWindow(this) is Suite suite)
        {
            Status.Text = "Checkout ready. No payment has been sent.";
            suite.BeginCheckout(checkedListing);
        }
    }

    void ChangeFilter(object sender, RoutedEventArgs e)
    {
        itemFilter = (itemFilter + 1) % 4;
        FilterButton.Content = itemFilter switch { 1 => "All items", 2 => "With bids", 3 => "Saved", _ => "For sale" };
        FilterItems();
    }

    void FindCollectible(object sender, TextChangedEventArgs e) => FilterItems();

    void FilterItems(bool start = false)
    {
        if (book == null) return;
        var query = CollectibleSearch.Text.Trim();
        if (query.StartsWith('#')) query = query[1..];
        bool exact = int.TryParse(query, System.Globalization.NumberStyles.None, Inv, out int id);
        int? previous = (Collectibles.SelectedItem as Collectible)?.Id;
        var items = (newest ? book.Recent : book.Items).Where(v => (itemFilter switch
        {
            1 => true, 2 => v.Bid.HasValue, 3 => savedItems.Contains(v.Id), _ => v.Available
        }) && (query.Length == 0 || (exact ? v.Id == id : v.Traits.Contains(query, StringComparison.OrdinalIgnoreCase)))).ToArray();
        results = items;
        int selected = start ? 0 : Math.Max(0, Array.FindIndex(results, v => v.Id == previous));
        offset = selected / PageSize * PageSize;
        ShowItems(selected - offset);
    }

    void ItemPage(object sender, RoutedEventArgs e)
    {
        int next = offset + PageSize * int.Parse((string)((Button)sender).Tag, Inv);
        if (next < 0 || next >= results.Length) return;
        offset = next;
        ShowItems(0);
    }

    void ShowItems(int selected)
    {
        StopGallery();
        foreach (var old in visible) old.Paint(null);
        visible = results.Skip(offset).Take(PageSize).ToArray();
        Collectibles.ItemsSource = visible;
        if (visible.Length > 0) Collectibles.SelectedIndex = selected;
        NoCollectibles.Visibility = visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoCollectibles.Text = "No matching items in this filter.";
        PrevItems.IsEnabled = offset > 0;
        NextItems.IsEnabled = offset + PageSize < results.Length;
        string range = visible.Length == 0 ? "0" : $"{offset+1:N0}–{offset+visible.Length:N0}";
        CollectionTime.Text = $"{range} of {results.Length:N0}   /   {book!.At.UtcDateTime:HH:mm:ss} UTC";
        ShowGallery();
    }

    void SaveCollectible(object sender, RoutedEventArgs e)
    {
        if (Collectibles.SelectedItem is not Collectible v) return;
        if (!savedItems.Add(v.Id)) savedItems.Remove(v.Id);
        SaveItem.Content = savedItems.Contains(v.Id) ? "Saved" : "Save";
        if (itemFilter == 3) FilterItems();
    }

    void SelectCollectible(object sender, SelectionChangedEventArgs e)
    {
        ClearCheckout();
        var item = Collectibles.SelectedItem as Collectible;
        SaveItem.IsEnabled = item != null;
        ShowPortrait(item);
        CollectibleTitle.Text = item == null ? "Select an item" : $"zkSNARK {item.Number}";
        SaveItem.Content = item != null && savedItems.Contains(item.Id) ? "Saved" : "Save";
        ItemAsk.Text = item?.Offer ?? "·";
        ItemStats.Text = $"Bid    {Collectible.Price(item?.Bid)}\nLast   {Collectible.Price(item?.Last)}";
        ListingTime.Text = item?.ListedAt is DateTimeOffset stamp ? $"Listed {stamp.UtcDateTime:dd MMM yyyy HH:mm} UTC" :
            item?.Available == true ? "Listing time unavailable" : "";
        System.Windows.Automation.AutomationProperties.SetName(Portrait, item == null ? "Artwork" : $"zkSNARK {item.Number} artwork");
        RankLabel.Text = item == null ? "" : "Rank   " + item.Rarity;
        ItemTraits.Text = item?.Traits ?? "Select a piece to inspect its traits.";
        if (item != null) Finish.Rise(Portrait,0,10);
    }

    void ShowPortrait(Collectible? item)
    {
        Portrait.Source = item?.Art;
        ArtPlaceholder.Visibility = Portrait.Source == null ? Visibility.Visible : Visibility.Collapsed;
        ArtPlaceholder.Text = TextOnly.IsChecked == true ? "TEXT ONLY" : artJob != null ? "LOADING" : "NO ART";
        LoadArt.IsEnabled = item != null && TextOnly.IsChecked != true && artJob == null;
    }

    void StopGallery()
    {
        artJob?.Cancel();
        artJob = null;
    }

    void ArtModeChanged(object sender, RoutedEventArgs e)
    {
        StopGallery();
        if (TextOnly.IsChecked == true)
        {
            artCache.Clear();
            foreach (var item in visible) item.Paint(null);
        }
        ShowGallery();
    }

    void LoadPortrait(object sender, RoutedEventArgs e)
    {
        if (Collectibles.SelectedItem is not Collectible v) return;
        artCache.Remove(v.Id);
        v.Paint(null);
        ShowGallery();
    }

    void ShowGallery()
    {
        StopGallery();
        var selected = Collectibles.SelectedItem as Collectible;
        if (selected == null || TextOnly.IsChecked == true || closed)
        {
            ShowPortrait(selected);
            return;
        }
        artJob = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        ShowPortrait(selected);
        gallery = LoadVisibleArt(artJob, selected);
    }

    async Task LoadVisibleArt(CancellationTokenSource job, Collectible selected)
    {
        // Only the current page owns images. Skip intermediate searches on fast input.
        try
        {
            await Task.Delay(220, job.Token);
            var page = visible.OrderByDescending(x => x.Id == selected.Id).ToArray();
            for (int i = 0; i < page.Length; i += 2)
            {
                job.Token.ThrowIfCancellationRequested();
                await Task.WhenAll(page.Skip(i).Take(2).Select(LoadOne));
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (artJob == job)
            {
                artJob = null;
                ShowPortrait(Collectibles.SelectedItem as Collectible);
            }
            job.Dispose();
        }

        async Task LoadOne(Collectible item)
        {
            try
            {
                if (!artCache.TryGetValue(item.Id, out var image))
                {
                    image = await data.ReadPortrait(item.Id, job.Token);
                    job.Token.ThrowIfCancellationRequested();
                    if (artCache.Count >= 18) artCache.Remove(artCache.Keys.First());
                    artCache[item.Id] = image;
                }
                item.Paint(image);
                if (ReferenceEquals(item, Collectibles.SelectedItem)) ShowPortrait(item);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A missing image never invalidates a price or triggers another provider.
            }
        }
    }
}
