using cAlgo.API;

namespace cAlgo.Robots
{
    internal sealed class ExecutionEngine
    {
        private readonly Robot _robot;
        public ExecutionEngine(Robot robot) { _robot = robot; }

        public TradeResult Market(TradeType side, double volume, string label, double? stop = null, double? target = null)
            => _robot.ExecuteMarketOrder(side, _robot.SymbolName, volume, label, stop, target);
        public TradeResult Close(Position position) => _robot.ClosePosition(position);
    }
}

