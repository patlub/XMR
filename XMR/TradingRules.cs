#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace XMR.Core
{
    public enum TradeOutcome { TakeProfit, StopLoss, Unclassified }
    public sealed record OpenTrade(TradeSide Side, DateTime EntryTime);

    public static class TradingRules
    {
        public const int MaxTradesPerDay = 4;
        public const int MaxOpenTrades = 2;

        public static bool CanOpenTrade(bool entriesStopped, int openedTrades, int openTrades) =>
            !entriesStopped && openedTrades < MaxTradesPerDay && openTrades < MaxOpenTrades;

        public static bool HasOpenTradeOnSideToday(IEnumerable<OpenTrade> openTrades, TradeSide side, DateTime today) =>
            openTrades.Any(trade => trade.Side == side && trade.EntryTime.Date == today.Date);

        public static int CountOpenTradesToday(IEnumerable<OpenTrade> openTrades, DateTime today) =>
            openTrades.Count(trade => trade.EntryTime.Date == today.Date);

        public static bool CanPromoteTrigger(TradeOutcome closeOutcome, bool entriesStopped, int openedTrades, int openTrades) =>
            closeOutcome == TradeOutcome.TakeProfit && CanOpenTrade(entriesStopped, openedTrades, openTrades);

        public static bool ShouldReplaceTrigger(TradeSide side, double proposedTakeProfit, double? existingTakeProfit)
        {
            if (!existingTakeProfit.HasValue) return false;
            return side == TradeSide.Buy
                ? proposedTakeProfit < existingTakeProfit.Value
                : proposedTakeProfit > existingTakeProfit.Value;
        }

        public static bool ShouldStopEntriesForDay(TradeOutcome closeOutcome) => closeOutcome != TradeOutcome.StopLoss;

        public static int EligibleBatch(TradeSide side, ISet<TradeSide> firstBatchSides,
            ISet<TradeSide> firstBatchStoppedSides, ISet<TradeSide> secondBatchSides)
        {
            if (!firstBatchSides.Contains(side)) return 1;
            if (firstBatchSides.Count == 2 && firstBatchStoppedSides.Count == 2 && !secondBatchSides.Contains(side)) return 2;
            return 0;
        }

        public static double StopDistancePips(double entryPrice, double invalidationPrice, double pipSize, double minimumBufferPips)
        {
            var distance = Math.Abs(entryPrice - invalidationPrice) / pipSize;
            return distance + Math.Max(distance * 0.1, minimumBufferPips);
        }

        public static TradeOutcome InferCloseOutcome(TradeSide side, double entryPrice, double closingPrice,
            double stopPips, double targetPips, double pipSize, double tolerancePips = 1.0)
        {
            if (stopPips <= 0 || targetPips <= 0 || pipSize <= 0) return TradeOutcome.Unclassified;
            var stopPrice = side == TradeSide.Buy ? entryPrice - stopPips * pipSize : entryPrice + stopPips * pipSize;
            var targetPrice = side == TradeSide.Buy ? entryPrice + targetPips * pipSize : entryPrice - targetPips * pipSize;
            var tolerance = tolerancePips * pipSize;
            var stopped = side == TradeSide.Buy ? closingPrice <= stopPrice + tolerance : closingPrice >= stopPrice - tolerance;
            var tookProfit = side == TradeSide.Buy ? closingPrice >= targetPrice - tolerance : closingPrice <= targetPrice + tolerance;
            if (stopped == tookProfit) return TradeOutcome.Unclassified;
            return stopped ? TradeOutcome.StopLoss : TradeOutcome.TakeProfit;
        }
    }

    public sealed record RecoveryTrade(int PositionId, string Label, TradeSide Side, double EntryPrice,
        double ClosingPrice, bool IsOpen);

    public sealed class RecoveredDayState
    {
        public int OpenedTrades { get; internal set; }
        public bool EntriesStopped { get; internal set; }
        public HashSet<TradeSide> FirstBatchSides { get; } = new();
        public HashSet<TradeSide> FirstBatchStoppedSides { get; } = new();
        public HashSet<TradeSide> SecondBatchSides { get; } = new();
        public List<string> UnclassifiedLabels { get; } = new();
    }

    public static class HistoryRecovery
    {
        public static RecoveredDayState Recover(IEnumerable<RecoveryTrade> trades, double pipSize, double tolerancePips = 1.0)
        {
            var state = new RecoveredDayState();
            var seen = new HashSet<int>();
            foreach (var trade in trades)
            {
                if (!seen.Add(trade.PositionId) || !TradeLabel.TryParse(trade.Label, out var label) ||
                    label!.Segment != TradeSegment.Trade || label.Batch is < 1 or > 2) continue;

                state.OpenedTrades++;
                (label.Batch == 1 ? state.FirstBatchSides : state.SecondBatchSides).Add(trade.Side);
                if (trade.IsOpen) continue;

                var outcome = TradingRules.InferCloseOutcome(trade.Side, trade.EntryPrice, trade.ClosingPrice,
                    label.StopPips!.Value, label.TargetPips!.Value, pipSize, tolerancePips);
                if (TradingRules.ShouldStopEntriesForDay(outcome))
                {
                    state.EntriesStopped = true;
                    if (outcome == TradeOutcome.Unclassified)
                        state.UnclassifiedLabels.Add(trade.Label);
                }
                else if (label.Batch == 1)
                    state.FirstBatchStoppedSides.Add(trade.Side);
            }
            return state;
        }
    }
}
