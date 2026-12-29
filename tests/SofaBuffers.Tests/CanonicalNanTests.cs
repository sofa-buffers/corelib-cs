/*
 * SofaBuffers C# - a NaN has one encoding (CORELIB_PLAN §4.6, §6.5).
 *
 * Every float keeps its exact bits, except NaN: the encoder writes each one as the
 * canonical pattern, the decoder accepts each one and delivers a NaN. The shared
 * vectors cannot carry a NaN (JSON has none), so §6.5 asks every port for this
 * suite: fp32 and fp64, scalar and array element, encode and decode. The wire is
 * compared as bytes, never as float values.
 *
 * SPDX-License-Identifier: MIT
 */

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using static SofaBuffers.Tests.Common.TestBytes;

namespace SofaBuffers.Tests;

public class CanonicalNanTests
{
    /// <summary>The bits handed to the encoder, and the bits expected on the wire.</summary>
    private static readonly (uint In, uint Wire)[] Fp32 =
    {
        (0x7FC00000, 0x7FC00000),   // canonical
        (0x7FC00001, 0x7FC00000),   // quiet, with payload
        (0x7F800001, 0x7FC00000),   // signaling
        (0x7FBFFFFF, 0x7FC00000),   // signaling, all payload bits
        (0xFFC00000, 0x7FC00000),   // negative quiet: float.NaN
        (0xFF800001, 0x7FC00000),   // negative signaling
        (0xFFFFFFFF, 0x7FC00000),
        (0x00000000, 0x00000000),   // +0
        (0x80000000, 0x80000000),   // -0
        (0x7F800000, 0x7F800000),   // +inf
        (0xFF800000, 0xFF800000),   // -inf
        (0x00000001, 0x00000001),   // smallest subnormal
        (0x7F7FFFFF, 0x7F7FFFFF),   // largest finite
        (0xFF7FFFFF, 0xFF7FFFFF),
    };

    private const ulong Canonical64 = 0x7FF8000000000000;

    private static readonly (ulong In, ulong Wire)[] Fp64 =
    {
        (Canonical64, Canonical64),
        (0x7FF8000000000001, Canonical64),
        (0x7FF0000000000001, Canonical64),   // signaling, low word only
        (0x7FF0000100000000, Canonical64),   // signaling, high word only
        (0xFFF8000000000000, Canonical64),   // double.NaN
        (0xFFF0000000000001, Canonical64),
        (0xFFFFFFFFFFFFFFFF, Canonical64),
        (0x0000000000000000, 0x0000000000000000),
        (0x8000000000000000, 0x8000000000000000),
        (0x7FF0000000000000, 0x7FF0000000000000),
        (0xFFF0000000000000, 0xFFF0000000000000),
        (0x0000000000000001, 0x0000000000000001),
        (0x7FEFFFFFFFFFFFFF, 0x7FEFFFFFFFFFFFFF),
        (0xFFEFFFFFFFFFFFFF, 0xFFEFFFFFFFFFFFFF),
    };

    private static float F32(uint bits) => BitConverter.UInt32BitsToSingle(bits);

    private static double F64(ulong bits) => BitConverter.UInt64BitsToDouble(bits);

    private static byte[] Le(uint bits)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, bits);
        return b;
    }

    private static byte[] Le(ulong bits)
    {
        var b = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(b, bits);
        return b;
    }

    /// <summary>Field 1 with exactly these payload bits, built without the encoder.</summary>
    private static byte[] Scalar(uint bits) => Bytes(0x0A, 0x20).Concat(Le(bits)).ToArray();

    private static byte[] Scalar(ulong bits) => Bytes(0x0A, 0x41).Concat(Le(bits)).ToArray();

    private static byte[] Array32(IEnumerable<uint> bits) =>
        Bytes(0x0D, bits.Count(), 0x20).Concat(bits.SelectMany(Le)).ToArray();

    private static byte[] Array64(IEnumerable<ulong> bits) =>
        Bytes(0x0D, bits.Count(), 0x41).Concat(bits.SelectMany(Le)).ToArray();

    /// <summary>Encode through a sink with a <paramref name="size"/>-byte buffer.</summary>
    private static byte[] EncodeStreamed(int size, Action<OStream> body)
    {
        var outp = new List<byte>();
        var os = new OStream(new byte[size], 0, (data, off, len) => outp.AddRange(data.AsSpan(off, len).ToArray()));
        body(os);
        os.Flush();
        return outp.ToArray();
    }

    public static IEnumerable<object[]> BufferSizes =>
        new[] { Sofab.MinOutputBuffer, 2, 3, 7, 13, 64, 1024 }.Select(n => new object[] { n });

    [Theory]
    [MemberData(nameof(BufferSizes))]
    public void ScalarsAreWrittenCanonically(int size)
    {
        foreach ((uint bits, uint wire) in Fp32)
        {
            Assert.Equal(Scalar(wire), EncodeStreamed(size, os => os.WriteFp32(1, F32(bits))));
            Assert.Equal(Scalar(wire), EncodeStreamed(
                size, os => os.WriteFixlen(1, Le(bits), 0, 4, FixlenType.Fp32)));
        }
        foreach ((ulong bits, ulong wire) in Fp64)
        {
            Assert.Equal(Scalar(wire), EncodeStreamed(size, os => os.WriteFp64(1, F64(bits))));
            Assert.Equal(Scalar(wire), EncodeStreamed(
                size, os => os.WriteFixlen(1, Le(bits), 0, 8, FixlenType.Fp64)));
        }
    }

    [Theory]
    [MemberData(nameof(BufferSizes))]
    public void ArrayElementsAreWrittenCanonically(int size)
    {
        float[] f32 = Fp32.Select(p => F32(p.In)).ToArray();
        double[] f64 = Fp64.Select(p => F64(p.In)).ToArray();
        Assert.Equal(Array32(Fp32.Select(p => p.Wire)), EncodeStreamed(size, os => os.WriteArrayFp32(1, f32)));
        Assert.Equal(Array64(Fp64.Select(p => p.Wire)), EncodeStreamed(size, os => os.WriteArrayFp64(1, f64)));
    }

    /// <summary>
    /// The raw writer reads a float payload at its offset, and refuses a range that
    /// leaves the array before a byte is written.
    /// </summary>
    [Fact]
    public void ARawFloatPayloadIsReadAtItsOffset()
    {
        byte[] raw32 = Bytes(0xAA, 0xBB, 0xCC).Concat(Le(0xFF800001)).ToArray();
        byte[] raw64 = Bytes(0xAA, 0xBB, 0xCC).Concat(Le(0xFFF0000000000001)).ToArray();
        Assert.Equal(Scalar(0x7FC00000), Encode(os => os.WriteFixlen(1, raw32, 3, 4, FixlenType.Fp32)));
        Assert.Equal(Scalar(Canonical64), Encode(os => os.WriteFixlen(1, raw64, 3, 8, FixlenType.Fp64)));

        var short32 = new OStream(new byte[64]);
        Assert.ThrowsAny<ArgumentException>(() => short32.WriteFixlen(1, raw32, 4, 4, FixlenType.Fp32));
        Assert.Equal(0, short32.BytesUsed);
        var short64 = new OStream(new byte[64]);
        Assert.ThrowsAny<ArgumentException>(() => short64.WriteFixlen(1, raw64, 4, 8, FixlenType.Fp64));
        Assert.Equal(0, short64.BytesUsed);
    }

    /// <summary>
    /// A run of elements is written in blocks of four vectors, then a vector at a time
    /// with an overlapping last one, or element by element when it is too short for a
    /// vector. The lengths reach two blocks of each width, so every NaN position passes
    /// through each of them, whole and across flushes.
    /// </summary>
    [Fact]
    public void ANanIsFoundAtEveryPositionOfEveryLength()
    {
        for (int n = 1; n <= 80; n++)
        {
            for (int at = 0; at < n; at++)
            {
                uint[] w32 = Enumerable.Range(0, n).Select(i => 0x80000001u + (uint)i).ToArray();
                ulong[] w64 = Enumerable.Range(0, n).Select(i => 0x8000000000000001 + (ulong)i).ToArray();
                float[] f32 = w32.Select(F32).ToArray();
                double[] f64 = w64.Select(F64).ToArray();
                f32[at] = F32(0xFF800001);
                w32[at] = 0x7FC00000;
                f64[at] = F64(0xFFF0000000000001);
                w64[at] = Canonical64;
                foreach (int size in new[] { 1024, 37 })
                {
                    Assert.Equal(Array32(w32), EncodeStreamed(size, os => os.WriteArrayFp32(1, f32)));
                    Assert.Equal(Array64(w64), EncodeStreamed(size, os => os.WriteArrayFp64(1, f64)));
                }
            }
        }
    }

    /// <summary>
    /// A run stops at the last whole element that fits: nothing outside the message
    /// is touched, wherever it starts, and a buffer one byte short is reported.
    /// </summary>
    [Fact]
    public void AnArrayStaysInsideItsBuffer()
    {
        for (int n = 0; n <= 20; n++)
        {
            float[] f32 = Enumerable.Repeat(float.NaN, n).ToArray();
            double[] f64 = Enumerable.Repeat(double.NaN, n).ToArray();
            byte[] want32 = Array32(Enumerable.Repeat(0x7FC00000u, n));
            byte[] want64 = Array64(Enumerable.Repeat(Canonical64, n));
            for (int offset = 0; offset < 9; offset++)
            {
                Fits(offset, want32, os => os.WriteArrayFp32(1, f32));
                Fits(offset, want64, os => os.WriteArrayFp64(1, f64));
            }
            OneByteShort(want32, os => os.WriteArrayFp32(1, f32));
            OneByteShort(want64, os => os.WriteArrayFp64(1, f64));
        }

        static void Fits(int offset, byte[] want, Action<OStream> body)
        {
            var buf = new byte[offset + want.Length + 40];
            Array.Fill(buf, (byte)0xEE);
            var os = new OStream(buf, offset);
            body(os);
            Assert.Equal(offset + want.Length, os.BytesUsed);
            Assert.Equal(want, buf[offset..os.BytesUsed]);
            Assert.All(buf[..offset], b => Assert.Equal(0xEE, b));
            Assert.All(buf[os.BytesUsed..], b => Assert.Equal(0xEE, b));
        }

        static void OneByteShort(byte[] want, Action<OStream> body)
        {
            var buf = new byte[want.Length - 1];
            var os = new OStream(buf);
            var e = Assert.Throws<SofabException>(() => body(os));
            Assert.Equal(SofabError.BufferFull, e.Error);
            Assert.Equal(want[..^1], buf);
        }
    }

    /// <summary>A sink may install another buffer, of another size, in mid-array.</summary>
    [Fact]
    public void AnArrayFollowsABufferSwappedInItsMiddle()
    {
        float[] f32 = Enumerable.Range(0, 120).Select(i => i % 3 == 0 ? float.NaN : i).ToArray();
        double[] f64 = f32.Select(v => (double)v).ToArray();
        byte[] want = Array32(f32.Select(v => float.IsNaN(v) ? 0x7FC00000 : BitConverter.SingleToUInt32Bits(v)))
            .Concat(Array64(f64.Select(v => double.IsNaN(v) ? Canonical64 : BitConverter.DoubleToUInt64Bits(v))))
            .ToArray();

        var outp = new List<byte>();
        int size = 1;
        OStream os = null!;
        os = new OStream(new byte[size], 0, (data, off, len) =>
        {
            outp.AddRange(data.AsSpan(off, len).ToArray());
            size = size % 61 + 1;
            os.BufferSet(new byte[size], 0);
        });
        os.WriteArrayFp32(1, f32);
        os.WriteArrayFp64(1, f64);
        os.Flush();
        Assert.Equal(want, outp);
    }

    private sealed class Capture : IVisitor
    {
        public readonly List<float> F32s = new();
        public readonly List<double> F64s = new();

        public void Fp32(int id, float value) => F32s.Add(value);

        public void Fp64(int id, double value) => F64s.Add(value);
    }

    private static Capture Decode(byte[] wire, int chunk)
    {
        var visitor = new Capture();
        var istream = new IStream();
        DecodeStatus status = DecodeStatus.Incomplete;
        for (int i = 0; i < wire.Length; i += chunk)
        {
            status = istream.Feed(wire, i, Math.Min(chunk, wire.Length - i), visitor);
        }
        Assert.Equal(DecodeStatus.Complete, status);
        return visitor;
    }

    private static void Check((uint In, uint Wire) p, float got)
    {
        if ((p.In & 0x7FFFFFFF) > 0x7F800000)
        {
            Assert.True(float.IsNaN(got));
        }
        else
        {
            Assert.Equal(p.In, BitConverter.SingleToUInt32Bits(got));
        }
        Assert.Equal(Scalar(p.Wire), Encode(os => os.WriteFp32(1, got)));
    }

    private static void Check((ulong In, ulong Wire) p, double got)
    {
        if ((p.In & long.MaxValue) > 0x7FF0000000000000)
        {
            Assert.True(double.IsNaN(got));
        }
        else
        {
            Assert.Equal(p.In, BitConverter.DoubleToUInt64Bits(got));
        }
        Assert.Equal(Scalar(p.Wire), Encode(os => os.WriteFp64(1, got)));
    }

    /// <summary>Whole and byte by byte: the split-value path is separate code.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(1024)]
    public void EveryPatternIsAcceptedOnDecode(int chunk)
    {
        foreach (var p in Fp32)
        {
            Check(p, Assert.Single(Decode(Scalar(p.In), chunk).F32s));
        }
        foreach (var p in Fp64)
        {
            Check(p, Assert.Single(Decode(Scalar(p.In), chunk).F64s));
        }

        List<float> f32 = Decode(Array32(Fp32.Select(p => p.In)), chunk).F32s;
        Assert.Equal(Fp32.Length, f32.Count);
        for (int i = 0; i < f32.Count; i++)
        {
            Check(Fp32[i], f32[i]);
        }
        List<double> f64 = Decode(Array64(Fp64.Select(p => p.In)), chunk).F64s;
        Assert.Equal(Fp64.Length, f64.Count);
        for (int i = 0; i < f64.Count; i++)
        {
            Check(Fp64[i], f64[i]);
        }
    }
}
