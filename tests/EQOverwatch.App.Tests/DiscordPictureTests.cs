using System.Threading;
using System.Windows.Media.Imaging;
using EQOverwatch.App.Services;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Services;
using EQOverwatch.Core.Theming;
using Xunit;

namespace EQOverwatch.App.Tests;

public sealed class DiscordPictureTests
{
    private static readonly DateTime Start = new(2026, 11, 20, 20, 0, 0);

    [Theory]
    [InlineData(72)] // a full raid: tall tables, so the columns widen
    [InlineData(2)]  // a small group: a short picture, so the graphs grow
    public void The_discord_picture_is_16_by_9(int players)
    {
        EncounterSnapshot fight = Fight(players);
        Exception? failure = null;
        int width = 0, height = 0;
        var thread = new Thread(() =>
        {
            try
            {
                BitmapSource image = EncounterImageRenderer.Render(fight, ThemePresets.ObsidianSlate, "EQ Overwatch");
                (width, height) = (image.PixelWidth, image.PixelHeight);
                if (Environment.GetEnvironmentVariable("EQO_PICTURE_OUT") is { Length: > 0 } dir)
                {
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(image));
                    using var file = System.IO.File.Create(System.IO.Path.Combine(dir, $"picture-{players}.png"));
                    png.Save(file);
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
        Assert.InRange(width * 9.0 / height, 15.98, 16.02);
    }

    [Fact]
    public void A_full_raid_can_be_listed_and_the_picture_is_as_sharp_as_the_size_limit_allows()
    {
        Exception? failure = null;
        double fullScale = 0, tinyScale = 0, shortHeight = 0, fullHeight = 0;
        int clamped = 0;
        var thread = new Thread(() =>
        {
            int before = EncounterImageRenderer.MaxRows;
            try
            {
                EncounterImageRenderer.MaxRows = 500;
                clamped = EncounterImageRenderer.MaxRows;
                EncounterImageRenderer.MaxRows = 25;
                shortHeight = EncounterImageRenderer.Layout(Fight(72), ThemePresets.ObsidianSlate, "EQ Overwatch").Height;
                EncounterImageRenderer.MaxRows = 72;
                var full = EncounterImageRenderer.Layout(Fight(72), ThemePresets.ObsidianSlate, "EQ Overwatch");
                fullHeight = full.Height;
                if (Environment.GetEnvironmentVariable("EQO_PICTURE_OUT") is { Length: > 0 } dir)
                {
                    System.IO.File.WriteAllBytes(System.IO.Path.Combine(dir, "picture-72-rows.png"), EncounterImageRenderer.BestFit(full).Png);
                }

                var small = EncounterImageRenderer.Layout(Fight(2), ThemePresets.ObsidianSlate, "EQ Overwatch");
                fullScale = EncounterImageRenderer.BestFit(small).Scale;
                tinyScale = EncounterImageRenderer.BestFit(small, maxBytes: 1).Scale;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                EncounterImageRenderer.MaxRows = before;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
        Assert.Equal(EncounterImageRenderer.MostRows, clamped);
        Assert.True(fullHeight > shortHeight + (40 * 28), $"{fullHeight} vs {shortHeight}");
        Assert.Equal(4.0, fullScale);
        Assert.Equal(2.0, tinyScale); // nothing fits: never below today's 2x
    }

    [Fact]
    public void The_class_rank_column_shows_only_when_someone_has_a_rank()
    {
        Exception? failure = null;
        double plain = 0, ranked = 0;
        var thread = new Thread(() =>
        {
            var before = EncounterImageRenderer.ClassRank;
            try
            {
                EncounterSnapshot fight = Fight(6);
                EncounterImageRenderer.ClassRank = null;
                plain = EncounterImageRenderer.Layout(fight, ThemePresets.ObsidianSlate, "EQ Overwatch").Height;
                EncounterImageRenderer.ClassRank = (_, name, _) => name.EndsWith("aa", StringComparison.Ordinal) ? "#1" : name.EndsWith("ba", StringComparison.Ordinal) ? "#4" : name.EndsWith("ca", StringComparison.Ordinal) ? "Top 25%" : string.Empty;
                var picture = EncounterImageRenderer.Layout(fight, ThemePresets.ObsidianSlate, "EQ Overwatch");
                ranked = picture.Height;
                if (Environment.GetEnvironmentVariable("EQO_PICTURE_OUT") is { Length: > 0 } dir)
                {
                    System.IO.File.WriteAllBytes(System.IO.Path.Combine(dir, "picture-ranks.png"), EncounterImageRenderer.BestFit(picture).Png);
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                EncounterImageRenderer.ClassRank = before;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
        Assert.True(plain > 0 && ranked > 0);
    }

    private static EncounterSnapshot Fight(int players)
    {
        var tracker = new LiveDpsTracker();
        tracker.BeginBatch();
        for (int t = 0; t <= 60; t += 4)
        {
            for (int p = 0; p < players; p++)
            {
                string name = "Raider" + (char)('a' + (p % 26)) + (char)('a' + (p / 26));
                tracker.OnCombatEvent(new CombatEvent(Start.AddSeconds(t), CombatEventKind.Damage, name, "Lord Inquisitor Seru", 100 + p, DamageKind.Melee, "hit"));
                tracker.OnCombatEvent(new CombatEvent(Start.AddSeconds(t), CombatEventKind.Damage, "Lord Inquisitor Seru", name, 50 + p, DamageKind.Melee, "hit"));
            }
        }

        tracker.OnCombatEvent(new CombatEvent(Start.AddSeconds(60), CombatEventKind.Death, "Raideraa", "Lord Inquisitor Seru", 0, DamageKind.None, null));
        tracker.EndBatch();
        return tracker.Snapshot.Completed[0];
    }
}
