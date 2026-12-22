using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace AlgoTrace.Prototype.Runner;

// splitmix64 (https://prng.di.unimi.it/splitmix64.c): the order must not depend on the version of a library
public sealed class SplitMix64(ulong seed)
{
    ulong _state = seed;

    public ulong Next()
    {
        unchecked
        {
            var z = _state += 0x9e3779b97f4a7c15;
            z = (z ^ (z >> 30)) * 0xbf58476d1ce4e5b9;
            z = (z ^ (z >> 27)) * 0x94d049bb133111eb;
            return z ^ (z >> 31);
        }
    }
}

public static class OrderShuffler
{
    // fisher-yates from the end
    public static IReadOnlyList<T> Shuffle<T>(IReadOnlyList<T> items, ulong orderSeed)
    {
        var random = new SplitMix64(orderSeed);
        var output = items.ToArray();
        for (var i = output.Length - 1; i > 0; i--)
        {
            var j = (int)(random.Next() % (ulong)(i + 1));
            (output[i], output[j]) = (output[j], output[i]);
        }

        return output;
    }

    // without --order-seed: the first 8 bytes of sha-256 of series_id, big-endian
    public static ulong DefaultSeed(string seriesId) =>
        BinaryPrimitives.ReadUInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(seriesId)));
}
