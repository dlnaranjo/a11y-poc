using A11y.Core.Estimation;
using A11y.Core.Models;

namespace A11y.Tests;

public class EstimatorTests
{
    [Fact]
    public void DefaultCard_GivesTheHoursAndCostWorkedOutByHand()
    {
        // image-alt: critical, 3 places = 2.0 + 0.25 x 3 = 2.75 -> 2.8
        // color-contrast: serious, 10 places = 1.5 + 0.2 x 10 = 3.5
        // fix 6.3, retest 20% = 1.26 -> 1.3, manual 2 flows x 2 h = 4.0, low = 11.6, high = 11.6 x 1.3 = 15.08 -> 15.1
        var estimate = Estimator.Calculate(
            new[]
            {
                new EstimateInput("image-alt", "Images", Impact.Critical, 3),
                new EstimateInput("color-contrast", "Contrast", Impact.Serious, 10),
            },
            manualFlows: 2,
            new RateCard());

        Assert.Equal(6.3, estimate.FixHours, 5);
        Assert.Equal(1.3, estimate.RetestHours, 5);
        Assert.Equal(4.0, estimate.ManualReviewHours, 5);
        Assert.Equal(11.6, estimate.HoursLow, 5);
        Assert.Equal(15.1, estimate.HoursHigh, 5);
        Assert.Equal(290.00m, estimate.CostLow);
        Assert.Equal(377.50m, estimate.CostHigh);
        Assert.Equal("USD", estimate.Currency);
    }

    [Fact]
    public void RuleThatFailsEverywhere_DoesNotKeepGrowingPastTheCap()
    {
        var card = new RateCard { InstanceCap = 50 };

        var fifty = Estimator.Calculate(new[] { new EstimateInput("r", "r", Impact.Minor, 50) }, 0, card);
        var fiveHundred = Estimator.Calculate(new[] { new EstimateInput("r", "r", Impact.Minor, 500) }, 0, card);

        Assert.Equal(fifty.FixHours, fiveHundred.FixHours);
        Assert.Equal(5.5, fiveHundred.FixHours, 5); // 0.5 + 0.1 x 50
    }

    [Fact]
    public void RuleSpecificEffort_WinsOverTheDefaultForItsImpact()
    {
        var card = new RateCard();
        card.ByRule["image-alt"] = new EffortRule(1.0, 0.0);

        var estimate = Estimator.Calculate(new[] { new EstimateInput("image-alt", "Images", Impact.Critical, 40) }, 0, card);

        Assert.Equal(1.0, estimate.FixHours, 5);
    }

    [Fact]
    public void NoFindingsAndNoManualReview_IsZero()
    {
        var estimate = Estimator.Calculate(Array.Empty<EstimateInput>(), 0, new RateCard());

        Assert.Equal(0, estimate.HoursLow);
        Assert.Equal(0, estimate.HoursHigh);
        Assert.Equal(0m, estimate.CostHigh);
        Assert.Empty(estimate.Lines);
    }

    [Fact]
    public void CustomRateAndContingency_ChangeTheCostAndTheRange()
    {
        var card = new RateCard { HourlyRate = 10m, ContingencyPercent = 100, RetestFraction = 0, Currency = "EUR" };

        var estimate = Estimator.Calculate(new[] { new EstimateInput("r", "r", Impact.Moderate, 1) }, 0, card);

        Assert.Equal(1.2, estimate.HoursLow, 5);  // 1.0 + 0.15 -> 1.15 -> 1.2
        Assert.Equal(2.4, estimate.HoursHigh, 5);
        Assert.Equal(12.00m, estimate.CostLow);
        Assert.Equal("EUR", estimate.Currency);
    }

    [Fact]
    public void Lines_AreSortedByHoursSoTheBiggestEffortComesFirst()
    {
        var estimate = Estimator.Calculate(new[]
        {
            new EstimateInput("small", "Small", Impact.Minor, 1),
            new EstimateInput("big", "Big", Impact.Critical, 20),
        }, 0, new RateCard());

        Assert.Equal(new[] { "big", "small" }, estimate.Lines.Select(line => line.Key));
    }

    [Fact]
    public void FromFindings_UsesTheRuleIdAsTheKey()
    {
        var inputs = Estimator.FromFindings(TestData.SampleScan().Findings).ToList();

        Assert.Contains(inputs, input => input.Key == "image-alt" && input.Instances == 3 && input.Impact == Impact.Critical);
    }
}
