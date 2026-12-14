using System.Numerics;

namespace SimCore;

public struct Xoroshiro128Plus
{
    public ulong State0 { get; private set; }
    public ulong State1 { get; private set; }

    public static Xoroshiro128Plus FromSeed(ulong seed)
    {
        var seeder = new SplitMix64(seed);
        return new Xoroshiro128Plus { State0 = seeder.NextUInt64(), State1 = seeder.NextUInt64() };
    }

    public ulong NextUInt64()
    {
        ulong first = State0;
        ulong second = State1;
        ulong output = unchecked(first + second);
        second ^= first;
        State0 = BitOperations.RotateLeft(first, 24) ^ second ^ (second << 16);
        State1 = BitOperations.RotateLeft(second, 37);
        return output;
    }
}
