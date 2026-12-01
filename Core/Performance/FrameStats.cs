namespace ZerkSense5.Performance;

readonly record struct FrameStats(int Frames, double Seconds, double AverageFps, double AverageMs, double MedianMs, double Low1Fps, double Low01Fps, double MaxMs)
{
    public static FrameStats From(ReadOnlySpan<double> frameTimesMs)
    {
        if (frameTimesMs.IsEmpty) return default;
        var sorted = frameTimesMs.ToArray();
        Array.Sort(sorted);
        double total = 0;
        foreach (var ms in sorted) total += ms;
        double average = total / sorted.Length;
        return new FrameStats(
            sorted.Length,
            total / 1000,
            1000 / average,
            average,
            Percentile(sorted, 0.5),
            1000 / Percentile(sorted, 0.99),
            1000 / Percentile(sorted, 0.999),
            sorted[^1]);
    }

    static double Percentile(double[] sorted, double p)
    {
        int index = (int)Math.Ceiling(p * sorted.Length) - 1;
        return sorted[Math.Clamp(index, 0, sorted.Length - 1)];
    }
}
