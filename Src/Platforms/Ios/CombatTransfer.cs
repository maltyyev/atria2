#if ATRIA_FRAME_STATS
namespace Atria.Platforms.Ios;

/// <summary>One B round. Updated under the presenter's lock, reported after detaching.</summary>
internal sealed class CombatTransfer(bool onDemand)
{
    internal bool OnDemand => onDemand;
    private int publications, compactFrames, polls, copies, expanded, superseded;
    private int first, last, lastRead, gapFrom, gapTo, gapPoll, gapPublication;
    private long publishedAt, acquiredAt, longestGap, maxAge, ageSum;
    private bool compact, pending;

    internal void Published(int sequence, bool rgb565, long now)
    {
        if (pending) superseded++;
        pending = true;
        if (first == 0) first = sequence;
        last = sequence;
        publishedAt = now;
        publications++;
        compact = rgb565;
        if (compact) compactFrames++;
    }

    internal void Requested(int sequence, int previous, long now)
    {
        if (sequence != last) return; // A poll before the first B publication.
        polls++;
        if (previous == sequence) return;
        pending = false;
        copies++;
        if (compact) expanded++;
        long age = now - publishedAt;
        ageSum += age;
        maxAge = Math.Max(maxAge, age);
        if (lastRead != 0 && now - acquiredAt > longestGap)
        {
            longestGap = now - acquiredAt;
            gapFrom = lastRead;
            gapTo = sequence;
            gapPoll = polls;
            gapPublication = publications;
        }
        acquiredAt = now;
        lastRead = sequence;
    }

    internal void Report()
    {
        Console.WriteLine($"CombatTransfer onDemand={onDemand} first={first} last={last} publications={publications} rgb565={compactFrames} bgra={publications - compactFrames} polls={polls} copies={copies} expanded={expanded} superseded={superseded} pending={pending} ageSumMs={ageSum} maxAgeMs={maxAge}.");
        Console.WriteLine($"CombatTransferPeak intervalMs={longestGap} from={gapFrom} to={gapTo} poll={gapPoll} publication={gapPublication}.");
    }
}
#endif
