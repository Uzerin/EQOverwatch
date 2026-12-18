using System.IO;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core.Characters;

namespace EQOverwatch.App.ViewModels;

// Settings › Sharing › Phone item search: the phone page searches everyone's shared drops, and with this switched on, your own items.
public sealed partial class MainViewModel
{
    internal static readonly TimeSpan PhoneItemsCheckEvery = TimeSpan.FromMinutes(10);

    private const string PhoneItemsWarning =
        "Once your inventory files change (checked every 10 minutes), this uploads every item on your characters and in your shared banks, " +
        "WITH your character names and servers, so your phone can search them.\n\nOnly someone with your private phone link (the QR code) can " +
        "see them. Don't share that link. New link makes the old one stop working, and switching this off deletes them from the service.";

    private IPhoneItemsService? _phoneService;
    private string _phoneKey = string.Empty;
    private string _phoneFingerprint = string.Empty;
    private DateTime _nextPhoneCheck = DateTime.MinValue;
    private bool _phoneBusy;

    /// <summary>Upload your characters' items for the phone page (off by default; asks first).</summary>
    [ObservableProperty]
    private bool _phoneItemSearch;

    /// <summary>The phone page's address: with your private key when phone item search is on.</summary>
    [ObservableProperty]
    private string _phoneLink = PhoneItems.Link(null, null);

    [ObservableProperty]
    private string _phoneItemsStatus = string.Empty;

    /// <summary>The last phone upload or take-down (for tests).</summary>
    public Task PhoneItemsTask { get; private set; } = Task.CompletedTask;

    public void ConfigurePhoneItems(IPhoneItemsService service)
    {
        _phoneService = service;
        _nextPhoneCheck = DateTime.MinValue;
    }

    private void RestorePhoneItems(Core.Settings.AppSettings settings)
    {
        _phoneKey = settings.PhoneKey ?? string.Empty;
        _phoneFingerprint = settings.PhoneItemsFingerprint ?? string.Empty;
        PhoneItemSearch = settings.PhoneItemSearch;
        UpdatePhoneLink();
    }

    private void SavePhoneItems(Core.Settings.AppSettings settings)
    {
        settings.PhoneItemSearch = PhoneItemSearch;
        settings.PhoneKey = _phoneKey;
        settings.PhoneItemsFingerprint = _phoneFingerprint;
    }

    partial void OnPhoneItemSearchChanged(bool value)
    {
        if (_restoring)
        {
            return;
        }

        if (value && !_dialogs.Confirm("Search your items from your phone?", PhoneItemsWarning))
        {
            _restoring = true;
            PhoneItemSearch = false;
            _restoring = false;
            return;
        }

        if (value)
        {
            if (_phoneKey.Length == 0)
            {
                _phoneKey = PhoneItems.NewKey();
            }

            _phoneFingerprint = string.Empty;
            _nextPhoneCheck = DateTime.MinValue;
            PhoneItemsStatus = "Your items are uploaded within a minute. Then scan the code with your phone.";
        }
        else
        {
            PhoneItemsTask = TakeDownPhoneItemsAsync();
        }

        RequestSave();
        UpdatePhoneLink();
    }

    private void UpdatePhoneLink()
    {
        string link = PhoneItems.Link(LastPlayedLog()?.ServerName, PhoneItemSearch ? _phoneKey : null);
        if (!string.Equals(link, PhoneLink, StringComparison.Ordinal))
        {
            PhoneLink = link;
        }
    }

    /// <summary>Every tick: every 10 minutes, uploads your items when they changed since the last upload.</summary>
    public void RefreshPhoneItems(DateTime nowUtc)
    {
        UpdatePhoneLink();
        if (!PhoneItemSearch || _phoneBusy || _phoneService is null || nowUtc < _nextPhoneCheck)
        {
            return;
        }

        _nextPhoneCheck = nowUtc + PhoneItemsCheckEvery;
        IReadOnlyList<(string Server, ItemHit Hit)> items = CharacterPlanner.AllItems(_characterData.All(), _characterData.SharedBanks());
        if (items.Count == 0)
        {
            PhoneItemsStatus = "No inventory files read yet. Use /outputfile inventory in game (Characters tab).";
            return;
        }

        string json = PhoneItems.Json(items);
        string fingerprint = PhoneItems.Fingerprint(json + "|" + _phoneKey);
        if (fingerprint == _phoneFingerprint)
        {
            return;
        }

        int characters = items.Select(i => i.Hit.Character).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        PhoneItemsTask = UploadPhoneItemsAsync(_phoneService, PhoneItems.Gzip(json), fingerprint, items.Count, characters);
    }

    private async Task UploadPhoneItemsAsync(IPhoneItemsService service, byte[] gzip, string fingerprint, int count, int characters)
    {
        _phoneBusy = true;
        try
        {
            EnsureSharingId();
            if (await service.UploadAsync(_levelingId, _levelingKey, _phoneKey, gzip))
            {
                _phoneFingerprint = fingerprint;
                RequestSave();
                PhoneItemsStatus = $"Uploaded {count:N0} items from {characters:N0} characters and banks at {DateTime.Now:t}.";
                ReportSharing("Phone items", null);
            }
            else
            {
                _nextPhoneCheck = DateTime.MinValue; // uploaded a moment ago: try again at the next tick after the service allows it
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            PhoneItemsStatus = "Couldn't upload your items yet: " + ex.Message;
            ReportSharing("Phone items", ex.Message, ex);
        }
        finally
        {
            _phoneBusy = false;
        }
    }

    private async Task TakeDownPhoneItemsAsync()
    {
        _phoneFingerprint = string.Empty;
        if (_phoneService is null || _levelingId.Length == 0 || _levelingKey.Length == 0)
        {
            PhoneItemsStatus = "Off. The phone page still searches everyone's shared drops.";
            return;
        }

        try
        {
            await _phoneService.DeleteAsync(_levelingId, _levelingKey);
            PhoneItemsStatus = "Off. Your items were deleted from the service.";
            ReportSharing("Phone items", null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            PhoneItemsStatus = "Couldn't delete your items yet: " + ex.Message;
            ReportSharing("Phone items", ex.Message, ex);
        }
    }

    [RelayCommand]
    private void CopyPhoneLink()
    {
        try
        {
            _clipboard.SetText(PhoneLink);
            PhoneItemsStatus = PhoneItemSearch
                ? "Copied your private link. Open it on your phone only; it shows your items."
                : "Copied the link. It searches everyone's shared drops.";
        }
        catch (Exception ex)
        {
            PhoneItemsStatus = "Couldn't copy: " + ex.Message;
        }
    }

    /// <summary>Makes a new private key: the old link stops working at the next upload.</summary>
    [RelayCommand]
    private void NewPhoneLink()
    {
        if (!PhoneItemSearch || !_dialogs.Confirm("Make a new phone link?", "The old link and QR code stop working. Scan the new code on your phone."))
        {
            return;
        }

        _phoneKey = PhoneItems.NewKey();
        _phoneFingerprint = string.Empty;
        _nextPhoneCheck = DateTime.MinValue;
        RequestSave();
        UpdatePhoneLink();
        PhoneItemsStatus = "New link made. Your items are uploaded under it within a minute.";
    }
}
