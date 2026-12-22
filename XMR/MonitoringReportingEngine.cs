using cAlgo.API;

namespace cAlgo.Robots
{
    // Operational messages are surfaced through cTrader's built-in log.
    internal sealed class MonitoringReportingEngine
    {
        private readonly Robot _robot;
        public MonitoringReportingEngine(Robot robot) { _robot = robot; }
        public void Report(string message) => _robot.Print("XMR | {0}", message);
    }
}
