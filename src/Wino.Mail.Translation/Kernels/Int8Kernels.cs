using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace Wino.Mail.Translation.Kernels;

/// <summary>Instruction sets for the int8 products. Every level computes the exact same int32 sums.</summary>
public enum KernelLevel
{
    Scalar,
    Vector128,
    Ssse3,
    Neon,
    ArmDotProduct,
    Avx2,
    AvxVnni,
    Avx512Vnni,
}

/// <summary>
/// Int8 matrix products: C[m, j] = dot(A[m, :], B[row j, :]) * unquant + bias[row j], with A and B signed int8 in
/// [-127, 127] and B stored row by row (one row per output column), as the Marian intgemm files store it.
/// </summary>
public static class Int8Kernels
{
    public static KernelLevel Best { get; } = Detect();

    public static IEnumerable<KernelLevel> Supported()
    {
        yield return KernelLevel.Scalar;
        if (Vector128.IsHardwareAccelerated)
            yield return KernelLevel.Vector128;
        if (Ssse3.IsSupported)
            yield return KernelLevel.Ssse3;
        if (AdvSimd.IsSupported)
            yield return KernelLevel.Neon;
        if (Dp.IsSupported)
            yield return KernelLevel.ArmDotProduct;
        if (Avx2.IsSupported)
            yield return KernelLevel.Avx2;
        if (AvxVnni.IsSupported)
            yield return KernelLevel.AvxVnni;
        if (AvxVnni.V512.IsSupported)
            yield return KernelLevel.Avx512Vnni;
    }

    private static KernelLevel Detect()
    {
        if (AvxVnni.V512.IsSupported)
            return KernelLevel.Avx512Vnni;
        if (AvxVnni.IsSupported)
            return KernelLevel.AvxVnni;
        if (Avx2.IsSupported)
            return KernelLevel.Avx2;
        if (Dp.IsSupported)
            return KernelLevel.ArmDotProduct;
        if (Ssse3.IsSupported)
            return KernelLevel.Ssse3;
        if (AdvSimd.IsSupported)
            return KernelLevel.Neon;
        return Vector128.IsHardwareAccelerated ? KernelLevel.Vector128 : KernelLevel.Scalar;
    }

    /// <summary>Quantizes floats to int8 with round-to-nearest-even and clamping to [-127, 127].</summary>
    internal static void Quantize(ReadOnlySpan<float> input, float multiplier, Span<sbyte> output)
    {
        for (var i = 0; i < input.Length; i++)
        {
            var v = MathF.Round(input[i] * multiplier, MidpointRounding.ToEven);
            output[i] = (sbyte)Math.Clamp(v, -127f, 127f);
        }
    }

    /// <param name="a">M rows of K quantized activations.</param>
    /// <param name="b">Weight rows of K values each.</param>
    /// <param name="bRowSums">Sum of each weight row, for the unsigned (VNNI) products.</param>
    /// <param name="rows">Weight rows to use, in output order; empty for all rows.</param>
    internal static void MatMul(
        ReadOnlySpan<sbyte> a, int m, int k,
        ReadOnlySpan<sbyte> b, ReadOnlySpan<int> bRowSums, ReadOnlySpan<int> rows, int n,
        float unquant, ReadOnlySpan<float> bias, Span<float> c, KernelLevel level)
    {
        // Weight rows outside, activation rows inside: each weight row is read once while the few activation rows stay in cache.
        for (var j = 0; j < n; j++)
        {
            var r = rows.IsEmpty ? j : rows[j];
            var bRow = b.Slice(r * k, k);
            for (var i = 0; i < m; i++)
                c[i * n + j] = Dot(a.Slice(i * k, k), bRow, bRowSums[r], level) * unquant + bias[r];
        }
    }

    /// <summary>The int32 dot product of two int8 rows; <paramref name="bSum"/> is the sum of <paramref name="b"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Dot(ReadOnlySpan<sbyte> a, ReadOnlySpan<sbyte> b, int bSum, KernelLevel level) => level switch
    {
        KernelLevel.Avx512Vnni when a.Length % 64 == 0 => DotAvx512Vnni(a, b, bSum),
        KernelLevel.AvxVnni when a.Length % 32 == 0 => DotAvxVnni(a, b, bSum),
        KernelLevel.Avx2 when a.Length % 32 == 0 => DotAvx2(a, b),
        KernelLevel.Ssse3 when a.Length % 16 == 0 => DotSsse3(a, b),
        KernelLevel.Neon when a.Length % 16 == 0 => DotNeon(a, b),
        KernelLevel.ArmDotProduct when a.Length % 16 == 0 => DotArm(a, b),
        KernelLevel.Vector128 when a.Length % 16 == 0 => DotVector128(a, b),
        _ => DotScalar(a, b),
    };

    private static int DotScalar(ReadOnlySpan<sbyte> a, ReadOnlySpan<sbyte> b)
    {
        var sum = 0;
        for (var i = 0; i < a.Length; i++)
            sum += a[i] * b[i];
        return sum;
    }

    private static int DotVector128(ReadOnlySpan<sbyte> a, ReadOnlySpan<sbyte> b)
    {
        ref var pa = ref MemoryMarshal.GetReference(a);
        ref var pb = ref MemoryMarshal.GetReference(b);
        var acc = Vector128<int>.Zero;
        for (nuint i = 0; i < (nuint)a.Length; i += 16)
        {
            var va = Vector128.LoadUnsafe(ref pa, i);
            var vb = Vector128.LoadUnsafe(ref pb, i);
            var (aLo, aHi) = Vector128.Widen(va);
            var (bLo, bHi) = Vector128.Widen(vb);
            var p = aLo * bLo + aHi * bHi; // |p| <= 2 * 127 * 127 fits in int16
            var (pLo, pHi) = Vector128.Widen(p);
            acc += pLo + pHi;
        }

        return Vector128.Sum(acc);
    }

    // ARM64 baseline: widening multiplies to int16, then pairwise widening adds into int32.
    private static int DotNeon(ReadOnlySpan<sbyte> a, ReadOnlySpan<sbyte> b)
    {
        ref var pa = ref MemoryMarshal.GetReference(a);
        ref var pb = ref MemoryMarshal.GetReference(b);
        var acc = Vector128<int>.Zero;
        for (nuint i = 0; i < (nuint)a.Length; i += 16)
        {
            var va = Vector128.LoadUnsafe(ref pa, i);
            var vb = Vector128.LoadUnsafe(ref pb, i);
            acc = AdvSimd.AddPairwiseWideningAndAdd(acc, AdvSimd.MultiplyWideningLower(va.GetLower(), vb.GetLower()));
            acc = AdvSimd.AddPairwiseWideningAndAdd(acc, AdvSimd.MultiplyWideningUpper(va, vb));
        }

        return Vector128.Sum(acc);
    }

    private static int DotArm(ReadOnlySpan<sbyte> a, ReadOnlySpan<sbyte> b)
    {
        ref var pa = ref MemoryMarshal.GetReference(a);
        ref var pb = ref MemoryMarshal.GetReference(b);
        var acc = Vector128<int>.Zero;
        for (nuint i = 0; i < (nuint)a.Length; i += 16)
            acc = Dp.DotProduct(acc, Vector128.LoadUnsafe(ref pa, i), Vector128.LoadUnsafe(ref pb, i));
        return Vector128.Sum(acc);
    }

    // The same as DotAvx2 on 128 bits: within the x86-64-v2 baseline, so it is what a default Native AOT build runs.
    private static int DotSsse3(ReadOnlySpan<sbyte> a, ReadOnlySpan<sbyte> b)
    {
        ref var pa = ref MemoryMarshal.GetReference(a);
        ref var pb = ref MemoryMarshal.GetReference(b);
        var ones = Vector128.Create((short)1);
        var acc = Vector128<int>.Zero;
        for (nuint i = 0; i < (nuint)a.Length; i += 16)
        {
            var va = Vector128.LoadUnsafe(ref pa, i);
            var vb = Vector128.LoadUnsafe(ref pb, i);
            var pairs = Ssse3.MultiplyAddAdjacent(Ssse3.Abs(va), Ssse3.Sign(vb, va));
            acc = Sse2.Add(acc, Sse2.MultiplyAddAdjacent(pairs, ones));
        }

        return Vector128.Sum(acc);
    }

    // maddubs(|a|, sign(b, a)) multiplies |a| by b carrying the sign of a; pairs stay within int16 since |a|, |b| <= 127.
    private static int DotAvx2(ReadOnlySpan<sbyte> a, ReadOnlySpan<sbyte> b)
    {
        ref var pa = ref MemoryMarshal.GetReference(a);
        ref var pb = ref MemoryMarshal.GetReference(b);
        var ones = Vector256.Create((short)1);
        var acc = Vector256<int>.Zero;
        for (nuint i = 0; i < (nuint)a.Length; i += 32)
        {
            var va = Vector256.LoadUnsafe(ref pa, i);
            var vb = Vector256.LoadUnsafe(ref pb, i);
            var pairs = Avx2.MultiplyAddAdjacent(Avx2.Abs(va), Avx2.Sign(vb, va));
            acc = Avx2.Add(acc, Avx2.MultiplyAddAdjacent(pairs, ones));
        }

        return Vector256.Sum(acc);
    }

    // VNNI multiplies unsigned by signed bytes: a + 128 is unsigned, and 128 * sum(b) is taken off afterwards.
    private static int DotAvxVnni(ReadOnlySpan<sbyte> a, ReadOnlySpan<sbyte> b, int bSum)
    {
        ref var pa = ref MemoryMarshal.GetReference(a);
        ref var pb = ref MemoryMarshal.GetReference(b);
        var flip = Vector256.Create((byte)0x80);
        var acc = Vector256<int>.Zero;
        for (nuint i = 0; i < (nuint)a.Length; i += 32)
        {
            var va = Vector256.LoadUnsafe(ref pa, i).AsByte() ^ flip;
            acc = AvxVnni.MultiplyWideningAndAdd(acc, va, Vector256.LoadUnsafe(ref pb, i));
        }

        return Vector256.Sum(acc) - 128 * bSum;
    }

    private static int DotAvx512Vnni(ReadOnlySpan<sbyte> a, ReadOnlySpan<sbyte> b, int bSum)
    {
        ref var pa = ref MemoryMarshal.GetReference(a);
        ref var pb = ref MemoryMarshal.GetReference(b);
        var flip = Vector512.Create((byte)0x80);
        var acc = Vector512<int>.Zero;
        for (nuint i = 0; i < (nuint)a.Length; i += 64)
        {
            var va = Vector512.LoadUnsafe(ref pa, i).AsByte() ^ flip;
            acc = AvxVnni.V512.MultiplyWideningAndAdd(acc, va, Vector512.LoadUnsafe(ref pb, i));
        }

        return Vector512.Sum(acc) - 128 * bSum;
    }
}
