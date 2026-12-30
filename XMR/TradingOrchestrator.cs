using System;
using System.Globalization;
using System.Linq;
using System.Collections.Generic;
using cAlgo.API;

namespace cAlgo.Robots
{
    internal sealed class TradingOrchestrator
    {
        private const string RobotName = "XMR";
        private const double HistoricalPriceTolerancePips = 1.0;
        private readonly Robot _robot;
        private readonly double _accountSize, _firstBatchRR, _secondBatchRR;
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
            _robot = robot; _accountSize = accountSize; _firstBatchRR = firstBatchRR; _secondBatchRR = secondBatchRR;
            _tradeStopBufferMinPips = tradeStopBufferMinPips; _triggerTpExtensionMinPips = triggerTpExtensionMinPips;
            _startTime = startTime;
            _strategy = new StrategyEngine(robot);
            _risk = new RiskManagementEngine(robot.Symbol, accountSize, risk);
            _execution = new ExecutionEngine(robot, RobotName);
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
                && Segment(p.Label) == "trigger" && p.TradeType == side);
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
                if (!old.TakeProfit.HasValue) return;
                bool improvesTarget = side == TradeType.Buy
                    ? proposedTakeProfit < old.TakeProfit.Value
                    : proposedTakeProfit > old.TakeProfit.Value;
                if (!improvesTarget) return;
                if (!_execution.Close(old).IsSuccessful) return;
            }

            double invalidation = side == TradeType.Buy ? low : high;
            var result = _execution.Market(side, _risk.TriggerVolume(), string.Format(CultureInfo.InvariantCulture,
                "{0}-trigger-{1}-{2}", _counter++, length, invalidation), null, tp);
            _persistence.Record("trigger", result.IsSuccessful ? side + " trigger opened" : "order failed");
        }

        private void PositionClosed(PositionClosedEventArgs args)
        {
            EnsureCurrentDay();
            var p = args.Position;
            if (!IsThisRobotPosition(p)) return;
            // Closures from a prior calendar day must not change today's batch state.
            if (p.EntryTime.Date != _stateDate) return;
            if (Segment(p.Label) == "trigger")
            {
                if (args.Reason != PositionCloseReason.TakeProfit || _entriesStopped || _openedTrades >= 4 || OpenRealTrades() >= 2) return;
                int batch = EligibleBatch(p.TradeType);
                if (batch == 0) return;
                string[] triggerLabel = p.Label.Split('-');
                double stopLevel = double.Parse(triggerLabel[3], CultureInfo.InvariantCulture);
                double entryPrice = p.TradeType == TradeType.Buy ? _robot.Symbol.Ask : _robot.Symbol.Bid;
                double stopDistance = Pips(entryPrice, stopLevel);
                double stopBuffer = Math.Max(stopDistance * 0.1, _tradeStopBufferMinPips);
                double stop = stopDistance + stopBuffer;
                if (stop <= 0) return;
                double riskReward = batch == 1 ? _firstBatchRR : _secondBatchRR;
                double target = stop * riskReward;
                string tradeLabel = string.Format(CultureInfo.InvariantCulture,
                    "{0}-trade-{1}-{2}-{3}-{4}", _counter++, batch, p.TradeType, Fmt(stop), Fmt(target));
                var result = _execution.Market(p.TradeType, _risk.PositionVolume(stop),
                    tradeLabel, stop, target);
                if (result.IsSuccessful)
                {
                    _openedTrades++;
                    BatchSides(batch).Add(p.TradeType);
                }
                _persistence.Record("entry", result.IsSuccessful ? "trade " + _openedTrades + " opened" : "order failed");
                return;
            }
            if (Segment(p.Label) != "trade") return;
            if (args.Reason == PositionCloseReason.TakeProfit)
            {
                _entriesStopped = true;
                CloseTriggers();
                _monitoring.Report("take profit reached; entries stopped for today");
            }
            else if (args.Reason == PositionCloseReason.StopLoss)
            {
                if (TradeBatch(p.Label) == 1)
                {
                    _firstBatchStoppedSides.Add(p.TradeType);
                    if (BatchOneCompleteAndStopped() && _openedTrades < 4) CloseTriggers();
                }
                _persistence.Record("stop loss", p.Label);
            }
            else
            {
                PauseAfterUnclassifiedClose(p.Label);
            }
        }

        private void InvalidateTriggers()
        {
            double close = _robot.Bars.ClosePrices.Last(1);
            foreach (var p in _robot.Positions.Where(p => IsThisRobotPosition(p) && Segment(p.Label) == "trigger").ToArray())
            {
                double level = double.Parse(p.Label.Split('-')[3], CultureInfo.InvariantCulture);
                if ((p.TradeType == TradeType.Sell && close > level) || (p.TradeType == TradeType.Buy && close < level)) _execution.Close(p);
            }
        }
        private void CloseTriggers()
        {
            foreach (var p in _robot.Positions.Where(p => IsThisRobotPosition(p) && Segment(p.Label) == "trigger").ToArray()) _execution.Close(p);
        }
        private bool CanTrigger(TradeType side)
        {
            if (_entriesStopped || _openedTrades >= 4 || OpenRealTrades() >= 2) return false;
            bool realPositionOnSide = _robot.Positions.Any(p => IsThisRobotPosition(p)
                && Segment(p.Label) == "trade" && p.TradeType == side);
            return !realPositionOnSide && EligibleBatch(side) != 0;
        }

        private int EligibleBatch(TradeType side)
        {
            if (!_firstBatchSides.Contains(side)) return 1;
            if (_firstBatchSides.Count == 2 && _firstBatchStoppedSides.Count == 2 && !_secondBatchSides.Contains(side)) return 2;
            return 0;
        }

        private bool BatchOneCompleteAndStopped() =>
            _firstBatchSides.Count == 2 && _firstBatchStoppedSides.Count == 2;

        private HashSet<TradeType> BatchSides(int batch) => batch == 1 ? _firstBatchSides : _secondBatchSides;

        private int OpenRealTrades() => _robot.Positions.Count(p => IsThisRobotPosition(p) && Segment(p.Label) == "trade");

        private void RebuildTodayStateFromHistory()
        {
            var seenPositionIds = new HashSet<int>();
            var openPositionIds = _robot.Positions
                .Where(p => IsThisRobotPosition(p) && Segment(p.Label) == "trade" && p.EntryTime.Date == _stateDate)
                .Select(p => p.Id)
                .ToHashSet();

            var historyGroups = _robot.History
                .Where(t => t.SymbolName == _robot.SymbolName && Owned(t.Label)
                    && Segment(t.Label) == "trade" && t.EntryTime.Date == _stateDate)
                .GroupBy(t => t.PositionId);

            foreach (var group in historyGroups)
            {
                int positionId = group.Key;
                var records = group.OrderBy(t => t.ClosingTime).ToArray();
                var trade = records[records.Length - 1];
                if (!seenPositionIds.Add(positionId)) continue;
                if (!AddRecoveredTrade(trade.Label, trade.TradeType)) continue;

                // Partial closes produce multiple history records; an open position has no final outcome yet.
                if (openPositionIds.Contains(positionId)) continue;

                var outcome = InferCloseReason(trade);
                if (outcome == PositionCloseReason.TakeProfit)
                {
                    _entriesStopped = true;
                }
                else if (outcome == PositionCloseReason.StopLoss && TradeBatch(trade.Label) == 1)
                {
                    _firstBatchStoppedSides.Add(trade.TradeType);
                }
                else if (outcome == null)
                {
                    PauseAfterUnclassifiedClose(trade.Label);
                }
            }

            foreach (var position in _robot.Positions.Where(p => IsThisRobotPosition(p)
                         && Segment(p.Label) == "trade" && p.EntryTime.Date == _stateDate))
            {
                if (seenPositionIds.Add(position.Id))
                    AddRecoveredTrade(position.Label, position.TradeType);
            }

            if (_entriesStopped || (BatchOneCompleteAndStopped() && _openedTrades < 4))
                CloseTriggers();
        }

        private bool AddRecoveredTrade(string label, TradeType side)
        {
            int batch = TradeBatch(label);
            if (batch < 1 || batch > 2) return false;

            _openedTrades++;
            BatchSides(batch).Add(side);
            return true;
        }

        private PositionCloseReason? InferCloseReason(HistoricalTrade trade)
        {
            string[] parts = trade.Label.Split('-');
            if (parts.Length < 7
                || !double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out double stopPips)
                || !double.TryParse(parts[5], NumberStyles.Float, CultureInfo.InvariantCulture, out double targetPips)
                || stopPips <= 0 || targetPips <= 0)
                return null;

            double stopPrice = trade.TradeType == TradeType.Buy
                ? trade.EntryPrice - stopPips * _robot.Symbol.PipSize
                : trade.EntryPrice + stopPips * _robot.Symbol.PipSize;
            double targetPrice = trade.TradeType == TradeType.Buy
                ? trade.EntryPrice + targetPips * _robot.Symbol.PipSize
                : trade.EntryPrice - targetPips * _robot.Symbol.PipSize;
            double tolerance = HistoricalPriceTolerancePips * _robot.Symbol.PipSize;

            bool stopped = trade.TradeType == TradeType.Buy
                ? trade.ClosingPrice <= stopPrice + tolerance
                : trade.ClosingPrice >= stopPrice - tolerance;
            bool tookProfit = trade.TradeType == TradeType.Buy
                ? trade.ClosingPrice >= targetPrice - tolerance
                : trade.ClosingPrice <= targetPrice + tolerance;

            if (stopped == tookProfit) return null;
            return stopped ? PositionCloseReason.StopLoss : PositionCloseReason.TakeProfit;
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
                         .Where(p => IsThisRobotPosition(p) && Segment(p.Label) == "trigger" && p.EntryTime.Date < today)
                         .ToArray())
                _execution.Close(trigger);
        }
        private static string Segment(string label)
        {
            string[] parts = label.Split('-');
            return parts.Length > 1 ? parts[1] : string.Empty;
        }

        private static int TradeBatch(string label)
        {
            string[] parts = label.Split('-');
            if (parts.Length > 2 && parts[1] == "trade" && int.TryParse(parts[2], out int batch))
                return batch;
            return 0;
        }
        private string Fmt(double value) => value.ToString(CultureInfo.InvariantCulture);
        private bool IsThisRobotPosition(Position position) =>
            position.SymbolName == _robot.SymbolName && Owned(position.Label);

        private static bool Owned(string label) => label.EndsWith("-" + RobotName, StringComparison.Ordinal);
        private double Pips(double a, double b) => Math.Abs(a - b) / _robot.Symbol.PipSize;
    }
}
