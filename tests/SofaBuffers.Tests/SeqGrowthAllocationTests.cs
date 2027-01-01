/*
 * SofaBuffers C# - the growth geometry of the wrapper-array helpers.
 *
 * SPDX-License-Identifier: MIT
 */
using System;
using System.Collections.Generic;
using sofab;
using Xunit;

namespace SofaBuffers.Tests;

/// <summary>
/// Filling an array must not cost O(n²) copies (CORELIB_PLAN §7.2 item 8): twice the
/// elements allocate about twice the bytes, not four times.
/// </summary>
public class SeqGrowthAllocationTests
{
    private const int N = 4096;
    private const long None = -1, Cap = 1 << 20;

    private static long Allocated(Action<int> fill, int n)
    {
        long least = long.MaxValue;
        for (int i = 0; i < 5; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            fill(n);
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        return least;
    }

    private static double Ratio(Action<int> fill) => (double)Allocated(fill, 2 * N) / Allocated(fill, N);

    /// <summary>One element after the other, and only the last one.</summary>
    private static void AssertLinear<T>(string what, Action<List<T>, int> reserve)
    {
        double dense = Ratio(n =>
        {
            var list = new List<T>();
            for (int id = 0; id < n; id++) reserve(list, id);
        });
        double sparse = Ratio(n => reserve(new List<T>(), n - 1));
        Assert.True(dense < 3, $"{what}, every element: twice the elements cost {dense} times the bytes");
        Assert.True(sparse < 3, $"{what}, last element only: twice the elements cost {sparse} times the bytes");
    }

    [Fact]
    public void ElementsAndRowsGrowLinearly()
    {
        AssertLinear<string>("PlaceElem", (l, id) => Seq.PlaceElem(l, id, "", "x", None, Cap));
        AssertLinear<object>("ReserveElem", (l, id) => Seq.ReserveElem(l, id, () => new object(), None, Cap));
        AssertLinear<List<int>>("ReserveRow", (l, id) => Seq.ReserveRow(l, id, None, Cap));
    }

    /// <summary>The measurement tells the two apart: growing by one slot each time fails it.</summary>
    [Fact]
    public void GrowingByOneSlotIsDetected()
    {
        double ratio = Ratio(n =>
        {
            int[] a = Array.Empty<int>();
            for (int id = 0; id < n; id++) Array.Resize(ref a, id + 1);
        });
        Assert.True(ratio > 3.5, $"quadratic growth measured as {ratio}");
    }
}
