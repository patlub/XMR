using cAlgo.API;

namespace cAlgo.Robots
{
    [Robot(AccessRights = AccessRights.None, TimeZone = TimeZones.EAfricaStandardTime)]
    public class XMR : Robot
    {
        private TradingOrchestrator _orchestrator;

        [Parameter("Account Size", DefaultValue = 100000)] public double AccountSize { get; set; }
        [Parameter("Risk(%)", DefaultValue = 1, MinValue = 0.01)] public double PercentRisk { get; set; }
        [Parameter("Risk Reward", DefaultValue = 8)] public double RiskReward { get; set; }
        [Parameter("Start hour", DefaultValue = 9, MaxValue = 23, MinValue = 0)] public int StartHour { get; set; }
        [Parameter("Start minute", DefaultValue = 15, MaxValue = 59, MinValue = 0)] public int StartMinute { get; set; }

        protected override void OnStart()
        {
            _orchestrator = new TradingOrchestrator(this, AccountSize, PercentRisk, RiskReward,
                new System.TimeSpan(StartHour, StartMinute, 0));
            _orchestrator.Start();
        }

        protected override void OnBar() => _orchestrator.OnBar();
        protected override void OnStop() => _orchestrator?.Stop();
    }
}
