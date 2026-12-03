using System.IO.Compression;
using System.Text;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Services;
using EQOverwatch.Core.Settings;
using EQOverwatch.Core.Sharing;
using EQOverwatch.Core.Sharing.Import;
using LiteDB;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class ForeignTriggerImportTests
{
    private static readonly DateTime Now = new(2026, 12, 3, 20, 0, 0, DateTimeKind.Utc);

    // The shape of a GINA .gtp package's ShareData.xml (names made up).
    private const string GinaShare = """
        <SharedData>
          <TriggerGroups>
            <TriggerGroup>
              <Name>Raids</Name>
              <EnableByDefault>True</EnableByDefault>
              <TriggerGroups>
                <TriggerGroup>
                  <Name>Velious</Name>
                  <EnableByDefault>False</EnableByDefault>
                  <Triggers>
                    <Trigger>
                      <Name>Rampage</Name>
                      <TriggerText>{S} goes on a RAMPAGE!</TriggerText>
                      <EnableRegex>False</EnableRegex>
                      <UseText>True</UseText>
                      <DisplayText>Rampage on {S}</DisplayText>
                      <UseTextToVoice>False</UseTextToVoice>
                      <TextToVoiceText />
                      <PlayMediaFile>False</PlayMediaFile>
                      <TimerType>Timer</TimerType>
                      <TimerName>Rampage {S}</TimerName>
                      <TimerDuration>30</TimerDuration>
                      <TimerMillisecondDuration>0</TimerMillisecondDuration>
                      <UseTimerEnding>True</UseTimerEnding>
                      <TimerEndingTime>5</TimerEndingTime>
                      <TimerStartBehavior>IgnoreIfRunning</TimerStartBehavior>
                      <TimerEndingTrigger><UseText>True</UseText><DisplayText>soon</DisplayText><UseTextToVoice>False</UseTextToVoice></TimerEndingTrigger>
                      <TimerEarlyEnders><EarlyEnder><EarlyEndText>has been slain</EarlyEndText><EnableRegex>False</EnableRegex></EarlyEnder></TimerEarlyEnders>
                    </Trigger>
                  </Triggers>
                </TriggerGroup>
              </TriggerGroups>
              <Triggers>
                <Trigger>
                  <Name>Invis fading</Name>
                  <TriggerText>You feel yourself starting to appear</TriggerText>
                  <EnableRegex>False</EnableRegex>
                  <UseText>False</UseText>
                  <UseTextToVoice>True</UseTextToVoice>
                  <TextToVoiceText>Invis dropping on {C}</TextToVoiceText>
                  <TimerType>NoTimer</TimerType>
                </Trigger>
                <Trigger>
                  <Name>Tell</Name>
                  <TriggerText>^{C} tells you, '(?&lt;text&gt;.+)'$</TriggerText>
                  <EnableRegex>True</EnableRegex>
                  <UseText>True</UseText>
                  <DisplayText>{L}</DisplayText>
                  <TimerType>NoTimer</TimerType>
                </Trigger>
                <Trigger>
                  <Name>Broken</Name>
                  <TriggerText>(unclosed</TriggerText>
                  <EnableRegex>True</EnableRegex>
                  <TimerType>NoTimer</TimerType>
                </Trigger>
              </Triggers>
            </TriggerGroup>
          </TriggerGroups>
        </SharedData>
        """;

    private static byte[] Zip(string name, string text)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            using Stream entry = zip.CreateEntry(name).Open();
            entry.Write(Encoding.UTF8.GetBytes(text));
        }

        return memory.ToArray();
    }

    [Fact]
    public void A_gina_package_keeps_its_groups_and_turns_tokens_into_groups()
    {
        ForeignTriggerSet set = GinaTriggerReader.ReadPackage(Zip("ShareData.xml", GinaShare), "raids.gtp");

        Assert.Equal(ForeignApp.Gina, set.App);
        Assert.Equal(3, set.Triggers.Count);
        Assert.Equal(1, set.Skipped); // the broken regex

        ForeignTrigger rampage = set.Triggers.Single(t => t.Rule.Name == "Rampage");
        Assert.Equal("GINA / Raids / Velious", rampage.Rule.Folder);
        Assert.False(rampage.Rule.IsEnabled); // Velious is off by default
        Assert.True(rampage.Rule.UseRegex);
        Assert.Equal(@"(?i)(?<S>.+?)\ goes\ on\ a\ RAMPAGE!", rampage.Rule.Pattern);
        Assert.Equal("Rampage on ${S}", rampage.Rule.AlertTextTemplate);
        Assert.Equal(30, rampage.Rule.TimerDurationSeconds);
        Assert.Equal("Rampage ${S}", rampage.Rule.TimerLabelTemplate);
        Assert.True(rampage.Rule.WarningEnabled);
        Assert.Equal(5, rampage.Rule.WarningSeconds);
        Assert.Equal("soon", rampage.Rule.WarningText);
        Assert.False(rampage.Rule.EndedEnabled);
        Assert.True(rampage.Rule.EndEarlyEnabled);
        Assert.True(rampage.Rule.EndEarlyRegex); // GINA ignores case
        Assert.Equal(@"(?i)has\ been\ slain", rampage.Rule.EndEarlyPhrases);
        Assert.Equal(TimerRestartMode.Ignore, rampage.Rule.RestartMode);
        Assert.Empty(rampage.Notes);

        ForeignTrigger invis = set.Triggers.Single(t => t.Rule.Name == "Invis fading");
        Assert.Equal("GINA / Raids", invis.Rule.Folder);
        Assert.True(invis.Rule.IsEnabled);
        Assert.Equal("Invis dropping on ${Character}", invis.Rule.AudioText);
        Assert.Equal(string.Empty, invis.Rule.AlertTextTemplate);
    }

    [Fact]
    public void Imported_tokens_fire_with_the_captured_text_and_only_for_the_named_character()
    {
        ForeignTriggerSet set = GinaTriggerReader.ReadPackage(Zip("ShareData.xml", GinaShare), "raids.gtp");
        var engine = new TriggerEngineService();
        var fired = new List<TriggerFiredEvent>();
        engine.TriggerFired += fired.Add;
        engine.SetTriggers(set.Triggers.Select(t => t.Rule).SelectMany(r => { r.IsEnabled = true; return r.ToDefinitions(); }));

        engine.OnLine("Testchar", "a frost giant goes on a RAMPAGE!", Now);
        Assert.Contains(fired, e => e.DisplayText == "Rampage on a frost giant");

        fired.Clear();
        engine.OnLine("Othertoon", "Testchar tells you, 'hi'", Now.AddSeconds(1)); // {C} is Testchar, not this log's character
        Assert.Empty(fired);
        engine.OnLine("Testchar", "Testchar tells you, 'hi'", Now.AddSeconds(2));
        Assert.Equal("Testchar tells you, 'hi'", Assert.Single(fired).DisplayText); // {L} is the whole line
    }

    [Fact]
    public void A_gina_config_turns_on_the_groups_some_character_has_on()
    {
        const string config = """
            <Configuration>
              <TriggerGroups>
                <TriggerGroup><Name>On</Name><GroupId>1</GroupId><EnableByDefault>False</EnableByDefault>
                  <Triggers><Trigger><Name>A</Name><TriggerText>alpha</TriggerText><EnableRegex>False</EnableRegex></Trigger></Triggers></TriggerGroup>
                <TriggerGroup><Name>Off</Name><GroupId>2</GroupId><EnableByDefault>True</EnableByDefault>
                  <Triggers><Trigger><Name>B</Name><TriggerText>beta</TriggerText><EnableRegex>False</EnableRegex></Trigger></Triggers></TriggerGroup>
              </TriggerGroups>
              <Characters><Character><Name>Testchar</Name><TriggerGroups><TriggerGroup GroupId="1" /></TriggerGroups></Character></Characters>
            </Configuration>
            """;
        ForeignTriggerSet set = GinaTriggerReader.ReadXml(new MemoryStream(Encoding.UTF8.GetBytes(config)), "GINAConfig.xml");

        Assert.True(set.Triggers.Single(t => t.Rule.Name == "A").Rule.IsEnabled);
        Assert.False(set.Triggers.Single(t => t.Rule.Name == "B").Rule.IsEnabled);
    }

    // The shape of EQ NAG's trigger-database.json (names made up).
    private const string NagDatabase = """
        {
          "folders": [
            { "folderId": "f1", "name": "Raids", "active": true, "children": [
              { "folderId": "f2", "name": "Dragons", "active": true, "children": [] } ] },
            { "folderId": "f3", "name": "Old", "active": false, "children": [] }
          ],
          "triggers": [
            {
              "triggerId": "t1", "folderId": "f2", "name": "Frost Breath", "enabled": true, "conditions": [],
              "capturePhrases": [
                { "phraseId": "p1", "useRegEx": true, "phrase": "^(?<target>.*) begins casting Frost Breath\\.$" },
                { "phraseId": "p2", "useRegEx": true, "phrase": "^(?<target>.+?) body freezes as the frost hits them\\.$" }
              ],
              "actions": [
                { "actionType": 0, "phrases": ["p1"], "displayText": "Breath from {target}" },
                { "actionType": 4, "phrases": ["p2"], "displayText": "Breath recast", "duration": 12, "restartBehavior": 0, "repeatTimer": true, "repeatCount": 3,
                  "endEarlyPhrases": [ { "phrase": "x" } ], "ifEndingSoon": true, "endingDuration": 4, "endingSoonSpeak": true,
                  "endingSoonSpeakPhrase": "Breath soon", "endedDisplayText": true, "endedText": "Breath now" }
              ]
            },
            {
              "triggerId": "t2", "folderId": "f3", "name": "Old one", "enabled": true, "conditions": [{ "x": 1 }],
              "capturePhrases": [ { "phraseId": "p3", "useRegEx": false, "phrase": "You feel old." } ],
              "actions": [ { "actionType": 2, "phrases": [], "displayText": "old" } ]
            }
          ]
        }
        """;

    [Fact]
    public void A_nag_trigger_splits_by_the_phrases_each_action_answers()
    {
        using var doc = System.Text.Json.JsonDocument.Parse(NagDatabase);
        ForeignTriggerSet set = NagTriggerReader.Read(doc.RootElement, "trigger-database.json", new Dictionary<string, string>());

        Assert.Equal(3, set.Triggers.Count);
        ForeignTrigger text = set.Triggers.Single(t => t.Rule.AlertTextTemplate.Length > 0);
        Assert.Equal("NAG / Raids / Dragons", text.Rule.Folder);
        Assert.Equal("Breath from ${target}", text.Rule.AlertTextTemplate);
        Assert.Equal(0, text.Rule.TimerDurationSeconds);
        Assert.Contains("begins casting", text.Rule.Pattern, StringComparison.Ordinal);
        Assert.DoesNotContain("freezes", text.Rule.Pattern, StringComparison.Ordinal);

        ForeignTrigger timer = set.Triggers.Single(t => t.Rule.TimerDurationSeconds > 0);
        Assert.Equal("Frost Breath (2)", timer.Rule.Name);
        Assert.Equal(12, timer.Rule.TimerDurationSeconds);
        Assert.Equal("Breath recast", timer.Rule.TimerLabelTemplate);
        Assert.Equal(4, timer.Rule.WarningSeconds);
        Assert.Equal("Breath soon", timer.Rule.WarningSpeak);
        Assert.Equal("Breath now", timer.Rule.EndedText);
        Assert.Equal("x", timer.Rule.EndEarlyPhrases);
        Assert.Equal(TimerRestartMode.StartAnother, timer.Rule.RestartMode);
        Assert.True(timer.Rule.RepeatEnabled);
        Assert.Equal(3, timer.Rule.RepeatCount);

        ForeignTrigger old = set.Triggers.Single(t => t.Rule.Name == "Old one");
        Assert.False(old.Rule.IsEnabled); // its folder is off
        Assert.False(old.Rule.UseRegex);
        Assert.Equal("You feel old.", old.Rule.Pattern);
        Assert.Equal("old", old.Rule.AudioText);
        Assert.Contains(old.Notes, n => n.Contains("conditions", StringComparison.Ordinal));
    }

    [Fact]
    public void A_nag_quick_share_reads_its_newest_version()
    {
        const string json = """
            [
              { "timeStamp": "2023-01-01T00:00:00Z", "model": { "folders": [], "triggers": [
                { "name": "Old", "capturePhrases": [ { "phraseId": "a", "useRegEx": true, "phrase": "old" } ], "actions": [] } ] } },
              { "timeStamp": "2024-01-01T00:00:00Z", "model": { "folders": [ { "folderId": "c", "name": "Class", "children": [] } ], "triggers": [
                { "name": "Stun", "folderId": "c", "capturePhrases": [ { "phraseId": "a", "useRegEx": true, "phrase": "{S} begins casting Color" } ],
                  "actions": [ { "actionType": 4, "duration": 15, "displayText": "Stun: {S}" } ] } ] } }
            ]
            """;
        ForeignTriggerSet set = NagTriggerReader.ReadQuickShare(json, "{NAG:quick-share/abcdef}");

        ForeignTrigger stun = Assert.Single(set.Triggers);
        Assert.Equal("NAG / Class", stun.Rule.Folder);
        Assert.Equal("(?<S>.+?) begins casting Color", stun.Rule.Pattern);
        Assert.Equal("Stun: ${S}", stun.Rule.TimerLabelTemplate);
        Assert.Equal(15, stun.Rule.TimerDurationSeconds);
    }

    // The shape of an EQLogParser .tgf.gz export or quick share (names made up).
    private const string EqlpExport = """
        [ { "Name": "Triggers", "Nodes": [
            { "Name": "Raids", "Nodes": [
              { "Name": "Gaze", "TriggerData": { "Pattern": "{s} gazes at {c}", "UseRegex": false, "TextToDisplay": "Gaze from {s}",
                "TextToSpeak": "", "TimerType": 4, "DurationSeconds": 20.0, "AltTimerName": "Gaze", "EndEarlyPattern": "dies",
                "WarningSeconds": 7, "WarningTextToDisplay": "Gaze soon", "TriggerAgainOption": 1, "TimesToLoop": 3 } } ] } ] } ]
        """;

    [Fact]
    public void An_eqlogparser_export_reads_gzipped_or_plain()
    {
        using var memory = new MemoryStream();
        using (var gzip = new GZipStream(memory, CompressionMode.Compress, leaveOpen: true))
        {
            gzip.Write(Encoding.UTF8.GetBytes(EqlpExport));
        }

        foreach (byte[] bytes in new[] { memory.ToArray(), Encoding.UTF8.GetBytes(EqlpExport) })
        {
            ForeignTriggerSet set = EqlpTriggerReader.ReadExport(bytes, "raids.tgf.gz");
            ForeignTrigger gaze = Assert.Single(set.Triggers);
            Assert.Equal("EQLogParser / Raids", gaze.Rule.Folder);
            Assert.Equal(@"(?i)(?<S>.+?)\ gazes\ at\ (?<EqoMe>\w+)", gaze.Rule.Pattern);
            Assert.Equal("Gaze from ${S}", gaze.Rule.AlertTextTemplate);
            Assert.Equal(20, gaze.Rule.TimerDurationSeconds);
            Assert.Equal("Gaze", gaze.Rule.TimerLabelTemplate);
            Assert.True(gaze.Rule.IsEnabled);
            Assert.Equal(@"(?i)dies", gaze.Rule.EndEarlyPhrases);
            Assert.Equal(7, gaze.Rule.WarningSeconds);
            Assert.Equal("Gaze soon", gaze.Rule.WarningText);
            Assert.Equal(TimerRestartMode.Restart, gaze.Rule.RestartMode);
            Assert.Equal(2, gaze.Rule.RepeatCount); // three runs in all
        }
    }

    [Fact]
    public void The_eqlogparser_database_keeps_folders_and_on_states_and_skips_overlays()
    {
        string folder = Path.Combine(Path.GetTempPath(), "eqo-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "triggers.db");
        try
        {
            using (var db = new LiteDatabase($"Filename={path};Connection=direct"))
            {
                ILiteCollection<BsonDocument> tree = db.GetCollection("Tree");
                tree.Insert(new BsonDocument { ["_id"] = "root", ["Name"] = "Triggers", ["Index"] = 0 });
                tree.Insert(new BsonDocument { ["_id"] = "ov", ["Name"] = "Overlays", ["Index"] = 1 });
                tree.Insert(new BsonDocument { ["_id"] = "g", ["Name"] = "Class", ["Parent"] = "root", ["Index"] = 0 });
                tree.Insert(new BsonDocument
                {
                    ["_id"] = "t1", ["Name"] = "On one", ["Parent"] = "g", ["Index"] = 0,
                    ["TriggerData"] = new BsonDocument { ["Pattern"] = "alpha", ["UseRegex"] = false, ["TextToDisplay"] = "A" },
                });
                tree.Insert(new BsonDocument
                {
                    ["_id"] = "t2", ["Name"] = "Off one", ["Parent"] = "g", ["Index"] = 1,
                    ["TriggerData"] = new BsonDocument { ["Pattern"] = "beta", ["UseRegex"] = false, ["TimerType"] = 1, ["DurationSeconds"] = 6.0 },
                });
                tree.Insert(new BsonDocument { ["_id"] = "o1", ["Name"] = "Timers", ["Parent"] = "ov", ["OverlayData"] = new BsonDocument() });
                db.GetCollection("States").Insert(new BsonDocument { ["_id"] = "Default", ["Enabled"] = new BsonDocument { ["t1"] = true, ["t2"] = false } });
            }

            ForeignTriggerSet set = EqlpTriggerReader.ReadDatabase(path);

            Assert.Equal(2, set.Triggers.Count);
            ForeignTrigger on = set.Triggers.Single(t => t.Rule.Name == "On one");
            Assert.True(on.Rule.IsEnabled);
            Assert.Equal("EQLogParser / Class", on.Rule.Folder);
            ForeignTrigger off = set.Triggers.Single(t => t.Rule.Name == "Off one");
            Assert.False(off.Rule.IsEnabled);
            Assert.Equal(6, off.Rule.TimerDurationSeconds);
            Assert.True(File.Exists(path)); // the original is left alone
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Share_keys_in_chat_are_offered_as_packs()
    {
        var scanner = new SharedTriggerScanner();
        var offers = new List<SharedTriggerOffer>();
        scanner.Offered += offers.Add;

        scanner.OnLine("Testchar", "Otherguy tells the raid, 'triggers {NAG:quick-share/AbCdEf123456} and {EQLPT:k9x8}'", Now);
        scanner.OnLine("Testchar", "Otherguy tells the raid, '{NAG:package/AbCdEf123456} {GINA:STOP}'", Now);

        Assert.Equal(2, offers.Count);
        Assert.All(offers, o => Assert.Equal(SharedItemKind.ForeignPack, o.Item.Kind));
        Assert.Equal("Otherguy", offers[0].Sender);
        Assert.Equal(new ForeignShareKey(ForeignApp.Nag, "AbCdEf123456", "{NAG:quick-share/AbCdEf123456}"), offers[0].Item.ForeignKey);
        Assert.Equal("http://api.eqnag.com/quick-shares/AbCdEf123456", ForeignShareKeys.Address(offers[0].Item.ForeignKey!).ToString());
        Assert.Equal(ForeignApp.EqLogParser, offers[1].Item.ForeignKey!.App);
        Assert.Equal("NAG triggers", offers[0].Item.Description);
    }

    [Fact]
    public void Number_checks_are_dropped_with_a_note()
    {
        var notes = new List<string>();
        (string pattern, bool regex) = ForeignTriggerConverter.Pattern("You gain {N>10} experience", regex: false, notes);

        Assert.True(regex);
        Assert.Equal(@"You\ gain\ (?<N>\d+)\ experience", pattern);
        Assert.Single(notes);
    }
}
