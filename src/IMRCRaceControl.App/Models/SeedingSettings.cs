namespace IMRCRaceControl.Models;

public enum SeedMetric { FastestLap, Consecutive2, Consecutive3, Consecutive5, LapsTime, Average3, Average5, AverageBest, AverageAll }

public sealed record SeedingSettings
{
    public bool Enabled { get; init; }
    public RaceFormat Format { get; init; }
    public double Minutes { get; init; } = 3;
    public int TargetLaps { get; init; } = 10;
    public int Capacity { get; init; } = 8;
    public int Rounds { get; init; } = 2;
    public int CountBest { get; init; } = 1;
    public SeedMetric Metric { get; init; } = SeedMetric.Consecutive3;
    public int AverageLaps { get; init; } = 10;
    public string RankingLabel() => Metric == SeedMetric.AverageBest
        ? $"Average of best {AverageLaps} laps" : Label(Metric);
    public bool DefaultForQ1 { get; init; } = true;

    public static string Label(SeedMetric metric) => metric switch
    {
        SeedMetric.FastestLap => "Fastest lap",
        SeedMetric.Consecutive2 => "Best 2 consecutive laps",
        SeedMetric.Consecutive3 => "Best 3 consecutive laps",
        SeedMetric.Consecutive5 => "Best 5 consecutive laps",
        SeedMetric.LapsTime => "Most laps / lowest time",
        SeedMetric.Average3 => "Average of best 3 laps",
        SeedMetric.Average5 => "Top 5 average",
        SeedMetric.AverageBest => "Best average (choose laps)",
        SeedMetric.AverageAll => "Average of all laps",
        _ => throw new ArgumentOutOfRangeException(nameof(metric))
    };

    public static int RequiredLaps(SeedMetric metric, int averageLaps) => metric switch
    {
        SeedMetric.Consecutive2 => 2,
        SeedMetric.Consecutive3 or SeedMetric.Average3 => 3,
        SeedMetric.Consecutive5 or SeedMetric.Average5 => 5,
        SeedMetric.AverageBest => Math.Clamp(averageLaps, 2, 10000),
        _ => 1
    };
}
