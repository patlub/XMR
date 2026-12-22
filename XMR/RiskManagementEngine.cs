using cAlgo.API;
using cAlgo.API.Internals;

namespace cAlgo.Robots
{
    internal sealed class RiskManagementEngine
    {
        private readonly Symbol _symbol;
        private readonly double _accountSize, _riskPercent;
        public RiskManagementEngine(Symbol symbol, double accountSize, double riskPercent)
        { _symbol = symbol; _accountSize = accountSize; _riskPercent = riskPercent; }

        public double TriggerVolume() => _symbol.NormalizeVolumeInUnits(_symbol.VolumeInUnitsMin, RoundingMode.Down);
        public double PositionVolume(double stopPips)
        {
            return _symbol.NormalizeVolumeInUnits(_riskPercent /
                (System.Math.Abs(stopPips) * _symbol.PipValue / _accountSize * 100), RoundingMode.Down);
        }
    }
}
