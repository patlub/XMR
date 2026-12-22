using cAlgo.API;

namespace cAlgo.Robots
{
    internal sealed class StrategyEngine
    {
        private readonly Robot _robot;
        public StrategyEngine(Robot robot) { _robot = robot; }

        public bool TryGetReversal(out TradeType direction, out double low, out double high)
        {
            direction = TradeType.Buy; low = high = 0;
            if (_robot.Bars.Count < 3) return false;
            low = _robot.Bars.LowPrices.Last(1); high = _robot.Bars.HighPrices.Last(1);
            bool bull = _robot.Bars.ClosePrices.Last(1) > _robot.Bars.OpenPrices.Last(1);
            bool bear = _robot.Bars.ClosePrices.Last(1) < _robot.Bars.OpenPrices.Last(1);
            bool previousBull = _robot.Bars.ClosePrices.Last(2) > _robot.Bars.OpenPrices.Last(2);
            bool previousBear = _robot.Bars.ClosePrices.Last(2) < _robot.Bars.OpenPrices.Last(2);
            if (previousBull && bear) { direction = TradeType.Sell; return true; }
            if (previousBear && bull) { direction = TradeType.Buy; return true; }
            return false;
        }
    }
}
