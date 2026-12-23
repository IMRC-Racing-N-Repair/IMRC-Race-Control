using System.Globalization;
using System.Windows.Data;
using IMRCRaceControl.Core;
using IMRCRaceControl.Models;

namespace IMRCRaceControl.Dialogs;

public partial class RoundMainBuilderDialog
{
    private sealed class SeedTextConverter(Func<SessionEntrant, string> format) : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is SessionEntrant entrant ? format(entrant) : "—";
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }

    private void UpdateSeedColumn(HeatPlan? plan)
    {
        var header = "SEED";
        Func<SessionEntrant, string> format = e => e.SeedRank > 0 ? e.SeedRank.ToString() : "—";
        if (plan is not null)
        {
            var qualifying = plan.SessionType == SessionType.Qualifying;
            var overall = qualifying ? plan.QualificationOrder == QualificationOrder.OverallRoundResults
                : plan.MainSortOrder == MainSortOrder.OverallRoundResults;
            var previous = qualifying && plan.QualificationOrder == QualificationOrder.PreviousRound;
            if (plan.QualificationOrder == QualificationOrder.PracticeResults)
            {
                header = $"P{plan.PracticeSourceRound} SEED";
                format = e => e.SeedingPosition?.ToString() ?? "—";
            }
            else if (qualifying && plan.QualificationOrder == QualificationOrder.SeedingResults)
            {
                header = "Q1 SEED";
                format = e => e.SeedingPosition?.ToString() ?? "—";
            }
            else if (plan.SessionType is SessionType.ClassPractice or SessionType.Seeding)
            {
                header = "RANK";
                if (plan.QualificationOrder != QualificationOrder.Ranked) format = _ => "—";
            }
            else if (overall || previous)
            {
                var results = OverallQualifyingSeed.BestRuns(PreviewSessions, plan.ClassId,
                    qualifying ? plan.Round : null, previous ? plan.Round - 1 : null)
                    .ToDictionary(r => r.DriverId, StringComparer.OrdinalIgnoreCase);
                header = previous ? $"Q{plan.Round - 1} LAPS/TIME" : "OVERALL LAPS/TIME";
                format = e => results.TryGetValue(e.DriverId, out var run) ? $"{run.LapsTime} ({run.Rounds})" : "—";
            }
            else if (!qualifying && plan.MainSortOrder == MainSortOrder.QualifyingRank)
            {
                var ranks = GetCurrentQualifyingRankOrder(plan.ClassId)
                    .Select((id, index) => (id, rank: index + 1))
                    .ToDictionary(x => x.id, x => x.rank, StringComparer.OrdinalIgnoreCase);
                header = "QUAL RANK";
                format = e => ranks.TryGetValue(e.DriverId, out var rank) ? rank.ToString() : "—";
            }
            else if (qualifying && plan.QualificationOrder == QualificationOrder.Ranked ||
                !qualifying && plan.MainSortOrder == MainSortOrder.DriverSeed)
                header = "RANK";
            else
                format = _ => "—";
        }
        LineupSeedColumn.Header = header;
        LineupSeedColumn.Binding = new Binding { Converter = new SeedTextConverter(format), Mode = BindingMode.OneWay };
    }
}
