using System;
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
        [Parameter("Start time", MinValue = "00:00:00", MaxValue = "23:59:59", DefaultValue = "09:15:00")]
        public TimeSpan StartTime { get; set; }

        protected override void OnStart()
        {
            _orchestrator = new TradingOrchestrator(this, AccountSize, PercentRisk, FirstBatchRR, SecondBatchRR,
                TradeStopBufferMinPips, TriggerTpExtensionMinPips,
                StartTime);
            _orchestrator.Start();
        }

        protected override void OnBar() => _orchestrator.OnBar();
        protected override void OnStop() => _orchestrator?.Stop();
    }
}
