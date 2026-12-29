/*
 * SofaBuffers C# - the wire bits of a float: every NaN becomes the canonical one.
 *
 * SPDX-License-Identifier: MIT
 */

using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace sofab;

/// <summary>
/// The one step between a float and its wire bytes: a NaN of any sign, kind or
/// payload is written as the canonical NaN, every other value with its exact bits
/// (CORELIB_PLAN §4.6, §6.5).
/// </summary>
/// <remarks>
/// <c>float.NaN</c> and <c>double.NaN</c> are not the canonical pattern: .NET
/// defines both with the sign bit set.
/// <para>
/// A NaN is recognised by comparing the value with itself, not by testing its bits
/// as an integer. .NET has no fast-math mode that could remove the comparison, and
/// it is the cheaper test: one compare instruction instead of a mask and a compare
/// against a constant, in the scalar and in the vector form.
/// </para>
/// <para>
/// The array form copies a vector at a time and selects the canonical NaN in the
/// same pass. Measured in instructions executed, that is cheaper than scanning a
/// block first and copying it afterwards, at every length. A length that is no
/// multiple of the vector ends with one vector that overlaps the previous one, so
/// short arrays need no element loop.
/// </para>
/// </remarks>
internal static class CanonicalNan
{
    private const int Fp32 = 0x7FC00000;
    private const long Fp64 = 0x7FF8000000000000L;

    /// <summary>The bits <paramref name="value"/> has on the wire.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Bits(float value) =>
        float.IsNaN(value) ? Fp32 : BitConverter.SingleToInt32Bits(value);

    /// <summary>The bits <paramref name="value"/> has on the wire.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Bits(double value) =>
        double.IsNaN(value) ? Fp64 : BitConverter.DoubleToInt64Bits(value);

    /// <summary>
    /// Write every element of <paramref name="src"/> in wire order. The caller has
    /// checked that <c>4 * src.Length</c> bytes fit at <paramref name="dst"/>.
    /// </summary>
    public static void Write(ref byte dst, ReadOnlySpan<float> src)
    {
        ref float from = ref MemoryMarshal.GetReference(src);
        nuint n = (uint)src.Length;
        nuint i = 0;
        // The vector forms store in host order, which is wire order only here.
        if (BitConverter.IsLittleEndian && Vector128.IsHardwareAccelerated
            && n >= (nuint)Vector128<float>.Count)
        {
            ref float to = ref Unsafe.As<byte, float>(ref dst);
            if (Vector256.IsHardwareAccelerated && n >= (nuint)Vector256<float>.Count)
            {
                // Long arrays: four vectors per turn, leaving at least one to the loop below.
                nuint w = (nuint)Vector256<float>.Count;
                while (n >= 5 * w)
                {
                    Select(Vector256.LoadUnsafe(ref from)).StoreUnsafe(ref to);
                    Select(Vector256.LoadUnsafe(ref from, w)).StoreUnsafe(ref to, w);
                    Select(Vector256.LoadUnsafe(ref from, 2 * w)).StoreUnsafe(ref to, 2 * w);
                    Select(Vector256.LoadUnsafe(ref from, 3 * w)).StoreUnsafe(ref to, 3 * w);
                    from = ref Unsafe.Add(ref from, 4 * w);
                    to = ref Unsafe.Add(ref to, 4 * w);
                    n -= 4 * w;
                }
                nuint last = n - w;
                do
                {
                    Select(Vector256.LoadUnsafe(ref from, i)).StoreUnsafe(ref to, i);
                    i += w;
                }
                while (i <= last);
                if (i != n)
                {
                    Select(Vector256.LoadUnsafe(ref from, last)).StoreUnsafe(ref to, last);
                }
                return;
            }
            nuint last128 = n - (nuint)Vector128<float>.Count;
            do
            {
                Select(Vector128.LoadUnsafe(ref from, i)).StoreUnsafe(ref to, i);
                i += (nuint)Vector128<float>.Count;
            }
            while (i <= last128);
            if (i != n)
            {
                Select(Vector128.LoadUnsafe(ref from, last128)).StoreUnsafe(ref to, last128);
            }
            return;
        }
        for (; i < n; i++)
        {
            int bits = Bits(Unsafe.Add(ref from, i));
            Unsafe.WriteUnaligned(
                ref Unsafe.Add(ref dst, i * sizeof(float)),
                BitConverter.IsLittleEndian ? bits : BinaryPrimitives.ReverseEndianness(bits));
        }
    }

    /// <summary>
    /// Write every element of <paramref name="src"/> in wire order. The caller has
    /// checked that <c>8 * src.Length</c> bytes fit at <paramref name="dst"/>.
    /// </summary>
    public static void Write(ref byte dst, ReadOnlySpan<double> src)
    {
        ref double from = ref MemoryMarshal.GetReference(src);
        nuint n = (uint)src.Length;
        nuint i = 0;
        // The vector forms store in host order, which is wire order only here.
        if (BitConverter.IsLittleEndian && Vector128.IsHardwareAccelerated
            && n >= (nuint)Vector128<double>.Count)
        {
            ref double to = ref Unsafe.As<byte, double>(ref dst);
            if (Vector256.IsHardwareAccelerated && n >= (nuint)Vector256<double>.Count)
            {
                // Long arrays: four vectors per turn, leaving at least one to the loop below.
                nuint w = (nuint)Vector256<double>.Count;
                while (n >= 5 * w)
                {
                    Select(Vector256.LoadUnsafe(ref from)).StoreUnsafe(ref to);
                    Select(Vector256.LoadUnsafe(ref from, w)).StoreUnsafe(ref to, w);
                    Select(Vector256.LoadUnsafe(ref from, 2 * w)).StoreUnsafe(ref to, 2 * w);
                    Select(Vector256.LoadUnsafe(ref from, 3 * w)).StoreUnsafe(ref to, 3 * w);
                    from = ref Unsafe.Add(ref from, 4 * w);
                    to = ref Unsafe.Add(ref to, 4 * w);
                    n -= 4 * w;
                }
                nuint last = n - w;
                do
                {
                    Select(Vector256.LoadUnsafe(ref from, i)).StoreUnsafe(ref to, i);
                    i += w;
                }
                while (i <= last);
                if (i != n)
                {
                    Select(Vector256.LoadUnsafe(ref from, last)).StoreUnsafe(ref to, last);
                }
                return;
            }
            nuint last128 = n - (nuint)Vector128<double>.Count;
            do
            {
                Select(Vector128.LoadUnsafe(ref from, i)).StoreUnsafe(ref to, i);
                i += (nuint)Vector128<double>.Count;
            }
            while (i <= last128);
            if (i != n)
            {
                Select(Vector128.LoadUnsafe(ref from, last128)).StoreUnsafe(ref to, last128);
            }
            return;
        }
        for (; i < n; i++)
        {
            long bits = Bits(Unsafe.Add(ref from, i));
            Unsafe.WriteUnaligned(
                ref Unsafe.Add(ref dst, i * sizeof(double)),
                BitConverter.IsLittleEndian ? bits : BinaryPrimitives.ReverseEndianness(bits));
        }
    }

    // Equals(v, v) is all ones in every lane that is no NaN.

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Select(Vector128<float> v) =>
        Vector128.ConditionalSelect(Vector128.Equals(v, v), v, Vector128.Create(Fp32).AsSingle());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Select(Vector256<float> v) =>
        Vector256.ConditionalSelect(Vector256.Equals(v, v), v, Vector256.Create(Fp32).AsSingle());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<double> Select(Vector128<double> v) =>
        Vector128.ConditionalSelect(Vector128.Equals(v, v), v, Vector128.Create(Fp64).AsDouble());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<double> Select(Vector256<double> v) =>
        Vector256.ConditionalSelect(Vector256.Equals(v, v), v, Vector256.Create(Fp64).AsDouble());
}
