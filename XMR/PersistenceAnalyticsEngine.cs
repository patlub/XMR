using cAlgo.API;

namespace cAlgo.Robots
{
    // cTrader's journal is the current persistence sink; no external storage is configured.
    internal sealed class PersistenceAnalyticsEngine
    {
        private readonly Robot _robot;
        public PersistenceAnalyticsEngine(Robot robot) { _robot = robot; }
        public void Record(string eventName, string details) => _robot.Print("{0}: {1}", eventName, details);
    }
}
