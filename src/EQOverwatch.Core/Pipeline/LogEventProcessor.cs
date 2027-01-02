using System.Threading.Channels;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Parsing;

namespace EQOverwatch.Core.Pipeline;

/// <summary>
/// The consumer half of the producer/consumer pipeline. Drains <see cref="LogEvent"/>s off the channel, so regex
/// parsing and state updates never run on a file-reading thread. Routing is decided by <see cref="LogEvent.Routes"/>:
/// a null sink (e.g. no trigger sink for a historical import) means that route is skipped outright.
/// </summary>
public static class LogEventProcessor
{
    /// <summary>
    /// Runs until the channel is completed (or <paramref name="cancellationToken"/> fires).
    /// Exceptions thrown by sinks are reported via <paramref name="onError"/> and do not stop the pipeline.
    /// </summary>
    public static async Task RunAsync(
        ChannelReader<LogEvent> reader,
        ITriggerLineSink? triggerSink,
        IDpsEventSink? dpsSink,
        Action<Exception>? onError,
        CancellationToken cancellationToken,
        ILogActivityObserver? activity = null)
    {
        while (await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
        {
            while (reader.TryRead(out LogEvent evt))
            {
                Dispatch(in evt, triggerSink, dpsSink, onError, activity);
            }
        }
    }

    private static void Dispatch(
        in LogEvent evt, ITriggerLineSink? triggerSink, IDpsEventSink? dpsSink, Action<Exception>? onError, ILogActivityObserver? activity)
    {
        activity?.OnLogLine(evt.CharacterName, evt.ServerName, evt.Message, evt.ReceivedUtc);

        if (triggerSink is not null && (evt.Routes & LogRoute.Triggers) != 0)
        {
            try
            {
                // No timestamp parse here: triggers evaluate the message span directly for minimum latency.
                triggerSink.OnLine(evt.CharacterName, evt.ServerName, evt.Message, evt.ReceivedUtc);
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex);
            }
        }

        if (dpsSink is not null && (evt.Routes & LogRoute.Dps) != 0)
        {
            try
            {
                dpsSink.OnLogServer(evt.ServerName);
                if (evt.CharacterName.Length > 0)
                {
                    dpsSink.OnLogOwner(evt.CharacterName); // every log feeds the parse: each line belongs to its own log's character
                }

                DateTime timestamp = evt.LogTimestamp;
                if (timestamp == default && !LogLineFormat.TryParseTimestamp(evt.Line, out timestamp))
                {
                    return;
                }

                if (CombatLineParser.TryParse(evt.Line, timestamp, evt.CharacterName, out CombatEvent combatEvent))
                {
                    if (!CombatLineParser.IsBystanderTick(in combatEvent, evt.CharacterName))
                    {
                        activity?.OnCombatLine(evt.CharacterName, evt.ReceivedUtc);
                        if (activity is not null && IsOwnFight(in combatEvent, evt.CharacterName))
                        {
                            activity.OnOwnFight(evt.CharacterName, evt.ServerName, evt.ReceivedUtc);
                        }
                    }

                    dpsSink.OnCombatEvent(in combatEvent);
                }
                else
                {
                    dpsSink.OnLogClock(timestamp);
                    if (evt.Line.Length > LogLineFormat.MessageOffset)
                    {
                        // "You ..." lines (your own casts and heals) belong to the log's character.
                        if (evt.CharacterName.Length > 0
                            && (evt.Line.AsSpan(LogLineFormat.MessageOffset).StartsWith("You begin casting ", StringComparison.Ordinal)
                                || evt.Line.AsSpan(LogLineFormat.MessageOffset).StartsWith("You healed ", StringComparison.Ordinal)
                                || IsTauntLine(evt.Line.AsSpan(LogLineFormat.MessageOffset))))
                        {
                            dpsSink.OnLogOwner(evt.CharacterName);
                        }

                        dpsSink.OnNonCombatMessage(evt.Line.AsSpan(LogLineFormat.MessageOffset));
                    }
                }
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex);
            }
        }
    }

    /// <summary>The log's own character (or its "Name`s warder") hit, missed, or was hit or missed by something else.</summary>
    private static bool IsOwnFight(in CombatEvent combat, string character)
    {
        if (character.Length == 0 || combat.Kind is not (CombatEventKind.Damage or CombatEventKind.Miss)
            || string.IsNullOrEmpty(combat.Source) || string.IsNullOrEmpty(combat.Target)
            || combat.Source.Equals(combat.Target, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return IsSelf(combat.Source, character) || IsSelf(combat.Target, character);

        static bool IsSelf(string name, string character) =>
            name.StartsWith(character, StringComparison.OrdinalIgnoreCase)
            && (name.Length == character.Length || name.AsSpan(character.Length).StartsWith("`s ", StringComparison.Ordinal));
    }

    /// <summary>A taunt result (any taunter): it is counted per log, so the log's character must be known even when no hit came first.</summary>
    private static bool IsTauntLine(ReadOnlySpan<char> message) =>
        message.EndsWith("'s attention!", StringComparison.Ordinal) || message.EndsWith("'s attention.", StringComparison.Ordinal)
        || message.IndexOf(" failed to taunt ", StringComparison.Ordinal) > 0;
}
