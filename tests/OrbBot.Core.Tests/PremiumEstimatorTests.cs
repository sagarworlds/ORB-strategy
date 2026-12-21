using OrbBot.Core.Domain;
using OrbBot.Core.Engines;

namespace OrbBot.Core.Tests;

/// <summary>Spec section 10, test 25.</summary>
public sealed class PremiumEstimatorTests
{
    [Fact]
    public void Test25_LTP_182_50_delta_0_65_gives_143_50_at_the_stop_and_221_50_at_T1()
    {
        PremiumEstimates estimates = PremiumEstimator.ForSignal(Fx.UpSignal(), optionLtp: 182.50m, providerDelta: null, defaultDelta: 0.65m);

        Assert.Equal(143.50m, estimates.AtStop);
        Assert.Equal(221.50m, estimates.AtTargets[0]);
        Assert.Equal(0.65m, estimates.Delta);
        Assert.True(estimates.DeltaIsDefault);
    }

    [Fact]
    public void Test25_the_providers_delta_wins_over_the_default()
    {
        PremiumEstimates estimates = PremiumEstimator.ForSignal(Fx.UpSignal(), 182.50m, providerDelta: 0.70m, defaultDelta: 0.65m);

        Assert.False(estimates.DeltaIsDefault);
        Assert.Equal(182.50m - 42m, estimates.AtStop);
        Assert.Equal(182.50m + 42m, estimates.AtTargets[0]);
    }

    [Fact]
    public void A_put_uses_the_absolute_delta_and_gains_as_the_index_falls()
    {
        PremiumEstimates estimates = PremiumEstimator.ForSignal(Fx.DownSignal(), 190m, providerDelta: -0.60m, defaultDelta: 0.65m);

        Assert.Equal(0.60m, estimates.Delta);
        Assert.Equal(190m - 36m, estimates.AtStop);          // index up 60 at the stop
        Assert.Equal(190m + 36m, estimates.AtTargets[0]);    // index down 60 at T1
    }

    [Fact]
    public void An_estimate_never_goes_below_zero()
    {
        Assert.Equal(0m, PremiumEstimator.EstimateAt(Direction.Upside, 20m, 0.65m, 25_900m, 25_000m));
    }

    [Fact]
    public void Every_target_gets_an_estimate()
    {
        PremiumEstimates estimates = PremiumEstimator.ForSignal(Fx.UpSignal(), 182.50m, null, 0.65m);

        Assert.Equal([221.50m, 260.50m, 299.50m], estimates.AtTargets);
    }
}
