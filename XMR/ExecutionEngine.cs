using cAlgo.API;

namespace cAlgo.Robots
{
    internal sealed class ExecutionEngine
    {
        private readonly Robot _robot;
        private readonly string _robotName;
        public ExecutionEngine(Robot robot, string robotName) { _robot = robot; _robotName = robotName; }

        public TradeResult Market(TradeType side, double volume, string label, double? stop = null, double? target = null)
            => _robot.ExecuteMarketOrder(side, _robot.SymbolName, volume, label + "-" + _robotName, stop, target);
        public TradeResult Close(Position position) => _robot.ClosePosition(position);
    }
}
