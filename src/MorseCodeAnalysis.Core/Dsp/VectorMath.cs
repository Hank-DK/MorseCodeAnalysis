using System.Numerics;
using System.Runtime.InteropServices;

namespace MorseCodeAnalysis.Core.Dsp;

/// <summary>以 CPU 向量指令加速的小型運算，讓即時解碼不會占用太多 CPU。</summary>
internal static class VectorMath
{
    public static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        int width = Vector<float>.Count, i = 0;
        var sum = Vector<float>.Zero;
        for (; i <= a.Length - width; i += width) sum += new Vector<float>(a[i..]) * new Vector<float>(b[i..]);
        float result = Vector.Sum(sum);
        for (; i < a.Length; i++) result += a[i] * b[i];
        return result;
    }

    /// <summary>max(a[i] + b[i] + c[i])；三個陣列長度相同，空陣列回傳極小值。</summary>
    public static float MaxOfSum(ReadOnlySpan<float> a, ReadOnlySpan<float> b, ReadOnlySpan<float> c)
    {
        int width = Vector<float>.Count, i = 0;
        float best = float.NegativeInfinity;
        if (a.Length >= width)
        {
            var max = new Vector<float>(float.NegativeInfinity);
            ref float ra = ref MemoryMarshal.GetReference(a);
            ref float rb = ref MemoryMarshal.GetReference(b);
            ref float rc = ref MemoryMarshal.GetReference(c);
            for (; i <= a.Length - width; i += width)
                max = Vector.Max(max, Vector.LoadUnsafe(ref ra, (nuint)i) + Vector.LoadUnsafe(ref rb, (nuint)i) + Vector.LoadUnsafe(ref rc, (nuint)i));
            for (int j = 0; j < width; j++) best = Math.Max(best, max[j]);
        }
        for (; i < a.Length; i++) best = Math.Max(best, a[i] + b[i] + c[i]);
        return best;
    }

    /// <summary>max(a[i] + b[i])。</summary>
    public static float MaxOfSum(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        int width = Vector<float>.Count, i = 0;
        float best = float.NegativeInfinity;
        if (a.Length >= width)
        {
            var max = new Vector<float>(float.NegativeInfinity);
            ref float ra = ref MemoryMarshal.GetReference(a);
            ref float rb = ref MemoryMarshal.GetReference(b);
            for (; i <= a.Length - width; i += width)
                max = Vector.Max(max, Vector.LoadUnsafe(ref ra, (nuint)i) + Vector.LoadUnsafe(ref rb, (nuint)i));
            for (int j = 0; j < width; j++) best = Math.Max(best, max[j]);
        }
        for (; i < a.Length; i++) best = Math.Max(best, a[i] + b[i]);
        return best;
    }
}
