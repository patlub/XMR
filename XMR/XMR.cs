using System;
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
        private int _positionCounter;
        private int _buyCounter;
        private int _sellCounter;
        private AverageTrueRange atr;

        private const int AtrPeriods = 14;
        private const int MaxPosPTime = 2;
        private const double MinOrderDistance = 2.5;
        
        // private double MaxAtrChange = 15;
        private bool EntriesStopped;

        private double OpeningBalance;
        private double MinEquity;
        private double MaxEquity;

        [Parameter("Account Size", DefaultValue = 100000)]
        public double AccountSize { get; set; }

        [Parameter("Risk(%)", DefaultValue = 1, Group = "", MinValue = 0.01)]
        public double PercentRisk { get; set; }

        [Parameter("Max Profit", DefaultValue = 10000)]
        public double MaxProfit { get; set; }

        // [Parameter("1st Daily Profit", DefaultValue = 1500)]
        // public double FirstDailyProfit { get; set; }

        [Parameter("Max DD", DefaultValue = 10000)]
        public double MaxDrawDown { get; set; }

        [Parameter("Max Daily DD", DefaultValue = 1000)]
        public double MaxDailyDrawDown { get; set; }
        
        [Parameter("RR", DefaultValue = 20)] public double RR { get; set; }
        [Parameter("MaxPosPDay", DefaultValue = 2)] public int MaxPosPDay { get; set; }
        [Parameter("MaxPosPDir", DefaultValue = 1)] public int MaxPosPDir { get; set; }
        [Parameter("MinStopPips", DefaultValue = 3.5)] public double MinStopInPips { get; set; }
        [Parameter("Start hour", DefaultValue = 9, MaxValue = 23, MinValue = 00)]
        public int StartHour { get; set; }

        [Parameter("Start minute", DefaultValue = 15, MaxValue = 59, MinValue = 00)]
        public int StartMinute { get; set; }
        
        protected override void OnStart()
        {
            OpeningBalance = Account.Balance;
            MinEquity = Account.Equity;
            MaxEquity = Account.Equity;
            Positions.Opened += PositionsOnOpened;
            atr = Indicators.AverageTrueRange(Bars, AtrPeriods, MovingAverageType.WilderSmoothing);
        }

        private void PositionsOnOpened(PositionOpenedEventArgs args)
        {
            int lastDashIndex = args.Position.Label.LastIndexOf('-');
            if (args.Position.Label[(lastDashIndex + 1)..] != RobotName)
                return;
            
            switch (args.Position.TradeType)
            {
                case TradeType.Buy:
                    _buyCounter++;
                    _positionCounter++;
                    
                    break;
                    
                case TradeType.Sell:
                    _sellCounter++;
                    _positionCounter++;
                    
                    break;
            }

            if (_positionCounter >= MaxPosPDay)
            {
                StopEntries();
                CloseOrders();
            }
        }

        protected override void OnBar()
        {
            // PositionStopOut(Bars.ClosePrices.Last(1));
            
            if (IsCloseOfDay())
            {
                _positionCounter = 0;
                _buyCounter = 0;
                _sellCounter = 0;
                OpeningBalance = Account.Balance;
                CloseOrders();
                ResumeEntries();
            }

            if (EntriesStopped) return;
            if (Server.Time.TimeOfDay < BarStartTime()
                || Server.Time.TimeOfDay >= OrderEndTime()) return;

            double open = Bars.OpenPrices.Last(1);
            double close = Bars.ClosePrices.Last(1);
            double high = Bars.HighPrices.Last(1);
            double low = Bars.LowPrices.Last(1);
            
            bool bull = close > open;
            bool bear = close < open;
            
            if (bull)
            {
                BearOrder(high, low, close);
            }
            else if (bear)
            {
                BullOrder(high, low, close);
            }
        }

        void BullOrder(double high, double low, double close)
        {
            if (EntriesStopped) return;
            if (Server.Time.TimeOfDay <= OrderStartTime()
                || Server.Time.TimeOfDay >= OrderEndTime()) return;
            if (_positionCounter >= MaxPosPDay) return;
            if(_buyCounter >= MaxPosPDir) return;
            if(BullishPositions(true) >= MaxPosPDir) return;
            if(BullishPositions(true) + BearishPositions(true) > MaxPosPTime) return;
            
            CloseBullOrders();

            double stopInPips = LengthInPips(low, high + Symbol.PipSize * 0.3);
            stopInPips = stopInPips < MinStopInPips ? MinStopInPips : stopInPips;
            
            double positionVolume = GetVolume(PercentRisk, AccountSize, stopInPips);
            double targetPrice = high + Symbol.PipSize * 0.3;

            targetPrice = LengthInPips(targetPrice, close) < MinOrderDistance
                ? close + Symbol.PipSize * 2.5
                : targetPrice;
            
            double takeProfitInPips = stopInPips * RR;
            
            TradeOperation operation = LongOrder(positionVolume, targetPrice,  $"{_counter}-order",
                stopInPips * 2, takeProfitInPips);
            
            // _buyCounter++;
            // _positionCounter++;
            _counter++;
            
        }
        
        void BearOrder(double high, double low, double close)
        {
            if (EntriesStopped) return;
            if (Server.Time.TimeOfDay <= OrderStartTime()
                || Server.Time.TimeOfDay >= OrderEndTime()) return;
            if (_positionCounter >= MaxPosPDay) return;
            if(_sellCounter >= MaxPosPDir) return;
            if(BearishPositions(true) >= MaxPosPDir) return;
            if(BullishPositions(true) + BearishPositions(true) > MaxPosPTime) return;
            
            CloseBearOrders();

            double stopInPips = LengthInPips(high, low - Symbol.PipSize * 0.3);
            stopInPips = stopInPips < MinStopInPips ? MinStopInPips : stopInPips;
            
            double positionVolume = GetVolume(PercentRisk, AccountSize, stopInPips);
            double targetPrice = low - Symbol.PipSize * 0.3;

            targetPrice = LengthInPips(targetPrice, close) < MinOrderDistance
                ? close - Symbol.PipSize * 2.5
                : targetPrice;
            
            double takeProfitInPips = stopInPips * RR;
            
            TradeOperation operation = ShortOrder(positionVolume, targetPrice,  $"{_counter}-order",
                stopInPips * 2, takeProfitInPips);
            
            // _buyCounter++;
            // _positionCounter++;
            _counter++;
            
        }
        
        private void CloseOrders()
        {
            foreach (PendingOrder order in PendingOrders)
            {
                if (order.Label[(order.Label.LastIndexOf('-') + 1)..] == RobotName)
                    CancelPendingOrder(order);
            }
        }
        
        private void CloseBullOrders()
        {
            foreach (PendingOrder order in PendingOrders)
            {
                if (order.TradeType == TradeType.Buy
                    && order.Label[(order.Label.LastIndexOf('-') + 1)..] == RobotName)
                    CancelPendingOrder(order);
            }
        }
        
        private void CloseBearOrders()
        {
            foreach (PendingOrder order in PendingOrders)
            {
                if (order.TradeType == TradeType.Sell
                    && order.Label[(order.Label.LastIndexOf('-') + 1)..] == RobotName)
                    CancelPendingOrder(order);
            }
        }
        
        private int BullishPositions(bool daily = false)
        {
            if (daily)
                return Positions.Count(
                    position => position.TradeType == TradeType.Buy
                                && position.EntryTime.DayOfYear == Server.Time.DayOfYear
                                && position.Label[(position.Label.LastIndexOf('-') + 1)..] == RobotName);

            return Positions.Count(
                position => position.TradeType == TradeType.Buy
                            && position.Label[(position.Label.LastIndexOf('-') + 1)..] == RobotName);
        }

        private int BearishPositions(bool daily = false)
        {
            if (daily)
                return Positions.Count(
                    position => position.TradeType == TradeType.Sell
                                && position.EntryTime.DayOfYear == Server.Time.DayOfYear
                                && position.Label[(position.Label.LastIndexOf('-') + 1)..] == RobotName);

            return Positions.Count(
                position => position.TradeType == TradeType.Sell
                            && position.Label[(position.Label.LastIndexOf('-') + 1)..] == RobotName);
        }

        private double LengthInPips(double PriceA, double PriceB)
        {
            return Math.Abs(PriceA - PriceB) / Symbol.PipSize;
        }
        
        private TradeOperation ShortOrder(double vol, double targetPrice,
            string label, double stopLoss, double takeProfit)
        {
            label = $"{label}-{RobotName}";
            return PlaceStopOrderAsync(
                TradeType.Sell,
                SymbolName,
                vol,
                targetPrice,
                label,
                stopLoss,
                takeProfit
            );
        }
        
        private TradeOperation LongOrder(double vol, double targetPrice,
            string label, double stopLoss, double takeProfit)
        {
            label = $"{label}-{RobotName}";
            return PlaceStopOrderAsync(
                TradeType.Buy,
                SymbolName,
                vol,
                targetPrice,
                label,
                stopLoss,
                takeProfit
            );
        }

        private double GetVolume(double riskPercentage, double accountBalance, double stopLossInPips)
        {
            double volume = Symbol.NormalizeVolumeInUnits(riskPercentage / (Math.Abs(stopLossInPips) *
                Symbol.PipValue / AccountSize * 100));
            return Math.Floor(volume);
        }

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
        
        private TimeSpan BarStartTime()
        {
            TimeSpan barStartTime = new TimeSpan(8, 15, 0);
            return barStartTime;
        }

        protected override void OnTick()
        {
            if (Server.Time.TimeOfDay >= OrderStartTime())
            {
                MinEquity = Account.Equity < MinEquity ? Account.Equity : MinEquity;
                MaxEquity = Account.Equity > MaxEquity ? Account.Equity : MaxEquity;
            }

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
                int lastDashIndex = position.Label.LastIndexOf('-');
                if (position.Label[(lastDashIndex + 1)..] == RobotName)
                    ClosePosition(position);
            }

            foreach (var pendingOrder in PendingOrders)
            {
                int lastDashIndex = pendingOrder.Label.LastIndexOf('-');
                if (pendingOrder.Label[(lastDashIndex + 1)..] == RobotName)
                    CancelPendingOrder(pendingOrder);
            }
        }

        private bool IsCloseOfDay()
        {
            return Server.Time is { Hour: 23, Minute: 0 };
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