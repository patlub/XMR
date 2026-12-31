using System;
using System.Linq;
using System.Collections.Generic;
using cAlgo.API;
using XMR.Core;

namespace cAlgo.Robots
{
    internal sealed class TradingOrchestrator
    {
        private readonly Robot _robot;
        private readonly double _firstBatchRR, _secondBatchRR;
        private readonly double _tradeStopBufferMinPips, _triggerTpExtensionMinPips;
        private readonly TimeSpan _startTime;
        private readonly StrategyEngine _strategy;
        private readonly RiskManagementEngine _risk;
        private readonly ExecutionEngine _execution;
        private readonly PersistenceAnalyticsEngine _persistence;
        private readonly MonitoringReportingEngine _monitoring;
        private int _counter, _openedTrades;
        private bool _entriesStopped;
        private DateTime _stateDate;
        private readonly HashSet<TradeType> _firstBatchSides = new HashSet<TradeType>();
        private readonly HashSet<TradeType> _firstBatchStoppedSides = new HashSet<TradeType>();
        private readonly HashSet<TradeType> _secondBatchSides = new HashSet<TradeType>();

        public TradingOrchestrator(Robot robot, double accountSize, double risk, double firstBatchRR, double secondBatchRR,
            double tradeStopBufferMinPips, double triggerTpExtensionMinPips, TimeSpan startTime)
        {
            _robot = robot; _firstBatchRR = firstBatchRR; _secondBatchRR = secondBatchRR;
            _tradeStopBufferMinPips = tradeStopBufferMinPips; _triggerTpExtensionMinPips = triggerTpExtensionMinPips;
            _startTime = startTime;
            _strategy = new StrategyEngine(robot);
            _risk = new RiskManagementEngine(robot.Symbol, accountSize, risk);
            _execution = new ExecutionEngine(robot);
            _persistence = new PersistenceAnalyticsEngine(robot);
            _monitoring = new MonitoringReportingEngine(robot);
        }

        public void Start()
        {
            EnsureCurrentDay();
            RebuildTodayStateFromHistory();
            _robot.Positions.Closed += PositionClosed;
            _monitoring.Report("started");
        }
        public void Stop()
        {
            CloseTriggers();
            _robot.Positions.Closed -= PositionClosed;
            _monitoring.Report("stopped");
        }

        public void OnBar()
        {
            EnsureCurrentDay();
            InvalidateTriggers();
            if (_robot.Server.Time.TimeOfDay >= new TimeSpan(22, 59, 0) && _robot.Server.Time.TimeOfDay <= new TimeSpan(23, 1, 0))
            {
                CloseTriggers();
            }
            if (_entriesStopped || _robot.Server.Time.TimeOfDay <= _startTime || _robot.Server.Time.TimeOfDay >= new TimeSpan(23, 0, 0)) return;
            if (_strategy.TryGetReversal(out var direction, out var low, out var high)) OpenTrigger(direction, low, high);
        }

        private void OpenTrigger(TradeType side, double low, double high)
        {
            var old = _robot.Positions.FirstOrDefault(p => IsThisRobotPosition(p)
                && TryGetLabel(p.Label, out var label) && label!.Segment == TradeSegment.Trigger && p.TradeType == side);
            if (!CanTrigger(side)) return;
            double length = Pips(low, high);
            double extension = Math.Max(length * 0.25, _triggerTpExtensionMinPips) * _robot.Symbol.PipSize;
            double target = side == TradeType.Buy
                ? high + extension
                : low - extension;
            double entryQuote = side == TradeType.Buy ? _robot.Symbol.Ask : _robot.Symbol.Bid;
            double tp = Math.Max(0.5, Pips(entryQuote, target));
            double proposedTakeProfit = entryQuote
                + (side == TradeType.Buy ? 1 : -1) * tp * _robot.Symbol.PipSize;

            if (old != null)
            {
                if (!TradingRules.ShouldReplaceTrigger(ToTradeSide(side), proposedTakeProfit, old.TakeProfit)) return;
                if (!_execution.Close(old).IsSuccessful) return;
            }

            double invalidation = side == TradeType.Buy ? low : high;
            var result = _execution.Market(side, _risk.TriggerVolume(),
                TradeLabel.Trigger(_counter++, length, invalidation).ToString(), null, tp);
            _persistence.Record("trigger", result.IsSuccessful ? side + " trigger opened" : "order failed");
        }

        private void PositionClosed(PositionClosedEventArgs args)
        {
            EnsureCurrentDay();
            var p = args.Position;
            if (!IsThisRobotPosition(p)) return;
            // Closures from a prior calendar day must not change today's batch state.
            if (p.EntryTime.Date != _stateDate) return;
            if (!TryGetLabel(p.Label, out var tradeLabel)) return;
            if (tradeLabel!.Segment == TradeSegment.Trigger)
            {
                if (!TradingRules.CanPromoteTrigger(ToTradeOutcome(args.Reason), _entriesStopped,
                        _openedTrades, OpenRealTradesToday())) return;
                int batch = EligibleBatch(p.TradeType);
                if (batch == 0) return;
                double stopLevel = tradeLabel.InvalidationPrice!.Value;
                double entryPrice = p.TradeType == TradeType.Buy ? _robot.Symbol.Ask : _robot.Symbol.Bid;
                double stop = TradingRules.StopDistancePips(entryPrice, stopLevel, _robot.Symbol.PipSize, _tradeStopBufferMinPips);
                if (stop <= 0) return;
                double riskReward = batch == 1 ? _firstBatchRR : _secondBatchRR;
                double target = stop * riskReward;
                string orderLabel = TradeLabel.Trade(_counter++, batch, ToTradeSide(p.TradeType), stop, target)
                    .ToString();
                var result = _execution.Market(p.TradeType, _risk.PositionVolume(stop),
                    orderLabel, stop, target);
                if (result.IsSuccessful)
                {
                    _openedTrades++;
                    BatchSides(batch).Add(p.TradeType);
                }
                _persistence.Record("entry", result.IsSuccessful ? "trade " + _openedTrades + " opened" : "order failed");
                return;
            }
            if (tradeLabel.Segment != TradeSegment.Trade) return;
            var outcome = ToTradeOutcome(args.Reason);
            switch (outcome)
            {
                case TradeOutcome.TakeProfit:
                    _entriesStopped = true;
                    CloseTriggers();
                    _monitoring.Report("take profit reached; entries stopped for today");
                    break;
                case TradeOutcome.StopLoss:
                    if (tradeLabel.Batch == 1)
                    {
                        _firstBatchStoppedSides.Add(p.TradeType);
                        if (BatchOneCompleteAndStopped() && _openedTrades < 4) CloseTriggers();
                    }
                    _persistence.Record("stop loss", p.Label);
                    break;
                default:
                    PauseAfterUnclassifiedClose(p.Label);
                    break;
            }
        }

        private void InvalidateTriggers()
        {
            double close = _robot.Bars.ClosePrices.Last(1);
            foreach (var p in _robot.Positions.Where(p => IsThisRobotPosition(p)
                         && TryGetLabel(p.Label, out var label) && label!.Segment == TradeSegment.Trigger).ToArray())
            {
                if (!TryGetLabel(p.Label, out var label)) continue;
                double level = label!.InvalidationPrice!.Value;
                if ((p.TradeType == TradeType.Sell && close > level) || (p.TradeType == TradeType.Buy && close < level)) _execution.Close(p);
            }
        }
        private void CloseTriggers()
        {
            foreach (var p in _robot.Positions.Where(p => IsThisRobotPosition(p)
                         && TryGetLabel(p.Label, out var label) && label!.Segment == TradeSegment.Trigger).ToArray()) _execution.Close(p);
        }
        private bool CanTrigger(TradeType side)
        {
            if (!TradingRules.CanOpenTrade(_entriesStopped, _openedTrades, OpenRealTradesToday())) return false;
            var openTrades = _robot.Positions
                .Where(p => IsThisRobotPosition(p) && TryGetLabel(p.Label, out var label)
                    && label!.Segment == TradeSegment.Trade)
                .Select(p => new OpenTrade(ToTradeSide(p.TradeType), p.EntryTime));
            bool realPositionOnSide = TradingRules.HasOpenTradeOnSideToday(openTrades, ToTradeSide(side), _stateDate);
            return !realPositionOnSide && EligibleBatch(side) != 0;
        }

        private int EligibleBatch(TradeType side)
        {
            return TradingRules.EligibleBatch(ToTradeSide(side), ConvertSides(_firstBatchSides),
                ConvertSides(_firstBatchStoppedSides), ConvertSides(_secondBatchSides));
        }

        private bool BatchOneCompleteAndStopped() =>
            _firstBatchSides.Count == 2 && _firstBatchStoppedSides.Count == 2;

        private HashSet<TradeType> BatchSides(int batch) => batch == 1 ? _firstBatchSides : _secondBatchSides;

        private int OpenRealTradesToday() => TradingRules.CountOpenTradesToday(
            _robot.Positions
                .Where(p => IsThisRobotPosition(p) && TryGetLabel(p.Label, out var label)
                    && label!.Segment == TradeSegment.Trade)
                .Select(p => new OpenTrade(ToTradeSide(p.TradeType), p.EntryTime)),
            _stateDate);

        private void RebuildTodayStateFromHistory()
        {
            var openPositionIds = _robot.Positions
                .Where(p => IsThisRobotPosition(p) && TryGetLabel(p.Label, out var label)
                    && label!.Segment == TradeSegment.Trade && p.EntryTime.Date == _stateDate)
                .Select(p => p.Id)
                .ToHashSet();

            var historyGroups = _robot.History
                .Where(t => t.SymbolName == _robot.SymbolName && TryGetLabel(t.Label, out var label)
                    && label!.Segment == TradeSegment.Trade && t.EntryTime.Date == _stateDate)
                .GroupBy(t => t.PositionId);
            var recovered = new List<RecoveryTrade>();
            foreach (var group in historyGroups)
            {
                var records = group.OrderBy(t => t.ClosingTime).ToArray();
                var trade = records[records.Length - 1];
                recovered.Add(new RecoveryTrade(trade.PositionId, trade.Label, ToTradeSide(trade.TradeType),
                    trade.EntryPrice, trade.ClosingPrice, openPositionIds.Contains(trade.PositionId)));
            }

            var historyPositionIds = recovered.Select(t => t.PositionId).ToHashSet();
            foreach (var position in _robot.Positions.Where(p => IsThisRobotPosition(p)
                         && TryGetLabel(p.Label, out var label) && label!.Segment == TradeSegment.Trade && p.EntryTime.Date == _stateDate))
            {
                if (historyPositionIds.Add(position.Id))
                    recovered.Add(new RecoveryTrade(position.Id, position.Label, ToTradeSide(position.TradeType),
                        position.EntryPrice, position.EntryPrice, true));
            }

            var state = HistoryRecovery.Recover(recovered, _robot.Symbol.PipSize);
            _openedTrades = state.OpenedTrades;
            _entriesStopped = state.EntriesStopped;
            _firstBatchSides.Clear();
            _firstBatchStoppedSides.Clear();
            _secondBatchSides.Clear();
            foreach (var side in state.FirstBatchSides) _firstBatchSides.Add(ToTradeType(side));
            foreach (var side in state.FirstBatchStoppedSides) _firstBatchStoppedSides.Add(ToTradeType(side));
            foreach (var side in state.SecondBatchSides) _secondBatchSides.Add(ToTradeType(side));
            foreach (var label in state.UnclassifiedLabels)
                _monitoring.Report("unclassified trade close; entries paused for today: " + label);
            if (_entriesStopped || (BatchOneCompleteAndStopped() && _openedTrades < 4))
                CloseTriggers();
        }

        private void PauseAfterUnclassifiedClose(string label)
        {
            _entriesStopped = true;
            CloseTriggers();
            _monitoring.Report("unclassified trade close; entries paused for today: " + label);
        }

        private void EnsureCurrentDay()
        {
            DateTime today = _robot.Server.Time.Date;
            if (_stateDate == today) return;

            _stateDate = today;
            _openedTrades = 0;
            _entriesStopped = false;
            _firstBatchSides.Clear();
            _firstBatchStoppedSides.Clear();
            _secondBatchSides.Clear();

            foreach (var trigger in _robot.Positions
                         .Where(p => IsThisRobotPosition(p) && TryGetLabel(p.Label, out var label)
                             && label!.Segment == TradeSegment.Trigger && p.EntryTime.Date < today)
                         .ToArray())
                _execution.Close(trigger);
        }
        private bool IsThisRobotPosition(Position position) =>
            position.SymbolName == _robot.SymbolName && TryGetLabel(position.Label, out _);

        private static bool TryGetLabel(string label, out TradeLabel parsed) => TradeLabel.TryParse(label, out parsed);
        private static TradeSide ToTradeSide(TradeType side) => side == TradeType.Buy ? TradeSide.Buy : TradeSide.Sell;
        private static TradeType ToTradeType(TradeSide side) => side == TradeSide.Buy ? TradeType.Buy : TradeType.Sell;
        private static TradeOutcome ToTradeOutcome(PositionCloseReason reason) => reason == PositionCloseReason.TakeProfit
            ? TradeOutcome.TakeProfit
            : reason == PositionCloseReason.StopLoss ? TradeOutcome.StopLoss : TradeOutcome.Unclassified;
        private static HashSet<TradeSide> ConvertSides(IEnumerable<TradeType> sides) =>
            sides.Select(ToTradeSide).ToHashSet();
        private double Pips(double a, double b) => Math.Abs(a - b) / _robot.Symbol.PipSize;
    }
}


