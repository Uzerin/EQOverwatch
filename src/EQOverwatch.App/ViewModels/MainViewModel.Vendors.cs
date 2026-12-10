using System.IO;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Pipeline;
using EQOverwatch.Core.Vendors;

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
        if (nowUtc >= _nextVendorScan && Logs.Count > 0 && Interlocked.CompareExchange(ref _vendorsRunning, 1, 0) == 0)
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
    public string VendorsText(string name)
    {
        IReadOnlyList<VendorPrice> prices = VendorPriceStore.PricesFor(name, _vendors.Purchases(),
            SharedMobs()?.Vendors ?? (IReadOnlyList<SharedVendor>)Array.Empty<SharedVendor>());
        return prices.Count == 0
            ? "No vendor known"
            : string.Join(Environment.NewLine, prices.Select(p => p.Vendor + (string.IsNullOrEmpty(p.Zone) ? string.Empty : $" ({p.Zone})")
                                                                  + " · " + VendorPriceStore.PriceText(p.Copper)));
    }

    /// <summary>This PC's purchases on a server, newest first, for the daily mob stats share (no names).</summary>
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
