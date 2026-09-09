using System;
using System.Collections.Generic;
using System.Linq;
using cAlgo.API;
using cAlgo.API.Indicators;

namespace cAlgo.Robots
{
    [Robot(AccessRights = AccessRights.None, TimeZone = TimeZones.EAfricaStandardTime)]
    public class XMR : Robot
    {
        private const string RobotName = "XMR";
        private int _counter;
        private bool EntriesStopped;

        private double OpeningBalance;
        private TimeSpan _orderStartTime;
        private TimeSpan _orderEndTime;
        private readonly HashSet<string> _adjustedPositions = new();
        private int _dailyScore;

        [Parameter("Account Size", DefaultValue = 100000)]
        public double AccountSize { get; set; }

        [Parameter("Risk(%)", DefaultValue = 1, Group = "", MinValue = 0.01)]
        public double PercentRisk { get; set; }

        [Parameter("Max Profit", DefaultValue = 10000)]
        public double MaxProfit { get; set; }

        [Parameter("Max DD", DefaultValue = 10000)]
        public double MaxDrawDown { get; set; }

        [Parameter("Max Daily DD", DefaultValue = 1000)]
        public double MaxDailyDrawDown { get; set; }

        [Parameter("RR", DefaultValue = 20)] public double RR { get; set; }
        
        [Parameter("MaxPosPDir", DefaultValue = 1)]
        public int MaxPosPDir { get; set; }

        [Parameter("MinStopPips", DefaultValue = 3.5)]
        public double MinStopInPips { get; set; }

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
            
            if (segment == "position")
            {
                if (args.Reason == PositionCloseReason.TakeProfit)
                    _dailyScore++;
                else if (args.Reason == PositionCloseReason.StopLoss && 
                         !_adjustedPositions.Contains(args.Position.Label))
                    _dailyScore--;
                _adjustedPositions.Remove(args.Position.Label);

                return;
            }
            
            if (segment == "trigger")
            {
                if (args.Reason != PositionCloseReason.TakeProfit) return;

                int bullCount = BullishPositions(true);
                int bearCount = BearishPositions(true);

                string pfx = args.Position.Label.Split('-')[0];
                double barLength = double.Parse(
                    args.Position.Label.Split('-')[2],
                    System.Globalization.CultureInfo.InvariantCulture);
                
                double referenceLevel = double.Parse(
                    args.Position.Label.Split('-')[4],
                    System.Globalization.CultureInfo.InvariantCulture);

                double entryToBarExtreme = barLength * 1.1; // barLength + the tenth buffer
                double stopInPips = entryToBarExtreme * (2.0 / 3.0);
                stopInPips = stopInPips < MinStopInPips ? MinStopInPips : stopInPips;

                double positionVolume = GetVolume(PercentRisk, AccountSize, stopInPips);
                double riskToReward = _dailyScore < 0 ? 1 : RR;
                double takeProfit = barLength * riskToReward;

                if (args.Position.TradeType == TradeType.Buy)
                {
                    if (bullCount >= MaxPosPDir) return;

                    LongPosition(riskToReward, 
                        $"{pfx}-position-{barLength}-{stopInPips}-{referenceLevel}",
                        stopInPips, positionVolume, takeProfit);
                }
                else if (args.Position.TradeType == TradeType.Sell)
                {
                    if (bearCount >= MaxPosPDir) return;

                    ShortPosition(riskToReward, 
                        $"{pfx}-position-{barLength}-{stopInPips}-{referenceLevel}",
                        stopInPips, positionVolume, takeProfit);
                }
            }
        }
        
        protected override void OnBar()
        {
            AdjustStops();
    
            if (IsCloseOfDay())
            {
                OpeningBalance = Account.Balance;
                _dailyScore = 0;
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

            bool thirdBull = Bars.ClosePrices.Last(3) > Bars.OpenPrices.Last(3);
            bool thirdBear = Bars.ClosePrices.Last(3) < Bars.OpenPrices.Last(3);

            if (thirdBull && previousBull && bear)
            {
                BearOrder(low, high);
            }
            else if (thirdBear && previousBear && bull)
            {
                BullOrder(low, high);
            }
        }

        void BullOrder(double low, double high)
        {
            if (EntriesStopped) return;
            if (Server.Time.TimeOfDay <= _orderStartTime
                || Server.Time.TimeOfDay >= _orderEndTime) return;

            // Close any existing bull trigger
            var existingTrigger = Positions.FirstOrDefault(p =>
                IsOwnedByRobot(p.Label) &&
                p.Label.Split('-')[1] == "trigger" &&
                p.TradeType == TradeType.Buy);
            if (existingTrigger != null)
                ClosePosition(existingTrigger);

            double barLength = LengthInPips(low, high);
            double targetLevel = high + (barLength / 10) * Symbol.PipSize;
            double tpInPips = LengthInPips(Symbol.Ask, targetLevel);
            tpInPips = tpInPips < 0.5 ? 0.5 : tpInPips;

            ExecuteMarketOrder(TradeType.Buy, SymbolName,
                Symbol.NormalizeVolumeInUnits(Symbol.VolumeInUnitsMin, RoundingMode.Down),
                $"{_counter}-trigger-{barLength}-{low}-{high}-{RobotName}",
                null, tpInPips);

            _counter++;
        }

        void BearOrder(double low, double high)
        {
            if (EntriesStopped) return;
            if (Server.Time.TimeOfDay <= _orderStartTime
                || Server.Time.TimeOfDay >= _orderEndTime) return;

            // Close any existing bear trigger
            var existingTrigger = Positions.FirstOrDefault(p =>
                IsOwnedByRobot(p.Label) &&
                p.Label.Split('-')[1] == "trigger" &&
                p.TradeType == TradeType.Sell);
            if (existingTrigger != null)
                ClosePosition(existingTrigger);

            double barLength = LengthInPips(low, high);
            double targetLevel = low - (barLength / 10) * Symbol.PipSize;
            double tpInPips = LengthInPips(Symbol.Bid, targetLevel);
            tpInPips = tpInPips < 0.5 ? 0.5 : tpInPips;
            
            ExecuteMarketOrder(TradeType.Sell, SymbolName,
                Symbol.NormalizeVolumeInUnits(Symbol.VolumeInUnitsMin, RoundingMode.Down),
                $"{_counter}-trigger-{barLength}-{high}-{low}-{RobotName}",
                null, tpInPips);

            _counter++;
        }
        
        private void AdjustStops()
        {
            double barClose = Bars.ClosePrices.Last(1);

            foreach (var position in Positions)
            {
                if (!IsOwnedByRobot(position.Label)) continue;

                string segment = position.Label.Split('-')[1];

                if (segment == "trigger")
                {
                    double referenceLevel = double.Parse(
                        position.Label.Split('-')[3],
                        System.Globalization.CultureInfo.InvariantCulture);

                    if (position.TradeType == TradeType.Sell && barClose > referenceLevel)
                        ClosePosition(position);
                    else if (position.TradeType == TradeType.Buy && barClose < referenceLevel)
                        ClosePosition(position);
                }
                else if (segment == "position")
                {
                    if (_adjustedPositions.Contains(position.Label)) continue;

                    double originalStop = double.Parse(
                        position.Label.Split('-')[3],
                        System.Globalization.CultureInfo.InvariantCulture);

                    double newStopPips = originalStop / 5;
                    
                    double referenceLevel = double.Parse(
                        position.Label.Split('-')[4],
                        System.Globalization.CultureInfo.InvariantCulture);

                    if (position.TradeType == TradeType.Buy && barClose > referenceLevel)
                    {
                        position.ModifyStopLossPips(newStopPips);
                        _adjustedPositions.Add(position.Label);
                    }
                    else if (position.TradeType == TradeType.Sell && barClose < referenceLevel)
                    {
                        position.ModifyStopLossPips(newStopPips);
                        _adjustedPositions.Add(position.Label);
                    }
                }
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

        private int BullishPositions(bool daily = false)
        {
            if (daily)
                return Positions.Count(
                    position => position.TradeType == TradeType.Buy
                                && position.Label.Split('-')[1] == "position"
                                && position.EntryTime.DayOfYear == Server.Time.DayOfYear
                                && IsOwnedByRobot(position.Label));

            return Positions.Count(
                position => position.TradeType == TradeType.Buy
                            && position.Label.Split('-')[1] == "position"
                            && IsOwnedByRobot(position.Label));
        }

        private int BearishPositions(bool daily = false)
        {
            if (daily)
                return Positions.Count(
                    position => position.TradeType == TradeType.Sell
                                && position.Label.Split('-')[1] == "position"
                                && position.EntryTime.DayOfYear == Server.Time.DayOfYear
                                && IsOwnedByRobot(position.Label));

            return Positions.Count(
                position => position.TradeType == TradeType.Sell
                            && position.Label.Split('-')[1] == "position"
                            && IsOwnedByRobot(position.Label));
        }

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
            TimeSpan orderStartTime = new TimeSpan(StartHour, StartMinute, 0);
            return orderStartTime;
        }

        private static TimeSpan OrderEndTime()
        {
            TimeSpan orderEndTime = new TimeSpan(23, 00, 0);
            return orderEndTime;
        }

        protected override void OnTick()
        {
            if (IsMaxDrawDown())
            {
                Liquidate();
                Stop();
            }

            if (IsMaxDailyDrawDown())
            {
                Liquidate();
                StopEntries();
            }

            if (IsMaxProfit())
            {
                Liquidate();
                Stop();
            }
        }

        private void StopEntries()
        {
            EntriesStopped = true;
        }

        private void ResumeEntries()
        {
            EntriesStopped = false;
        }

        private bool IsMaxProfit()
        {
            return Account.Equity - AccountSize >= MaxProfit;
        }

        private bool IsMaxDrawDown()
        {
            return AccountSize - Account.Equity >= MaxDrawDown
                   || AccountSize - Account.Balance >= MaxDrawDown;
        }

        private bool IsMaxDailyDrawDown()
        {
            return OpeningBalance - Account.Equity >= MaxDailyDrawDown
                   || OpeningBalance - Account.Balance >= MaxDailyDrawDown;
        }

        private void Liquidate()
        {
            foreach (var position in Positions)
            {
                if (IsOwnedByRobot(position.Label))
                    ClosePosition(position);
            }

            foreach (var pendingOrder in PendingOrders)
            {
                if (IsOwnedByRobot(pendingOrder.Label))
                    CancelPendingOrder(pendingOrder);
            }
        }

        private bool IsCloseOfDay()
        {
            return Server.Time.TimeOfDay >= new TimeSpan(22, 59, 0)
                   && Server.Time.TimeOfDay <= new TimeSpan(23, 1, 0);
        }

        protected override void OnStop()
        {
        }

        protected override void OnError(Error error)
        {
            // error handling
        }
    }
}