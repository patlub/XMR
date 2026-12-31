using XMR.Core;
using Xunit;

namespace XMR.Core.Tests;

public class TradingRulesTests
{
    [Fact]
    public void BatchEligibility_AdvancesOnlyAfterBothFirstBatchSidesStopped()
    {
        var first = new HashSet<TradeSide> { TradeSide.Buy, TradeSide.Sell };
        var stopped = new HashSet<TradeSide> { TradeSide.Buy };
        var second = new HashSet<TradeSide>();

        Assert.Equal(0, TradingRules.EligibleBatch(TradeSide.Buy, first, stopped, second));
        stopped.Add(TradeSide.Sell);
        Assert.Equal(2, TradingRules.EligibleBatch(TradeSide.Buy, first, stopped, second));
        second.Add(TradeSide.Buy);
        Assert.Equal(0, TradingRules.EligibleBatch(TradeSide.Buy, first, stopped, second));
    }

    [Theory]
    [InlineData(1.1000, 1.0950, 0.0001, 1.5, 55)]
    [InlineData(1.1000, 1.0990, 0.0001, 1.5, 11.5)]
    public void StopDistancePips_AddsLargerOfProportionalOrMinimumBuffer(
        double entry, double invalidation, double pipSize, double buffer, double expected)
    {
        Assert.Equal(expected, TradingRules.StopDistancePips(entry, invalidation, pipSize, buffer), 6);
    }

    [Fact]
    public void Recover_UsesTradeLabelsAndOutcomesAndCountsOpenTradesOnce()
    {
        var history = new[]
        {
            new RecoveryTrade(1, TradeLabel.Trade(1, 1, TradeSide.Buy, 10, 80).ToString(), TradeSide.Buy,
                1.1000, 1.0990, false),
            new RecoveryTrade(2, TradeLabel.Trade(2, 1, TradeSide.Sell, 10, 80).ToString(), TradeSide.Sell,
                1.1000, 1.1010, false),
            new RecoveryTrade(3, TradeLabel.Trade(3, 2, TradeSide.Buy, 10, 60).ToString(), TradeSide.Buy,
                1.1000, 1.1001, true),
            // A duplicate history fragment for the same position must not inflate the daily count.
            new RecoveryTrade(1, TradeLabel.Trade(1, 1, TradeSide.Buy, 10, 80).ToString(), TradeSide.Buy,
                1.1000, 1.0990, false)
        };

        var state = HistoryRecovery.Recover(history, 0.0001);

        Assert.Equal(3, state.OpenedTrades);
        Assert.False(state.EntriesStopped);
        Assert.Contains(TradeSide.Buy, state.FirstBatchStoppedSides);
        Assert.Contains(TradeSide.Sell, state.FirstBatchStoppedSides);
        Assert.Contains(TradeSide.Buy, state.SecondBatchSides);
    }

    [Fact]
    public void Recover_StopsEntriesAfterTakeProfitOrAmbiguousClose()
    {
        var takeProfit = new RecoveryTrade(1, TradeLabel.Trade(1, 1, TradeSide.Buy, 10, 20).ToString(),
            TradeSide.Buy, 1.1, 1.102, false);
        var ambiguous = new RecoveryTrade(2, TradeLabel.Trade(2, 1, TradeSide.Sell, 10, 20).ToString(),
            TradeSide.Sell, 1.1, 1.1, false);

        Assert.True(HistoryRecovery.Recover(new[] { takeProfit }, 0.0001).EntriesStopped);
        Assert.True(HistoryRecovery.Recover(new[] { ambiguous }, 0.0001).EntriesStopped);
    }

    [Fact]
    public void TradeLabel_RoundTripsExistingTriggerAndTradeFormats()
    {
        var trigger = TradeLabel.Trigger(7, 12.5, 1.2345);
        var trade = TradeLabel.Trade(8, 2, TradeSide.Sell, 10.5, 63);

        Assert.Equal("7-trigger-12.5-1.2345-XMR", trigger.ToString());
        Assert.Equal("8-trade-2-Sell-10.5-63-XMR", trade.ToString());
        Assert.True(TradeLabel.TryParse(trigger.ToString(), out var parsedTrigger));
        Assert.True(TradeLabel.TryParse(trade.ToString(), out var parsedTrade));
        Assert.Equal(trigger.ToString(), parsedTrigger!.ToString());
        Assert.Equal(trade.ToString(), parsedTrade!.ToString());
        Assert.False(TradeLabel.TryParse("8-trade-bad-label-XMR", out _));
    }
}

