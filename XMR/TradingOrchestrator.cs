using System;
using System.Globalization;
using System.Linq;
using cAlgo.API;

namespace cAlgo.Robots
{
    internal sealed class TradingOrchestrator
    {
        private const string RobotName = "XMR";
        private readonly Robot _robot;
        private readonly double _accountSize, _firstBatchRR, _secondBatchRR, _triggerTpMinimumPips;
        private readonly TimeSpan _startTime;
        private readonly StrategyEngine _strategy;
        private readonly RiskManagementEngine _risk;
        private readonly ExecutionEngine _execution;
        private readonly PersistenceAnalyticsEngine _persistence;
        private readonly MonitoringReportingEngine _monitoring;
        private int _counter, _openedTrades, _stopLossClosures;
        private bool _entriesStopped;

        public TradingOrchestrator(Robot robot, double accountSize, double risk, double firstBatchRR, double secondBatchRR, double triggerTpMinimumPips, TimeSpan startTime)
        {
            _robot = robot; _accountSize = accountSize; _firstBatchRR = firstBatchRR; _secondBatchRR = secondBatchRR;
            _triggerTpMinimumPips = triggerTpMinimumPips; _startTime = startTime;
            _strategy = new StrategyEngine(robot);
            _risk = new RiskManagementEngine(robot.Symbol, accountSize, risk);
            _execution = new ExecutionEngine(robot, RobotName);
            _persistence = new PersistenceAnalyticsEngine(robot);
            _monitoring = new MonitoringReportingEngine(robot);
        }

        public void Start() { _robot.Positions.Closed += PositionClosed; _monitoring.Report("started"); }
        public void Stop() { _robot.Positions.Closed -= PositionClosed; _monitoring.Report("stopped"); }

        public void OnBar()
        {
            InvalidateTriggers();
            if (_robot.Server.Time.TimeOfDay >= new TimeSpan(22, 59, 0) && _robot.Server.Time.TimeOfDay <= new TimeSpan(23, 1, 0))
            {
                _openedTrades = _stopLossClosures = 0;
                _entriesStopped = false;
                CloseTriggers();
            }
            if (_entriesStopped || _robot.Server.Time.TimeOfDay <= _startTime || _robot.Server.Time.TimeOfDay >= new TimeSpan(23, 0, 0)) return;
            if (_strategy.TryGetReversal(out var direction, out var low, out var high)) OpenTrigger(direction, low, high);
        }

        private void OpenTrigger(TradeType side, double low, double high)
        {
            if (!CanTrigger(side)) return;
            var old = _robot.Positions.FirstOrDefault(p => Owned(p.Label) && Segment(p.Label) == "trigger" && p.TradeType == side);
            if (old != null) _execution.Close(old);
            double length = Pips(low, high);
            double minimumEdgeDistance = _triggerTpMinimumPips * _robot.Symbol.PipSize;
            double target = side == TradeType.Buy
                ? Math.Max(high + length * _robot.Symbol.PipSize, low + minimumEdgeDistance)
                : Math.Min(low - length * _robot.Symbol.PipSize, high - minimumEdgeDistance);
            target += side == TradeType.Buy ? _robot.Symbol.PipSize : -_robot.Symbol.PipSize;
            double tp = Math.Max(0.5, Pips(side == TradeType.Buy ? _robot.Symbol.Ask : _robot.Symbol.Bid, target));
            double invalidation = side == TradeType.Buy ? low : high;
            var result = _execution.Market(side, _risk.TriggerVolume(), string.Format(CultureInfo.InvariantCulture,
                "{0}-trigger-{1}-{2}", _counter++, length, invalidation), null, tp);
            _persistence.Record("trigger", result.IsSuccessful ? side + " trigger opened" : "order failed");
        }

        private void PositionClosed(PositionClosedEventArgs args)
        {
            var p = args.Position;
            if (!Owned(p.Label)) return;
            if (Segment(p.Label) == "trigger")
            {
                if (args.Reason != PositionCloseReason.TakeProfit || _entriesStopped || _openedTrades >= 4 || OpenRealTrades() >= 2) return;
                string[] triggerLabel = p.Label.Split('-');
                double stopLevel = double.Parse(triggerLabel[3], CultureInfo.InvariantCulture);
                double entryPrice = p.TradeType == TradeType.Buy ? _robot.Symbol.Ask : _robot.Symbol.Bid;
                double stop = Pips(entryPrice, stopLevel) + 1;
                if (stop <= 0) return;
                int tradeNumber = _openedTrades + 1;
                double riskReward = tradeNumber <= 2 ? _firstBatchRR : _secondBatchRR;
                var result = _execution.Market(p.TradeType, _risk.PositionVolume(stop), "trade-" + (++_openedTrades), stop, stop * riskReward);
                _persistence.Record("entry", result.IsSuccessful ? "trade " + _openedTrades + " opened" : "order failed");
                if (!result.IsSuccessful) _openedTrades--;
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
                _stopLossClosures++;
                _persistence.Record("stop loss", p.Label);
                if (_stopLossClosures == 2 && _openedTrades < 4) CloseTriggers();
            }
        }

        private void InvalidateTriggers()
        {
            double close = _robot.Bars.ClosePrices.Last(1);
            foreach (var p in _robot.Positions.Where(p => Owned(p.Label) && Segment(p.Label) == "trigger").ToArray())
            {
                double level = double.Parse(p.Label.Split('-')[3], CultureInfo.InvariantCulture);
                if ((p.TradeType == TradeType.Sell && close > level) || (p.TradeType == TradeType.Buy && close < level)) _execution.Close(p);
            }
        }
        private void CloseTriggers()
        {
            foreach (var p in _robot.Positions.Where(p => Owned(p.Label) && Segment(p.Label) == "trigger").ToArray()) _execution.Close(p);
        }
        private bool CanTrigger(TradeType side)
        {
            if (_entriesStopped || _openedTrades >= 4 || OpenRealTrades() >= 2) return false;
            bool sideOpenOrTriggered = _robot.Positions.Any(p => Owned(p.Label) && p.TradeType == side);
            if (sideOpenOrTriggered) return false;
            // Batch 1 starts with both directions. Batch 2 begins only after both initial trades hit SL.
            return _openedTrades < 2 || _stopLossClosures >= 2;
        }
        private int OpenRealTrades() => _robot.Positions.Count(p => Owned(p.Label) && Segment(p.Label) == "trade" && p.EntryTime.Date == _robot.Server.Time.Date);
        private static string Segment(string label) => label.Split('-')[1];
        private static bool Owned(string label) => label.EndsWith("-" + RobotName, StringComparison.Ordinal);
        private double Pips(double a, double b) => Math.Abs(a - b) / _robot.Symbol.PipSize;
    }
}
