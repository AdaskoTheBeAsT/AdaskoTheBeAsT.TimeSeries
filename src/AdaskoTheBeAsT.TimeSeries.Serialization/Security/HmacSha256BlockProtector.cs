using System;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Security.Cryptography;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// HMAC-SHA256 block protector with configurable tag length.
/// Precomputes RFC 2104 ipad/opad SHA-256 midstates for low-latency, allocation-free per-record tagging.
/// </summary>
public sealed class HmacSha256BlockProtector : IBlockProtector
{
    private const int BlockSize = 64;
    private const int DigestSize = 32;
    private const int ManagedFastPathMaxLength = 1024;

    private readonly byte[] _key;
    private readonly int _tagLength;

    // Precomputed SHA-256 state after compressing the 64-byte (K0 ^ ipad) block.
    private readonly uint _innerH0;
    private readonly uint _innerH1;
    private readonly uint _innerH2;
    private readonly uint _innerH3;
    private readonly uint _innerH4;
    private readonly uint _innerH5;
    private readonly uint _innerH6;
    private readonly uint _innerH7;

    // Precomputed SHA-256 state after compressing the 64-byte (K0 ^ opad) block.
    private readonly uint _outerH0;
    private readonly uint _outerH1;
    private readonly uint _outerH2;
    private readonly uint _outerH3;
    private readonly uint _outerH4;
    private readonly uint _outerH5;
    private readonly uint _outerH6;
    private readonly uint _outerH7;

    public HmacSha256BlockProtector(ReadOnlySpan<byte> key, int tagLength = 32)
    {
        if (key.IsEmpty)
        {
            throw new ArgumentException("HMAC key cannot be empty.", nameof(key));
        }

        if (tagLength <= 0 || tagLength > DigestSize)
        {
            throw new ArgumentOutOfRangeException(nameof(tagLength), "Tag length must be between 1 and 32 bytes for SHA-256.");
        }

        _key = key.ToArray();
        _tagLength = tagLength;

        Span<byte> keyBlock = stackalloc byte[BlockSize];
        Span<byte> padBlock = stackalloc byte[BlockSize];
        Span<uint> state = stackalloc uint[8];

        try
        {
            PrepareKeyBlock(key, keyBlock);

            ComputePadMidstate(keyBlock, 0x36, padBlock, state);
            _innerH0 = state[0];
            _innerH1 = state[1];
            _innerH2 = state[2];
            _innerH3 = state[3];
            _innerH4 = state[4];
            _innerH5 = state[5];
            _innerH6 = state[6];
            _innerH7 = state[7];

            ComputePadMidstate(keyBlock, 0x5C, padBlock, state);
            _outerH0 = state[0];
            _outerH1 = state[1];
            _outerH2 = state[2];
            _outerH3 = state[3];
            _outerH4 = state[4];
            _outerH5 = state[5];
            _outerH6 = state[6];
            _outerH7 = state[7];
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keyBlock);
            CryptographicOperations.ZeroMemory(padBlock);
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(state));
        }
    }

    public int TagLength => _tagLength;

    private static ReadOnlySpan<uint> InitialHash =>
    [
        0x6a09e667u, 0xbb67ae85u, 0x3c6ef372u, 0xa54ff53au,
        0x510e527fu, 0x9b05688cu, 0x1f83d9abu, 0x5be0cd19u,
    ];

    private static ReadOnlySpan<uint> RoundConstants =>
    [
        0x428a2f98u, 0x71374491u, 0xb5c0fbcfu, 0xe9b5dba5u,
        0x3956c25bu, 0x59f111f1u, 0x923f82a4u, 0xab1c5ed5u,
        0xd807aa98u, 0x12835b01u, 0x243185beu, 0x550c7dc3u,
        0x72be5d74u, 0x80deb1feu, 0x9bdc06a7u, 0xc19bf174u,
        0xe49b69c1u, 0xefbe4786u, 0x0fc19dc6u, 0x240ca1ccu,
        0x2de92c6fu, 0x4a7484aau, 0x5cb0a9dcu, 0x76f988dau,
        0x983e5152u, 0xa831c66du, 0xb00327c8u, 0xbf597fc7u,
        0xc6e00bf3u, 0xd5a79147u, 0x06ca6351u, 0x14292967u,
        0x27b70a85u, 0x2e1b2138u, 0x4d2c6dfcu, 0x53380d13u,
        0x650a7354u, 0x766a0abbu, 0x81c2c92eu, 0x92722c85u,
        0xa2bfe8a1u, 0xa81a664bu, 0xc24b8b70u, 0xc76c51a3u,
        0xd192e819u, 0xd6990624u, 0xf40e3585u, 0x106aa070u,
        0x19a4c116u, 0x1e376c08u, 0x2748774cu, 0x34b0bcb5u,
        0x391c0cb3u, 0x4ed8aa4au, 0x5b9cca4fu, 0x682e6ff3u,
        0x748f82eeu, 0x78a5636fu, 0x84c87814u, 0x8cc70208u,
        0x90befffau, 0xa4506cebu, 0xbef9a3f7u, 0xc67178f2u,
    ];

    [SkipLocalsInit]
    public IntegrityCheckResult Protect(ReadOnlySpan<byte> header, ReadOnlySpan<byte> payload, Span<byte> destination)
    {
        if (destination.Length < _tagLength)
        {
            throw new ArgumentException("Destination buffer is too small for the HMAC tag.", nameof(destination));
        }

        Span<byte> fullTag = stackalloc byte[DigestSize];
        ComputeTag(header, payload, fullTag);
        fullTag[.._tagLength].CopyTo(destination);
        return IntegrityCheckResult.Ok();
    }

    [SkipLocalsInit]
    public IntegrityCheckResult Verify(ReadOnlySpan<byte> header, ReadOnlySpan<byte> payload, ReadOnlySpan<byte> expectedTag)
    {
        if (expectedTag.Length < _tagLength)
        {
            return IntegrityCheckResult.Failed(IntegrityFailureReason.MissingTag);
        }

        Span<byte> fullTag = stackalloc byte[DigestSize];
        ComputeTag(header, payload, fullTag);

        var actual = fullTag[.._tagLength];
        var expected = expectedTag[.._tagLength];

        return CryptographicOperations.FixedTimeEquals(actual, expected)
            ? IntegrityCheckResult.Ok()
            : IntegrityCheckResult.Failed(IntegrityFailureReason.TagMismatch);
    }

    [SkipLocalsInit]
    internal void ComputeTagMidstate(ReadOnlySpan<byte> header, ReadOnlySpan<byte> payload, Span<byte> fullTag)
    {
        Span<uint> state = stackalloc uint[8];
        LoadInnerState(state);

        Span<byte> block = stackalloc byte[BlockSize];
        var buffered = 0;

        AppendSpan(state, block, ref buffered, header);
        if (!payload.IsEmpty)
        {
            AppendSpan(state, block, ref buffered, payload);
        }

        // Finalize inner hash: total bytes = 64 (ipad) + header.Length + payload.Length
        var innerTotalBits = ((ulong)BlockSize + (ulong)header.Length + (ulong)payload.Length) << 3;
        block[buffered++] = 0x80;
        if (buffered > 56)
        {
            block[buffered..].Clear();
            CompressBlock(state, block);
            buffered = 0;
        }

        block[buffered..56].Clear();
        BinaryPrimitives.WriteUInt64BigEndian(block[56..], innerTotalBits);
        CompressBlock(state, block);

        // Outer hash: 64-byte opad (already compressed) + 32-byte inner digest + padding -> always 1 block.
        WriteStateBigEndian(state, block);
        block[32] = 0x80;
        block[33..56].Clear();

        // (64 + 32) * 8 = 768 bits = 0x0300
        BinaryPrimitives.WriteUInt64BigEndian(block[56..], (BlockSize + DigestSize) * 8UL);

        LoadOuterState(state);
        CompressBlock(state, block);
        WriteStateBigEndian(state, fullTag);
    }

    private static void PrepareKeyBlock(ReadOnlySpan<byte> key, Span<byte> keyBlock)
    {
        keyBlock.Clear();
        if (key.Length > BlockSize)
        {
            SHA256.HashData(key, keyBlock[..DigestSize]);
        }
        else
        {
            key.CopyTo(keyBlock);
        }
    }

    private static void ComputePadMidstate(ReadOnlySpan<byte> keyBlock, byte padByte, Span<byte> padBlock, Span<uint> state)
    {
        for (var i = 0; i < BlockSize; i++)
        {
            padBlock[i] = (byte)(keyBlock[i] ^ padByte);
        }

        InitialHash.CopyTo(state);
        CompressBlock(state, padBlock);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteStateBigEndian(ReadOnlySpan<uint> state, Span<byte> destination)
    {
        BinaryPrimitives.WriteUInt32BigEndian(destination, state[0]);
        BinaryPrimitives.WriteUInt32BigEndian(destination[4..], state[1]);
        BinaryPrimitives.WriteUInt32BigEndian(destination[8..], state[2]);
        BinaryPrimitives.WriteUInt32BigEndian(destination[12..], state[3]);
        BinaryPrimitives.WriteUInt32BigEndian(destination[16..], state[4]);
        BinaryPrimitives.WriteUInt32BigEndian(destination[20..], state[5]);
        BinaryPrimitives.WriteUInt32BigEndian(destination[24..], state[6]);
        BinaryPrimitives.WriteUInt32BigEndian(destination[28..], state[7]);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AppendSpan(Span<uint> state, Span<byte> block, ref int buffered, ReadOnlySpan<byte> data)
    {
        var offset = 0;

        if (buffered > 0)
        {
            var needed = BlockSize - buffered;
            if (data.Length < needed)
            {
                data.CopyTo(block[buffered..]);
                buffered += data.Length;
                return;
            }

            data[..needed].CopyTo(block[buffered..]);
            CompressBlock(state, block);
            offset = needed;
            buffered = 0;
        }

        while (data.Length - offset >= BlockSize)
        {
            CompressBlock(state, data.Slice(offset, BlockSize));
            offset += BlockSize;
        }

        var remaining = data.Length - offset;
        if (remaining > 0)
        {
            data[offset..].CopyTo(block);
            buffered = remaining;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CompressBlock(Span<uint> state, ReadOnlySpan<byte> block)
    {
        if (Sha256.IsSupported && BitConverter.IsLittleEndian)
        {
            CompressBlockArm64(state, block);
            return;
        }

        CompressBlockScalar(state, block);
    }

    [SkipLocalsInit]
    private static void CompressBlockArm64(Span<uint> state, ReadOnlySpan<byte> block)
    {
        var abcd = Vector128.Create(state[0], state[1], state[2], state[3]);
        var efgh = Vector128.Create(state[4], state[5], state[6], state[7]);

        var origAbcd = abcd;
        var origEfgh = efgh;

        var msg0 = LoadBigEndianVector128(block);
        var msg1 = LoadBigEndianVector128(block[16..]);
        var msg2 = LoadBigEndianVector128(block[32..]);
        var msg3 = LoadBigEndianVector128(block[48..]);

        ref var kRef = ref MemoryMarshal.GetReference(RoundConstants);

        for (var round = 0; round < 64; round += 16)
        {
            var updateSchedule = round < 48;
            Arm64QuarterRound(ref abcd, ref efgh, ref msg0, msg1, msg2, msg3, ref kRef, round, updateSchedule);
            Arm64QuarterRound(ref abcd, ref efgh, ref msg1, msg2, msg3, msg0, ref kRef, round + 4, updateSchedule);
            Arm64QuarterRound(ref abcd, ref efgh, ref msg2, msg3, msg0, msg1, ref kRef, round + 8, updateSchedule);
            Arm64QuarterRound(ref abcd, ref efgh, ref msg3, msg0, msg1, msg2, ref kRef, round + 12, updateSchedule);
        }

        abcd += origAbcd;
        efgh += origEfgh;

        state[0] = abcd.GetElement(0);
        state[1] = abcd.GetElement(1);
        state[2] = abcd.GetElement(2);
        state[3] = abcd.GetElement(3);
        state[4] = efgh.GetElement(0);
        state[5] = efgh.GetElement(1);
        state[6] = efgh.GetElement(2);
        state[7] = efgh.GetElement(3);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
#pragma warning disable S107 // ARM64 SHA-256 SIMD quarter-round keeps Vector128 registers and constant-folded round parameters inline.
    private static void Arm64QuarterRound(
        ref Vector128<uint> abcd,
        ref Vector128<uint> efgh,
        ref Vector128<uint> currentMsg,
        Vector128<uint> nextMsg1,
        Vector128<uint> nextMsg2,
        Vector128<uint> nextMsg3,
        ref uint kRef,
        int round,
        bool updateSchedule)
    {
        var tmp = currentMsg + Vector128.LoadUnsafe(ref kRef, (nuint)round);
        var prevAbcd = abcd;
        abcd = Sha256.HashUpdate1(abcd, efgh, tmp);
        efgh = Sha256.HashUpdate2(efgh, prevAbcd, tmp);
        if (updateSchedule)
        {
            currentMsg = Sha256.ScheduleUpdate1(Sha256.ScheduleUpdate0(currentMsg, nextMsg1), nextMsg2, nextMsg3);
        }
    }
#pragma warning restore S107

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<uint> LoadBigEndianVector128(ReadOnlySpan<byte> bytes)
    {
        return Vector128.Create(
            BinaryPrimitives.ReadUInt32BigEndian(bytes),
            BinaryPrimitives.ReadUInt32BigEndian(bytes[4..]),
            BinaryPrimitives.ReadUInt32BigEndian(bytes[8..]),
            BinaryPrimitives.ReadUInt32BigEndian(bytes[12..]));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ExpandMessageSchedule(ReadOnlySpan<byte> block, Span<uint> w)
    {
        ref var wRef = ref MemoryMarshal.GetReference(w);
        ref var bRef = ref MemoryMarshal.GetReference(block);

        for (var i = 0; i < 16; i++)
        {
            var v = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref bRef, i * 4));
            Unsafe.Add(ref wRef, i) = BitConverter.IsLittleEndian
                ? BinaryPrimitives.ReverseEndianness(v)
                : v;
        }

        for (var i = 16; i < 64; i++)
        {
            var w15 = Unsafe.Add(ref wRef, i - 15);
            var s0 = BitOperations.RotateRight(w15, 7) ^ BitOperations.RotateRight(w15, 18) ^ (w15 >> 3);
            var w2 = Unsafe.Add(ref wRef, i - 2);
            var s1 = BitOperations.RotateRight(w2, 17) ^ BitOperations.RotateRight(w2, 19) ^ (w2 >> 10);
            Unsafe.Add(ref wRef, i) = Unsafe.Add(ref wRef, i - 16) + s0 + Unsafe.Add(ref wRef, i - 7) + s1;
        }
    }

    [SkipLocalsInit]
    private static void CompressBlockScalar(Span<uint> state, ReadOnlySpan<byte> block)
    {
        Span<uint> w = stackalloc uint[64];
        ExpandMessageSchedule(block, w);

        var a = state[0];
        var b = state[1];
        var c = state[2];
        var d = state[3];
        var e = state[4];
        var f = state[5];
        var g = state[6];
        var h = state[7];

        ref var wRef = ref MemoryMarshal.GetReference(w);
        ref var kRef = ref MemoryMarshal.GetReference(RoundConstants);

        for (var i = 0; i < 64; i++)
        {
            var s1 = BitOperations.RotateRight(e, 6) ^ BitOperations.RotateRight(e, 11) ^ BitOperations.RotateRight(e, 25);
            var ch = (e & f) ^ (~e & g);
            var temp1 = h + s1 + ch + Unsafe.Add(ref kRef, i) + Unsafe.Add(ref wRef, i);
            var s0 = BitOperations.RotateRight(a, 2) ^ BitOperations.RotateRight(a, 13) ^ BitOperations.RotateRight(a, 22);
            var maj = (a & b) ^ (a & c) ^ (b & c);
            var temp2 = s0 + maj;

            h = g;
            g = f;
            f = e;
            e = d + temp1;
            d = c;
            c = b;
            b = a;
            a = temp1 + temp2;
        }

        state[0] += a;
        state[1] += b;
        state[2] += c;
        state[3] += d;
        state[4] += e;
        state[5] += f;
        state[6] += g;
        state[7] += h;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void LoadInnerState(Span<uint> state)
    {
        state[0] = _innerH0;
        state[1] = _innerH1;
        state[2] = _innerH2;
        state[3] = _innerH3;
        state[4] = _innerH4;
        state[5] = _innerH5;
        state[6] = _innerH6;
        state[7] = _innerH7;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void LoadOuterState(Span<uint> state)
    {
        state[0] = _outerH0;
        state[1] = _outerH1;
        state[2] = _outerH2;
        state[3] = _outerH3;
        state[4] = _outerH4;
        state[5] = _outerH5;
        state[6] = _outerH6;
        state[7] = _outerH7;
    }

    private void ComputeTag(ReadOnlySpan<byte> header, ReadOnlySpan<byte> payload, Span<byte> fullTag)
    {
        var totalLength = (long)header.Length + payload.Length;
        if (Sha256.IsSupported || totalLength <= ManagedFastPathMaxLength)
        {
            ComputeTagMidstate(header, payload, fullTag);
            return;
        }

        ComputeTagIncremental(header, payload, fullTag);
    }

    private void ComputeTagIncremental(ReadOnlySpan<byte> header, ReadOnlySpan<byte> payload, Span<byte> fullTag)
    {
        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, _key);
        hmac.AppendData(header);
        if (!payload.IsEmpty)
        {
            hmac.AppendData(payload);
        }

        if (!hmac.TryGetHashAndReset(fullTag, out var written) || written != DigestSize)
        {
            hmac.GetHashAndReset().CopyTo(fullTag);
        }
    }
}
