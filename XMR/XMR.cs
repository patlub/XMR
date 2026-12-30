using cAlgo.API;

namespace cAlgo.Robots
{
    [Robot(AccessRights = AccessRights.None, TimeZone = TimeZones.EAfricaStandardTime)]
    public class XMR : Robot
    {
        private TradingOrchestrator _orchestrator;

        [Parameter("Account Size", DefaultValue = 100000)] public double AccountSize { get; set; }
        [Parameter("Risk(%)", DefaultValue = 1, MinValue = 0.01)] public double PercentRisk { get; set; }
        [Parameter("First Batch RR", DefaultValue = 8, MinValue = 0.01)] public double FirstBatchRR { get; set; }
        [Parameter("Second Batch RR", DefaultValue = 6, MinValue = 0.01)] public double SecondBatchRR { get; set; }
        [Parameter("Trade SL Buffer Min (pips)", DefaultValue = 1.5, MinValue = 0.1, Group = "Risk")] public double TradeStopBufferMinPips { get; set; }
        [Parameter("Trigger TP Extension Min (pips)", DefaultValue = 1.5, MinValue = 0.1, Group = "Trigger")] public double TriggerTpExtensionMinPips { get; set; }
        [Parameter("Start hour", DefaultValue = 9, MaxValue = 23, MinValue = 0)] public int StartHour { get; set; }
        [Parameter("Start minute", DefaultValue = 15, MaxValue = 59, MinValue = 0)] public int StartMinute { get; set; }

        protected override void OnStart()
        {
            _orchestrator = new TradingOrchestrator(this, AccountSize, PercentRisk, FirstBatchRR, SecondBatchRR,
                TradeStopBufferMinPips, TriggerTpExtensionMinPips,
                new System.TimeSpan(StartHour, StartMinute, 0));
            _orchestrator.Start();
        }

        protected override void OnBar() => _orchestrator.OnBar();
        protected override void OnStop() => _orchestrator?.Stop();
    }
}
