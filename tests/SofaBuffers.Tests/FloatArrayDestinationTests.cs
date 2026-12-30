/*
 * SofaBuffers C# - float arrays written straight into the visitor's own array.
 *
 * SPDX-License-Identifier: MIT
 */

using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using static SofaBuffers.Tests.Common.TestBytes;

namespace SofaBuffers.Tests;

public class FloatArrayDestinationTests
{
    /// <summary>
    /// Records every call. With <see cref="Take"/> it hands over a destination that is
    /// <see cref="Extra"/> elements longer than the array.
    /// </summary>
    private sealed class Sink : IVisitor
    {
        public bool Take = true;
        public int Extra;
        public float[]? Singles;
        public double[]? Doubles;
        public readonly List<string> Calls = new();
        public readonly List<float> Fp32s = new();
        public readonly List<double> Fp64s = new();

        public void ArrayBegin(int id, ArrayKind kind, int count) => Calls.Add($"begin {id} {kind} {count}");

        public float[]? Fp32Array(int id, int count)
        {
            Calls.Add($"fp32 {id} {count}");
            return Singles = Take ? Filled(count + Extra, -7f) : null;
        }

        public double[]? Fp64Array(int id, int count)
        {
            Calls.Add($"fp64 {id} {count}");
            return Doubles = Take ? Filled(count + Extra, -7d) : null;
        }

        public void Fp32(int id, float value) => Fp32s.Add(value);

        public void Fp64(int id, double value) => Fp64s.Add(value);

        public void Unsigned(int id, ulong value) => Calls.Add($"unsigned {id} {value}");

        private static T[] Filled<T>(int n, T value)
        {
            var a = new T[n];
            Array.Fill(a, value);
            return a;
        }
    }

    private static readonly float[] Singles =
    {
        0f, -0f, 1.5f, float.PositiveInfinity, float.NegativeInfinity, float.Epsilon,
        float.MaxValue, float.MinValue, BitConverter.Int32BitsToSingle(0x7FC00000),
    };

    private static readonly double[] Doubles =
    {
        0d, -0d, 1.5d, double.PositiveInfinity, double.NegativeInfinity, double.Epsilon,
        double.MaxValue, double.MinValue, BitConverter.Int64BitsToDouble(0x7FF8000000000000),
    };

    private static float[] Fp32Values(int n) =>
        Enumerable.Range(0, n).Select(i => i < Singles.Length ? Singles[i] : i * 1.25f).ToArray();

    private static double[] Fp64Values(int n) =>
        Enumerable.Range(0, n).Select(i => i < Doubles.Length ? Doubles[i] : i * 1.25d).ToArray();

    private static IEnumerable<int> Bits(IEnumerable<float> values) =>
        values.Select(BitConverter.SingleToInt32Bits);

    private static IEnumerable<long> Bits(IEnumerable<double> values) =>
        values.Select(BitConverter.DoubleToInt64Bits);

    /// <summary>Both arrays, each followed by a field that shows the decoder is back in step.</summary>
    private static byte[] Message(float[] singles, double[] doubles) => Encode(8192, os =>
    {
        os.WriteArrayFp32(1, singles);
        os.WriteUnsigned(2, 300);
        os.WriteArrayFp64(3, doubles);
        os.WriteUnsigned(4, 5);
    });

    private static DecodeStatus Feed(IStream iss, byte[] wire, int chunk, IVisitor sink)
    {
        DecodeStatus status = DecodeStatus.Incomplete;
        for (int i = 0; i < wire.Length; i += chunk)
        {
            status = iss.Feed(wire, i, Math.Min(chunk, wire.Length - i), sink);
        }
        return status;
    }

    private static void CheckDecode(int n, int chunk, bool take)
    {
        float[] singles = Fp32Values(n);
        double[] doubles = Fp64Values(n);
        var sink = new Sink { Take = take, Extra = 2 };
        Assert.Equal(DecodeStatus.Complete, Feed(new IStream(), Message(singles, doubles), chunk, sink));

        var calls = new List<string> { $"begin 1 Fp32 {n}", "unsigned 2 300", $"begin 3 Fp64 {n}", "unsigned 4 5" };
        if (n != 0)
        {
            calls.Insert(1, $"fp32 1 {n}");
            calls.Insert(4, $"fp64 3 {n}");
        }
        Assert.Equal(calls, sink.Calls);

        if (take && n != 0)
        {
            // The elements land in place, and the room behind them stays as it was.
            Assert.Equal(Bits(singles.Concat(new[] { -7f, -7f })), Bits(sink.Singles!));
            Assert.Equal(Bits(doubles.Concat(new[] { -7d, -7d })), Bits(sink.Doubles!));
            Assert.Empty(sink.Fp32s);
            Assert.Empty(sink.Fp64s);
        }
        else
        {
            Assert.Equal(Bits(singles), Bits(sink.Fp32s));
            Assert.Equal(Bits(doubles), Bits(sink.Fp64s));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EveryLengthDecodesWhole(bool take)
    {
        for (int n = 0; n <= 80; n++)
        {
            CheckDecode(n, int.MaxValue / 2, take);
        }
        CheckDecode(500, int.MaxValue / 2, take);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EveryChunkSizeGivesTheSameElements(bool take)
    {
        foreach (int n in new[] { 0, 1, 2, 9, 40 })
        {
            for (int chunk = 1; chunk <= 70; chunk++)
            {
                CheckDecode(n, chunk, take);
            }
        }
    }

    /// <summary>One cut at every byte, so that it falls into each word and each element once.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACutAtAnyByteGivesTheSameElements(bool take)
    {
        float[] singles = Fp32Values(11);
        double[] doubles = Fp64Values(11);
        byte[] wire = Message(singles, doubles);
        for (int cut = 0; cut <= wire.Length; cut++)
        {
            var sink = new Sink { Take = take };
            var iss = new IStream();
            iss.Feed(wire, 0, cut, sink);
            Assert.Equal(DecodeStatus.Complete, iss.Feed(wire, cut, wire.Length - cut, sink));
            Assert.Equal(Bits(singles), Bits(take ? sink.Singles! : sink.Fp32s));
            Assert.Equal(Bits(doubles), Bits(take ? sink.Doubles! : sink.Fp64s));
        }
    }

    /// <summary>A truncated array leaves what did not arrive as the visitor made it, a half element too.</summary>
    [Fact]
    public void ATruncatedArrayFillsOnlyItsWholeElements()
    {
        byte[] wire = Encode(256, os => os.WriteArrayFp32(1, new[] { 1f, 2f, 3f, 4f }));
        for (int missing = 1; missing <= 16; missing++)
        {
            foreach (int chunk in new[] { 1, 6, 64 })
            {
                var sink = new Sink();
                byte[] part = wire.AsSpan(0, wire.Length - missing).ToArray();
                Assert.Equal(DecodeStatus.Incomplete, Feed(new IStream(), part, chunk, sink));
                int whole = (16 - missing) / 4;
                Assert.Equal(
                    Enumerable.Range(1, 4).Select(i => i <= whole ? (float)i : -7f), sink.Singles!);
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(1024)]
    public void ADestinationTooShortIsRefusedBeforeAnElementIsWritten(int chunk)
    {
        foreach (bool wide in new[] { false, true })
        {
            byte[] wire = Encode(256, os =>
            {
                if (wide)
                {
                    os.WriteArrayFp64(1, new double[] { 1, 2, 3 });
                }
                else
                {
                    os.WriteArrayFp32(1, new float[] { 1, 2, 3 });
                }
            });
            var sink = new Sink { Extra = -1 };
            var ex = Assert.Throws<SofabException>(() => Feed(new IStream(), wire, chunk, sink));
            Assert.Equal(SofabError.Argument, ex.Error);
            Assert.All(sink.Singles ?? Array.Empty<float>(), v => Assert.Equal(-7f, v));
            Assert.All(sink.Doubles ?? Array.Empty<double>(), v => Assert.Equal(-7d, v));
        }
    }

    /// <summary>A visitor refusal at the count wins over the offer, which is never made.</summary>
    [Fact]
    public void NoOfferAfterARefusedCount()
    {
        byte[] wire = Encode(256, os => os.WriteArrayFp32(1, new float[3]));
        foreach (int chunk in new[] { 1, 256 })
        {
            var sink = new Refusing();
            var ex = Assert.Throws<SofabException>(() => Feed(new IStream(), wire, chunk, sink));
            Assert.Equal(SofabError.InvalidMessage, ex.Error);
            Assert.False(sink.Offered);
        }
    }

    private sealed class Refusing : IVisitor
    {
        public bool Offered;

        public void ArrayBegin(int id, ArrayKind kind, int count) =>
            throw new SofabException(SofabError.InvalidMessage, "too many");

        public float[]? Fp32Array(int id, int count)
        {
            Offered = true;
            return new float[count];
        }
    }

    /// <summary>A lone float after an array goes to its callback, not into the last destination.</summary>
    [Fact]
    public void AScalarAfterAnArrayIsNotWrittenIntoIt()
    {
        byte[] wire = Encode(256, os =>
        {
            os.WriteArrayFp32(1, new[] { 1f, 2f });
            os.WriteFp32(1, 9f);
            os.WriteFp64(1, 10d);
        });
        for (int chunk = 1; chunk <= wire.Length; chunk++)
        {
            var sink = new Sink();
            Assert.Equal(DecodeStatus.Complete, Feed(new IStream(), wire, chunk, sink));
            Assert.Equal(new[] { 1f, 2f }, sink.Singles!);
            Assert.Equal(new[] { 9f }, sink.Fp32s);
            Assert.Equal(new[] { 10d }, sink.Fp64s);
        }
    }
}
