using System;
using System.Globalization;
using System.Linq;
using cAlgo.API;

namespace cAlgo.Robots
{
    public enum DayDirectionType
    {
        Buy,
        Sell
    }

    [Robot(AccessRights = AccessRights.None, TimeZone = TimeZones.EAfricaStandardTime)]
    public class XMR : Robot
    {
        private const string RobotName = "XMR";
        private const int MaxMainPerDay = 3;
        private const int MaxMinorPerDay = 3;

        private int _counter;
        private int _mainCount;
        private int _minorCount;
        private bool EntriesStopped;
        private bool _minorStopped;

        private double OpeningBalance;
        private TimeSpan _orderStartTime;
        private TimeSpan _orderEndTime;

        [Parameter("Direction", DefaultValue = DayDirectionType.Sell)]
        public DayDirectionType DayDirection { get; set; }

        [Parameter("EBS", DefaultValue = false)]
        public bool EBS { get; set; }

        [Parameter("EBS Multiplier 1", DefaultValue = 1, MinValue = 0.01, Group = "EBS")]
        public double EbsMultiplier1 { get; set; }

        [Parameter("EBS Multiplier 2", DefaultValue = 3, MinValue = 0.01, Group = "EBS")]
        public double EbsMultiplier2 { get; set; }

        [Parameter("EBS Multiplier 3", DefaultValue = 5, MinValue = 0.01, Group = "EBS")]
        public double EbsMultiplier3 { get; set; }

        [Parameter("Account Size", DefaultValue = 100000)]
        public double AccountSize { get; set; }

        [Parameter("Risk(%)", DefaultValue = 1, Group = "", MinValue = 0.01)]
        public double PercentRisk { get; set; }

        [Parameter("MainRR", DefaultValue = 8)]
        public double MainRR { get; set; }

        [Parameter("MinorRR", DefaultValue = 6)]
        public double MinorRR { get; set; }

        [Parameter("Start hour", DefaultValue = 9, MaxValue = 23, MinValue = 00)]
        public int StartHour { get; set; }

        [Parameter("Start minute", DefaultValue = 15, MaxValue = 59, MinValue = 00)]
        public int StartMinute { get; set; }

        protected override void OnStart()
        {
            OpeningBalance = Account.Balance;
            _orderStartTime = OrderStartTime();
            _orderEndTime = OrderEndTime();
            Positions.Closed += PositionsOnClosed;
        }

        private void PositionsOnClosed(PositionClosedEventArgs args)
        {
            if (!IsOwnedByRobot(args.Position.Label))
                return;

            string segment = args.Position.Label.Split('-')[1];

            // a take profit ends the day for that kind
            if (args.Reason == PositionCloseReason.TakeProfit)
            {
                if (segment == "main")
                {
                    // main TP: stop all triggers and entries until the next day
                    EntriesStopped = true;
                    CloseOrders();
                    return;
                }

                if (segment == "minor")
                {
                    // minor TP: stop minor triggers and entries until the next day
                    _minorStopped = true;
                    CloseOrders(isMain: false);
                    return;
                }
            }

            if (segment != "trigger") return;
            if (args.Reason != PositionCloseReason.TakeProfit) return;

            string pfx = args.Position.Label.Split('-')[0];
            double barLength = double.Parse(
                args.Position.Label.Split('-')[2],
                CultureInfo.InvariantCulture);

            TradeType direction = args.Position.TradeType;
            bool isMain = (direction == TradeType.Buy && DayDirection == DayDirectionType.Buy)
                          || (direction == TradeType.Sell && DayDirection == DayDirectionType.Sell);

            string kind = isMain ? "main" : "minor";

            // stopped for the day after a take profit
            if (EntriesStopped) return;
            if (!isMain && _minorStopped) return;

            // daily cap
            if (isMain && _mainCount >= MaxMainPerDay) return;
            if (!isMain && _minorCount >= MaxMinorPerDay) return;

            // only one open at a time per kind, from today
            if (OpenToday(kind) >= 1) return;

            // 0.5 bar to reach entry + 1 bar + 0.2 bar beyond the candle = 1.7 bar
            double stopInPips = barLength * 1.7;

            double riskMultiplier = 1;
            if (isMain && EBS)
                riskMultiplier = _mainCount == 0 ? EbsMultiplier1
                               : _mainCount == 1 ? EbsMultiplier2
                               : EbsMultiplier3;

            double positionVolume = GetVolume(PercentRisk * riskMultiplier, AccountSize, stopInPips);
            double riskToReward = isMain ? MainRR : MinorRR;

            TradeResult result = direction == TradeType.Buy
                ? LongPosition(riskToReward, $"{pfx}-{kind}", stopInPips, positionVolume)
                : ShortPosition(riskToReward, $"{pfx}-{kind}", stopInPips, positionVolume);

            if (result.IsSuccessful)
            {
                if (isMain) _mainCount++;
                else _minorCount++;
            }
        }

        protected override void OnBar()
        {
            InvalidateTriggers();

            if (IsCloseOfDay())
            {
                OpeningBalance = Account.Balance;
                _mainCount = 0;
                _minorCount = 0;
                _minorStopped = false;
                CloseOrders();
                ResumeEntries();
            }

            if (EntriesStopped) return;

            double high = Bars.HighPrices.Last(1);
            double low = Bars.LowPrices.Last(1);

            bool bull = Bars.ClosePrices.Last(1) > Bars.OpenPrices.Last(1);
            bool bear = Bars.ClosePrices.Last(1) < Bars.OpenPrices.Last(1);

            bool previousBull = Bars.ClosePrices.Last(2) > Bars.OpenPrices.Last(2);
            bool previousBear = Bars.ClosePrices.Last(2) < Bars.OpenPrices.Last(2);

            if (previousBull && bear)
            {
                BearOrder(low, high);
            }
            else if (previousBear && bull)
            {
                BullOrder(low, high);
            }
        }

        void BullOrder(double low, double high)
        {
            if (EntriesStopped) return;
            if (Server.Time.TimeOfDay <= _orderStartTime
                || Server.Time.TimeOfDay >= _orderEndTime) return;

            if (!CanOpenTrigger(TradeType.Buy)) return;

            // Close any existing buy trigger
            var existingTrigger = Positions.FirstOrDefault(p =>
                IsOwnedByRobot(p.Label) &&
                p.Label.Split('-')[1] == "trigger" &&
                p.TradeType == TradeType.Buy);
            if (existingTrigger != null)
                ClosePosition(existingTrigger);

            double barLength = LengthInPips(low, high);
            double targetLevel = high + (barLength / 2) * Symbol.PipSize;
            double tpInPips = LengthInPips(Symbol.Ask, targetLevel);
            tpInPips = tpInPips < 0.5 ? 0.5 : tpInPips;

            // label stores barLength (pips) and the invalidation level (green low)
            ExecuteMarketOrder(TradeType.Buy, SymbolName,
                Symbol.NormalizeVolumeInUnits(Symbol.VolumeInUnitsMin, RoundingMode.Down),
                $"{_counter}-trigger-{Fmt(barLength)}-{Fmt(low)}-{RobotName}",
                null, tpInPips);

            _counter++;
        }

        void BearOrder(double low, double high)
        {
            if (EntriesStopped) return;
            if (Server.Time.TimeOfDay <= _orderStartTime
                || Server.Time.TimeOfDay >= _orderEndTime) return;

            if (!CanOpenTrigger(TradeType.Sell)) return;

            // Close any existing sell trigger
            var existingTrigger = Positions.FirstOrDefault(p =>
                IsOwnedByRobot(p.Label) &&
                p.Label.Split('-')[1] == "trigger" &&
                p.TradeType == TradeType.Sell);
            if (existingTrigger != null)
                ClosePosition(existingTrigger);

            double barLength = LengthInPips(low, high);
            double targetLevel = low - (barLength / 2) * Symbol.PipSize;
            double tpInPips = LengthInPips(Symbol.Bid, targetLevel);
            tpInPips = tpInPips < 0.5 ? 0.5 : tpInPips;

            // label stores barLength (pips) and the invalidation level (red high)
            ExecuteMarketOrder(TradeType.Sell, SymbolName,
                Symbol.NormalizeVolumeInUnits(Symbol.VolumeInUnitsMin, RoundingMode.Down),
                $"{_counter}-trigger-{Fmt(barLength)}-{Fmt(high)}-{RobotName}",
                null, tpInPips);

            _counter++;
        }

        // Discard a trigger when price closes beyond the signal candle before entry
        private void InvalidateTriggers()
        {
            double barClose = Bars.ClosePrices.Last(1);

            foreach (var position in Positions)
            {
                if (!IsOwnedByRobot(position.Label)) continue;
                if (position.Label.Split('-')[1] != "trigger") continue;

                double referenceLevel = double.Parse(
                    position.Label.Split('-')[3],
                    CultureInfo.InvariantCulture);

                if (position.TradeType == TradeType.Sell && barClose > referenceLevel)
                    ClosePosition(position);
                else if (position.TradeType == TradeType.Buy && barClose < referenceLevel)
                    ClosePosition(position);
            }
        }

        private void CloseOrders()
        {
            foreach (Position position in Positions)
            {
                if (IsOwnedByRobot(position.Label) && position.Label.Split('-')[1] == "trigger")
                    ClosePosition(position);
            }
        }

        // close only the triggers of one kind (main or minor)
        private void CloseOrders(bool isMain)
        {
            foreach (Position position in Positions)
            {
                if (IsOwnedByRobot(position.Label)
                    && position.Label.Split('-')[1] == "trigger"
                    && IsMainDirection(position.TradeType) == isMain)
                    ClosePosition(position);
            }
        }

        private bool IsMainDirection(TradeType direction)
        {
            return (direction == TradeType.Buy && DayDirection == DayDirectionType.Buy)
                   || (direction == TradeType.Sell && DayDirection == DayDirectionType.Sell);
        }

        // no new trigger when stopped for the day or a position that way is open
        private bool CanOpenTrigger(TradeType direction)
        {
            bool isMain = IsMainDirection(direction);

            if (EntriesStopped) return false;
            if (!isMain && _minorStopped) return false;

            bool positionOpen = Positions.Any(p =>
                IsOwnedByRobot(p.Label) &&
                p.Label.Split('-')[1] != "trigger" &&
                p.TradeType == direction);

            return !positionOpen;
        }

        // open positions of a kind ("main" or "minor") opened today
        private int OpenToday(string kind)
        {
            return Positions.Count(
                position => position.Label.Split('-')[1] == kind
                            && position.EntryTime.Date == Server.Time.Date
                            && IsOwnedByRobot(position.Label));
        }

        private string Fmt(double value) => value.ToString(CultureInfo.InvariantCulture);

        private double LengthInPips(double PriceA, double PriceB)
        {
            return Math.Abs(PriceA - PriceB) / Symbol.PipSize;
        }

        private TradeResult ShortPosition(double RiskToReward, string Label, double StopInPips,
            double vol, double? takeProfit = null)
        {
            Label = $"{Label}-{RobotName}";
            double tp = takeProfit ?? StopInPips * RiskToReward;
            return ExecuteMarketOrder(TradeType.Sell, SymbolName, vol, Label, StopInPips, tp);
        }

        private TradeResult LongPosition(double RiskToReward, string Label, double StopInPips,
            double vol, double? takeProfit = null)
        {
            Label = $"{Label}-{RobotName}";
            double tp = takeProfit ?? StopInPips * RiskToReward;
            return ExecuteMarketOrder(TradeType.Buy, SymbolName, vol, Label, StopInPips, tp);
        }

        private double GetVolume(double riskPercentage, double accountBalance, double stopLossInPips)
        {
            double volume = Symbol.NormalizeVolumeInUnits(riskPercentage / (Math.Abs(stopLossInPips) *
                Symbol.PipValue / AccountSize * 100), RoundingMode.Down);
            return volume;
        }

        private bool IsOwnedByRobot(string label) =>
            label[(label.LastIndexOf('-') + 1)..] == RobotName;

        private TimeSpan OrderStartTime()
        {
            return new TimeSpan(StartHour, StartMinute, 0);
        }

        private static TimeSpan OrderEndTime()
        {
            return new TimeSpan(23, 00, 0);
        }
        
        private bool IsCloseOfDay()
        {
            return Server.Time.TimeOfDay >= new TimeSpan(22, 59, 0)
                && Server.Time.TimeOfDay <= new TimeSpan(23, 1, 0);
        }
        
        private void ResumeEntries() 
        {
            EntriesStopped = false;
        }
        
        // OnTick, StopEntries, ResumeEntries, IsMaxProfit, IsMaxDrawDown,
        // IsMaxDailyDrawDown, Liquidate, IsCloseOfDay, OnStop and OnError
        // stay exactly as they are in your current file.
    }
}