using System.IO;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Pipeline;
using EQOverwatch.Core.Vendors;

using EQOverwatch.Core.Spells;

namespace EQOverwatch.App.ViewModels;

/// <summary>
/// Merchant prices: purchases are read from the logs (once in the background for the old lines, then every minute for new ones), shared
/// with the mob stats, and shown on Missing Spells as each merchant that sells a spell, tome or skill with its median price.
/// </summary>
public sealed partial class MainViewModel
{
    private static readonly TimeSpan VendorScanEvery = TimeSpan.FromMinutes(1);

    private readonly VendorPriceStore _vendors = new();
    private DateTime _nextVendorScan = DateTime.MinValue;
    private int _vendorsRunning;
    private long _vendorsShown;
    private long _vendorGrowth = long.MinValue;

    /// <summary>The purchases read from the logs (for tests).</summary>
    public VendorPriceStore Vendors => _vendors;

    /// <summary>The last read of the logs for purchases (for tests).</summary>
    public Task VendorTask { get; private set; } = Task.CompletedTask;

    /// <summary>"Reading merchant prices from your logs: 3 of 40…" while the one-time read runs, then empty.</summary>
    public string VendorScanStatus { get; private set; } = string.Empty;

    private void InitializeVendors()
    {
        if (_dataDirectory is not null)
        {
            _vendors.SetStoragePath(Path.Combine(_dataDirectory, "vendors.json"));
        }
    }

    private void TickVendors(DateTime nowUtc)
    {
        if (nowUtc >= _nextVendorScan && Logs.Count > 0 && LogsGrew(ref _vendorGrowth, Logs.Count)
            && Interlocked.CompareExchange(ref _vendorsRunning, 1, 0) == 0)
        {
            _nextVendorScan = nowUtc + VendorScanEvery;
            List<(string Path, string Server)> logs = Logs.Where(l => !string.IsNullOrWhiteSpace(l.FilePath) && l.ServerName.Length > 0)
                .Select(l => (l.FilePath, l.ServerName))
                .DistinctBy(l => l.FilePath, StringComparer.OrdinalIgnoreCase)
                .ToList();
            VendorTask = ReadVendorsAsync(logs);
        }

        if (_vendors.Version != _vendorsShown)
        {
            _vendorsShown = _vendors.Version;
            RefreshOpenMissingSpells();
        }
    }

    /// <summary>Reads what is new in each log for purchases; the first time, every old line, slowly and paused during fights.</summary>
    public async Task ReadVendorsAsync(IReadOnlyList<(string Path, string Server)> logs)
    {
        bool first = !_vendors.Scanned;
        object? job = first ? StartReadJob("Reading merchant prices", logs.Select(l => l.Path).ToList()) : null;
        try
        {
            for (int i = 0; i < logs.Count; i++)
            {
                (string path, string server) = logs[i];
                if (first)
                {
                    ReadJobAt(i, path);
                    VendorScanStatus = $"Reading merchant prices from your logs: {i + 1} of {logs.Count}…";
                    RefreshOpenMissingSpells();
                }

                await HistoryThrottle.Run(() => _vendors.ScanLog(path, server, first ? () => HistoryThrottle.Wait() : null));
            }

            if (first)
            {
                _vendors.FinishScan();
                _nextMobStatsUpload.Clear(); // share the purchases found
            }
            else
            {
                _vendors.Flush();
            }
        }
        catch (Exception)
        {
            // read again next time
        }
        finally
        {
            EndReadJob(job);
            VendorScanStatus = string.Empty;
            Interlocked.Exchange(ref _vendorsRunning, 0);
            RefreshOpenMissingSpells();
        }
    }

    /// <summary>The merchants that sell what teaches <paramref name="name"/>, one per line: "Wellin Brookleap (Greater Faydark) · 5s 3c".</summary>
    public string VendorsText(string name) => VendorsText(name, null);

    /// <summary>Like <see cref="VendorsText(string)"/>, with only the merchants seen on <paramref name="server"/> (every server when null).</summary>
    public string VendorsText(string name, string? server)
    {
        IReadOnlyList<VendorPrice> prices = VendorPriceStore.PricesFor(name, PurchasesOn(server), SharedVendorsOn(server));
        if (prices.Count == 0 && SpellListSeed.VendorsFor(name, server is null ? null : SpellEras.ExpansionAt(server, DateTime.UtcNow)) is { Count: > 0 } listed)
        {
            return string.Join(Environment.NewLine, listed); // from the starting data, no price until someone buys there
        }

        return prices.Count == 0
            ? "No vendor known"
            : string.Join(Environment.NewLine, prices.Select(p => p.Vendor + (string.IsNullOrEmpty(p.Zone) ? string.Empty : $" ({p.Zone})")
                                                                  + " · " + VendorPriceStore.PriceText(p.Copper)));
    }

    /// <summary>
    /// Fills a drop row's Buy (the cheapest merchant's median price, every merchant in its tooltip) and Sell (what merchants pay, median)
    /// columns; "—" when no price is known.
    /// </summary>
    private Func<string, DropRowView, DropRowView> ItemPricer(string? server)
    {
        string? sellServer = server is null ? null : DropServerKey(server);
        Dictionary<string, IReadOnlyList<VendorPrice>> book = VendorPriceStore.PriceBook(PurchasesOn(sellServer), SharedVendorsOn(sellServer));
        IReadOnlyDictionary<string, long> sells = _plat.SellPrices(sellServer); // one pass for the whole table
        return (item, row) =>
        {
            IReadOnlyList<VendorPrice> buys = book.GetValueOrDefault(item.Trim()) ?? Array.Empty<VendorPrice>();
            long? sell = sells.TryGetValue(item.Trim(), out long price) ? price : null;
            return row with
            {
                Buy = buys.Count == 0 ? NoPrice : VendorPriceStore.PriceText(buys[0].Copper),
                BuyTip = buys.Count == 0 ? null : VendorLines(buys),
                Sell = sell is long s ? VendorPriceStore.PriceText(s) : NoPrice,
            };
        };
    }

    private const string NoPrice = "—";

    private static string VendorLines(IEnumerable<VendorPrice> prices) =>
        string.Join(Environment.NewLine, prices.Select(p => p.Vendor + (string.IsNullOrEmpty(p.Zone) ? string.Empty : $" ({p.Zone})")
                                                          + " · " + VendorPriceStore.PriceText(p.Copper)));

    /// <summary>"Buy: … / Sell: …": an item's merchants and what merchants pay for it, for the right-click Prices window.</summary>
    public string ItemPricesText(string item)
    {
        string? server = SelectedDropServer is { } picked ? DropServerKey(picked) : LastPlayedLog()?.ServerName;
        IReadOnlyList<VendorPrice> buys = VendorPriceStore.PricesForItem(item, PurchasesOn(server), SharedVendorsOn(server));
        long? sell = _plat.SellPrice(server, item.Trim());
        string buyText = buys.Count == 0 ? "Buy: no merchant known" : "Buy:" + Environment.NewLine + VendorLines(buys);
        string sellText = "Sell: " + (sell is long s ? VendorPriceStore.PriceText(s) + " (median)" : "never sold");
        string text = buyText + Environment.NewLine + Environment.NewLine + sellText;
        return UseSharedMobStats ? text : "⚠ Not from shared info: sharing is off, so only merchants your own logs saw are listed."
                                          + Environment.NewLine + Environment.NewLine + text;
    }

    /// <summary>Asks the window to show an item's prices next to the mouse (item, text).</summary>
    public event Action<string, string>? ShowItemPricesRequested;

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ShowItemPrices(object? row)
    {
        string? item = ItemOf(row);
        if (!string.IsNullOrWhiteSpace(item))
        {
            ShowItemPricesRequested?.Invoke(item.Trim(), ItemPricesText(item));
        }
    }

    /// <summary>The item a grid row is about (loot lines, drop rows, item search hits, scrolls), or null.</summary>
    private string? ItemOf(object? row) => row switch
    {
        LootLineRow l => l.Item,
        DropRowView d => d.StatsItem ?? (IsDropsByItem && d.IsHeading ? d.Name : null),
        EQOverwatch.Core.Characters.ItemHit h => h.Item,
        string s => s,
        null => null,
        _ => row.GetType().GetProperty("Item")?.GetValue(row) as string,
    };

    /// <summary>This PC's purchases on a server, newest first, for the daily mob stats share (no names).</summary>
    /// <summary>This PC's purchases on a server (every server when null): another server's era may sell what this one can't.</summary>
    private IReadOnlyList<VendorPurchase> PurchasesOn(string? server) =>
        server is null ? _vendors.Purchases() : _vendors.Purchases(server);

    /// <summary>Everyone's merchants on a server (pooled over every server when null, or from a service before 1.16.3).</summary>
    private IReadOnlyList<SharedVendor> SharedVendorsOn(string? server)
    {
        SharedMobStats? shared = SharedMobs(server);
        if (shared is null)
        {
            return Array.Empty<SharedVendor>();
        }

        return server is null ? shared.Vendors
            : _sharedMobs.ContainsKey(server) ? shared.VendorsHere ?? shared.Vendors
            : Array.Empty<SharedVendor>(); // that server's list isn't downloaded
    }

    private List<SharedBuy> SharedBuys(string server) =>
        _vendors.Purchases(server)
            .OrderByDescending(p => p.Time)
            .Take(20_000)
            .Select(p => new SharedBuy(p.Item, p.Vendor, p.Zone, p.Copper,
                new DateTimeOffset(DateTime.SpecifyKind(p.Time, DateTimeKind.Local)).ToUnixTimeSeconds()))
            .ToList();

    private void RefreshOpenMissingSpells()
    {
        void Reload()
        {
            foreach (WeakReference<CharacterDataViewModel> reference in _openProfiles.ToList())
            {
                if (reference.TryGetTarget(out CharacterDataViewModel? open) && open.SelectedTabIndex == CharacterDataViewModel.MissingSpellsTab)
                {
                    open.Reload();
                }
            }
        }

        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(Reload);
        }
        else
        {
            Reload();
        }
    }
}
