using XMR.Core;
using Xunit;

namespace XMR.Core.Tests;

public class TradingRulesTests
{
    [Theory]
    [InlineData(false, 3, 1, true)]
    [InlineData(false, 3, 2, false)]
    [InlineData(false, 4, 0, false)]
    [InlineData(false, 2, 2, false)]
    [InlineData(true, 0, 0, false)]
    public void CanOpenTrade_EnforcesDailyAndConcurrentCaps(bool stopped, int opened, int open, bool expected)
    {
        Assert.Equal(expected, TradingRules.CanOpenTrade(stopped, opened, open));
    }

    [Fact]
    public void SameSidePositionFromYesterday_DoesNotBlockToday()
    {
        var yesterdaySell = new OpenTrade(TradeSide.Sell, new DateTime(2026, 12, 30, 22, 0, 0));
        var today = new DateTime(2026, 12, 31, 9, 15, 0);

        Assert.False(TradingRules.HasOpenTradeOnSideToday(new[] { yesterdaySell }, TradeSide.Sell, today));
        Assert.True(TradingRules.HasOpenTradeOnSideToday(
            new[] { yesterdaySell, new OpenTrade(TradeSide.Sell, today) }, TradeSide.Sell, today));
        Assert.False(TradingRules.HasOpenTradeOnSideToday(new[] { yesterdaySell }, TradeSide.Buy, today));
    }

    [Fact]
    public void OpenTradeCap_CountsOnlyPositionsOpenedToday()
    {
        var yesterday = new DateTime(2026, 12, 30, 22, 0, 0);
        var today = new DateTime(2026, 12, 31, 9, 15, 0);
        var positions = new[]
        {
            new OpenTrade(TradeSide.Buy, yesterday),
            new OpenTrade(TradeSide.Sell, yesterday),
            new OpenTrade(TradeSide.Buy, today),
            new OpenTrade(TradeSide.Sell, today)
        };

        Assert.Equal(2, TradingRules.CountOpenTradesToday(positions, today));
        Assert.False(TradingRules.CanOpenTrade(false, 2, TradingRules.CountOpenTradesToday(positions, today)));
    }

    [Theory]
    [InlineData(TradeOutcome.TakeProfit, false, 3, 1, true)]
    [InlineData(TradeOutcome.StopLoss, false, 3, 1, false)]
    [InlineData(TradeOutcome.TakeProfit, true, 0, 0, false)]
    [InlineData(TradeOutcome.TakeProfit, false, 4, 0, false)]
    [InlineData(TradeOutcome.TakeProfit, false, 1, 2, false)]
    public void CanPromoteTrigger_RequiresTakeProfitAndAvailableCapacity(
        TradeOutcome outcome, bool stopped, int opened, int open, bool expected)
    {
        Assert.Equal(expected, TradingRules.CanPromoteTrigger(outcome, stopped, opened, open));
    }

    [Theory]
    [InlineData(TradeSide.Buy, 1.09, 1.10, true)]
    [InlineData(TradeSide.Buy, 1.11, 1.10, false)]
    [InlineData(TradeSide.Sell, 1.11, 1.10, true)]
    [InlineData(TradeSide.Sell, 1.09, 1.10, false)]
    public void TriggerReplacement_ReplacesOnlyWhenNewTargetIsCloser(
        TradeSide side, double proposed, double current, bool expected)
    {
        Assert.Equal(expected, TradingRules.ShouldReplaceTrigger(side, proposed, current));
    }

    [Fact]
    public void TriggerReplacement_RequiresAnExistingTakeProfit() =>
        Assert.False(TradingRules.ShouldReplaceTrigger(TradeSide.Buy, 1.0, null));

    [Theory]
    [InlineData(TradeSide.Buy, 1.1)]
    [InlineData(TradeSide.Sell, 1.1)]
    public void TriggerReplacement_DoesNotReplaceForEqualTarget(TradeSide side, double target) =>
        Assert.False(TradingRules.ShouldReplaceTrigger(side, target, target));

    [Theory]
    [InlineData(TradeOutcome.TakeProfit, true)]
    [InlineData(TradeOutcome.StopLoss, false)]
    [InlineData(TradeOutcome.Unclassified, true)]
    public void DayStopRule_StopsAfterProfitAndUnclassifiedClose(TradeOutcome outcome, bool expected) =>
        Assert.Equal(expected, TradingRules.ShouldStopEntriesForDay(outcome));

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


