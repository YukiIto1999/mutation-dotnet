using System.Runtime.InteropServices;

namespace Mutation.Worker;

/// <summary>状態の指紋に使う 64 bit の混ぜ合わせ</summary>
internal static class StateHash
{
    /// <summary>FNV-1a の初期値</summary>
    internal const ulong Offset = 0xcbf29ce484222325UL;

    /// <summary>FNV-1a の乗数</summary>
    private const ulong Prime = 0x100000001b3UL;

    /// <summary>一つの値の混ぜ合わせ</summary>
    /// <param name="hash">これまでの hash</param>
    /// <param name="value">混ぜる値</param>
    /// <returns>混ぜた後の hash</returns>
    internal static ulong Mix(ulong hash, ulong value)
    {
        hash ^= value;
        hash *= Prime;
        return hash ^ (hash >> 29);
    }

    /// <summary>文字列の長さと中身の混ぜ合わせ</summary>
    /// <param name="hash">これまでの hash</param>
    /// <param name="text">混ぜる文字列</param>
    /// <returns>混ぜた後の hash</returns>
    internal static ulong MixString(ulong hash, string text) =>
        MixBytes(Mix(hash, (ulong)text.Length), MemoryMarshal.AsBytes(text.AsSpan()));

    /// <summary>バイト列の混ぜ合わせ</summary>
    /// <param name="hash">これまでの hash</param>
    /// <param name="bytes">混ぜるバイト列</param>
    /// <returns>混ぜた後の hash</returns>
    internal static ulong MixBytes(ulong hash, ReadOnlySpan<byte> bytes)
    {
        while (bytes.Length >= sizeof(ulong))
        {
            hash = Mix(hash, MemoryMarshal.Read<ulong>(bytes));
            bytes = bytes[sizeof(ulong)..];
        }

        foreach (var value in bytes)
        {
            hash = Mix(hash, value);
        }

        return hash;
    }
}
