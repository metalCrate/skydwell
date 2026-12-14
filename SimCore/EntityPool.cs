using System;
using SimCore.Contracts;

namespace SimCore;

public sealed class EntityPool
{
    internal uint[] Generations { get; }
    internal bool[] Occupied { get; }

    public EntityPool(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        Generations = new uint[capacity];
        Occupied = new bool[capacity];
        Array.Fill(Generations, 1U);
    }

    public bool TryAllocate(out EntityHandle handle)
    {
        for (int index = 0; index < Generations.Length; index++)
        {
            if (!Occupied[index] && Generations[index] != 0)
            {
                Occupied[index] = true;
                handle = EntityHandle.Create((uint)index, Generations[index]);
                return true;
            }
        }

        handle = default;
        return false;
    }

    public bool IsAlive(EntityHandle handle) =>
        handle.Index < Generations.Length && Occupied[handle.Index] &&
        handle.Raw == EntityHandle.Create(handle.Index, Generations[handle.Index]).Raw;

    public bool TryRelease(EntityHandle handle)
    {
        if (!IsAlive(handle))
        {
            return false;
        }

        Occupied[handle.Index] = false;
        Generations[handle.Index] = unchecked(handle.Generation + 1);
        return true;
    }
}
