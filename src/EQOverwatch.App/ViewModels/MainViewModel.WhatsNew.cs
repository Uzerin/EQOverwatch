using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core;
using EQOverwatch.Core.Updates;

namespace EQOverwatch.App.ViewModels;

// The What's New window: the first time a new version opens, the changelog sections between the version you had and this one. The notes
// are the README's changelog, built into the app.
public sealed partial class MainViewModel
{
    private string _whatsNewSeenVersion = string.Empty;

    /// <summary>Show the What's New window the first time a new version opens (Settings, General; "Do not show again" turns it off).</summary>
    [ObservableProperty]
    private bool _showWhatsNewAfterUpdates = true;

    partial void OnShowWhatsNewAfterUpdatesChanged(bool value) => RequestSave();

    private static IReadOnlyList<ReleaseNote>? _releaseNotes;

    /// <summary>Every changelog section built into the app, newest first.</summary>
    public static IReadOnlyList<ReleaseNote> AllReleaseNotes
    {
        get
        {
            if (_releaseNotes is null)
            {
                string text = string.Empty;
                using Stream? stream = typeof(MainViewModel).Assembly.GetManifestResourceStream("EQOverwatch.Changelog.md");
                if (stream is not null)
                {
                    using var reader = new StreamReader(stream);
                    text = reader.ReadToEnd();
                }

                _releaseNotes = ReleaseNotes.Parse(text);
            }

            return _releaseNotes;
        }
    }

    /// <summary>This copy's version (major.minor.build).</summary>
    public static Version CurrentVersion => ReleaseNotes.TryParseVersion(AppInfo.Version, out Version v) ? v : new Version(0, 0, 0);

    /// <summary>The version the What's New window was last shown for ("" before 1.18.0).</summary>
    public string WhatsNewSeenVersion => _whatsNewSeenVersion;

    /// <summary>
    /// What the What's New window shows now: the sections since the version you had, or nothing (the same version, switched off, or a
    /// first install). With nothing to show, this version is noted as seen.
    /// </summary>
    public IReadOnlyList<ReleaseNote> WhatsNewAfterUpdate(bool firstRun)
    {
        Version now = CurrentVersion;
        bool known = ReleaseNotes.TryParseVersion(_whatsNewSeenVersion, out Version seen);
        if (firstRun || (known && seen >= now) || !ShowWhatsNewAfterUpdates)
        {
            MarkWhatsNewSeen(false);
            return Array.Empty<ReleaseNote>();
        }

        IReadOnlyList<ReleaseNote> notes = ReleaseNotes.Between(AllReleaseNotes, known ? seen : null, now);
        if (notes.Count == 0)
        {
            MarkWhatsNewSeen(false);
        }

        return notes;
    }

    /// <summary>"Everything new since your last version, 1.17.1", or a general line when the version you had is not known.</summary>
    public string WhatsNewSince =>
        ReleaseNotes.TryParseVersion(_whatsNewSeenVersion, out Version seen) && seen < CurrentVersion
            ? $"Everything new since your last version, {seen}"
            : "The latest changes";

    /// <summary>The What's New button: this minor version's and the one before's sections.</summary>
    public IReadOnlyList<ReleaseNote> RecentReleaseNotes() => ReleaseNotes.Between(AllReleaseNotes, null, CurrentVersion);

    /// <summary>The window was closed (or there was nothing to show): this version is seen; "Do not show again" turns the window off.</summary>
    public void MarkWhatsNewSeen(bool doNotShowAgain)
    {
        string now = CurrentVersion.ToString(3);
        bool changed = _whatsNewSeenVersion != now;
        _whatsNewSeenVersion = now;
        if (doNotShowAgain)
        {
            ShowWhatsNewAfterUpdates = false;
        }

        if (changed)
        {
            RequestSave();
        }
    }
}
