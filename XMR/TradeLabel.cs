#nullable enable
using System;
using System.Globalization;

namespace XMR.Core
{
    public enum TradeSide { Buy, Sell }
    public enum TradeSegment { Trigger, Trade }

    /// <summary>Parses and formats the existing XMR position-label format.</summary>
    public sealed class TradeLabel
    {
        public const string RobotName = "XMR";
        public int Counter { get; }
        public TradeSegment Segment { get; }
        public double? TriggerLengthPips { get; }
        public double? InvalidationPrice { get; }
        public int? Batch { get; }
        public TradeSide? Side { get; }
        public double? StopPips { get; }
        public double? TargetPips { get; }

        private TradeLabel(int counter, TradeSegment segment, double? triggerLengthPips = null,
            double? invalidationPrice = null, int? batch = null, TradeSide? side = null,
            double? stopPips = null, double? targetPips = null)
        {
            Counter = counter; Segment = segment; TriggerLengthPips = triggerLengthPips;
            InvalidationPrice = invalidationPrice; Batch = batch; Side = side;
            StopPips = stopPips; TargetPips = targetPips;
        }

        public static TradeLabel Trigger(int counter, double lengthPips, double invalidationPrice) =>
            new(counter, TradeSegment.Trigger, triggerLengthPips: lengthPips, invalidationPrice: invalidationPrice);

        public static TradeLabel Trade(int counter, int batch, TradeSide side, double stopPips, double targetPips) =>
            new(counter, TradeSegment.Trade, batch: batch, side: side, stopPips: stopPips, targetPips: targetPips);

        public static bool TryParse(string? text, out TradeLabel? label)
        {
            label = null;
            if (string.IsNullOrWhiteSpace(text)) return false;
            var parts = text.Split('-');
            if (parts.Length < 3 || parts[^1] != RobotName ||
                !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int counter)) return false;

            if (parts.Length == 5 && parts[1] == "trigger" &&
                double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double length) &&
                double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double invalidation))
            {
                label = Trigger(counter, length, invalidation);
                return true;
            }

            if (parts.Length == 7 && parts[1] == "trade" &&
                int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int batch) &&
                Enum.TryParse(parts[3], false, out TradeSide side) &&
                double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out double stop) &&
                double.TryParse(parts[5], NumberStyles.Float, CultureInfo.InvariantCulture, out double target))
            {
                label = Trade(counter, batch, side, stop, target);
                return true;
            }
            return false;
        }

        public override string ToString() => Segment == TradeSegment.Trigger
            ? string.Format(CultureInfo.InvariantCulture, "{0}-trigger-{1}-{2}-{3}", Counter, TriggerLengthPips, InvalidationPrice, RobotName)
            : string.Format(CultureInfo.InvariantCulture, "{0}-trade-{1}-{2}-{3}-{4}-{5}", Counter, Batch, Side, StopPips, TargetPips, RobotName);
    }
}
