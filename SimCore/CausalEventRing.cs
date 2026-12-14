using System;
using SimCore.Contracts;

namespace SimCore;

public sealed class CausalEventRing
{
    internal CausalEvent[] Entries { get; }
    internal int Head { get; set; }
    internal int Count { get; set; }
    public ulong DroppedEventCount { get; internal set; }

    public CausalEventRing(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        Entries = new CausalEvent[capacity];
    }

    public bool TryAppend(in CausalEvent entry)
    {
        if (Count == Entries.Length)
        {
            DroppedEventCount++;
            return false;
        }

        int tail = (int)(((long)Head + Count) % Entries.Length);
        Entries[tail] = entry;
        Count++;
        return true;
    }

    public int Drain(Span<CausalEvent> destination)
    {
        int drained = Math.Min(destination.Length, Count);
        for (int index = 0; index < drained; index++)
        {
            destination[index] = Entries[Head];
            Entries[Head] = default;
            Head = (Head + 1) % Entries.Length;
        }

        Count -= drained;
        return drained;
    }
}
