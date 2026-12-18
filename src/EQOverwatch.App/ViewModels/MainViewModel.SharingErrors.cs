using System.IO;
using System.Net.Http;
using EQOverwatch.Core;
using EQOverwatch.Core.Sharing;

namespace EQOverwatch.App.ViewModels;

// Sharing errors are kept (sharing.log), listed under Problems lately and, while any sharing is on, reported to the sharing service with
// the version that was running, so they can be fixed. An error that can't be reported yet waits for the next time the service answers.
public sealed partial class MainViewModel
{
    private static readonly TimeSpan SharingErrorSendGap = TimeSpan.FromMinutes(5);
    private readonly SharingErrorStore _sharingErrorStore = new();
    private ISharingErrorService? _sharingErrorService;
    private DateTime _lastSharingErrorSend = DateTime.MinValue;
    private bool _sendingSharingErrors;

    /// <summary>The kept errors (for tests).</summary>
    public SharingErrorStore SharingErrorStore => _sharingErrorStore;

    /// <summary>The last error report try (for tests).</summary>
    public Task SharingErrorTask { get; private set; } = Task.CompletedTask;

    public void ConfigureSharingErrors(ISharingErrorService service, string? folder)
    {
        _sharingErrorService = service;
        if (folder is not null)
        {
            _sharingErrorStore.SetStoragePath(folder);
        }
    }

    /// <summary>A sharing call failed: keeps it, lists it under Problems lately the first time it shows, and tries to report it.</summary>
    private void NoteSharingError(string kind, string error, bool newProblem, Exception? cause = null)
    {
        // The request, reply code and the server's own error text go with the report, so it can be fixed from the report alone.
        int status = cause is HttpRequestException { StatusCode: { } code } ? (int)code : -1;
        string? request = (cause as SharingServerException)?.Request;
        string? detail = cause is SharingServerException server ? server.Detail : cause is TaskCanceledException ? "timed out" : null;
        string clean = _sharingErrorStore.Add(kind, error, MyNames(), AppInfo.Version, Edition.Name, DateTime.UtcNow, status, request, detail);
        if (newProblem)
        {
            AddProblem($"Sharing ({kind}): {clean}");
        }

        SendSharingErrors();
    }

    /// <summary>Reports the kept errors while any sharing is on (at most every 5 minutes).</summary>
    private void SendSharingErrors()
    {
        DateTime now = DateTime.UtcNow;
        if (_sharingErrorService is not { } service || !AnySharingOn || _sendingSharingErrors || now - _lastSharingErrorSend < SharingErrorSendGap)
        {
            return;
        }

        IReadOnlyList<SharingError> pending = _sharingErrorStore.Pending();
        if (pending.Count == 0)
        {
            return;
        }

        _sendingSharingErrors = true;
        _lastSharingErrorSend = now;
        SharingErrorTask = Task.Run(async () =>
        {
            try
            {
                if (await service.SendAsync(_sharingErrorStore.Id, pending).ConfigureAwait(false))
                {
                    _sharingErrorStore.Sent(pending);
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
                // the service can't be reached: tried again later
            }
            finally
            {
                _sendingSharingErrors = false;
            }
        });
    }
}
