using System.Text;
using Sandbox.Game.Entities;
using Sandbox.ModAPI.Ingame;

namespace ClientPlugin
{
    public partial class Plugin
    {
        private string GetBlockProperties(MyCubeBlock block)
        {
            var sb = new StringBuilder();
            if (block is IMyTerminalBlock tb)
            {
                sb.AppendLine($"Name: {tb.CustomName}");
                sb.AppendLine($"ShowOnHUD: bool (current={tb.ShowOnHUD})");
                sb.AppendLine($"ShowInTerminal: bool (current={tb.ShowInTerminal})");
                sb.AppendLine($"ShowInInventory: bool (current={tb.ShowInInventory})");
                sb.AppendLine($"ShowInToolbarConfig: bool (current={tb.ShowInToolbarConfig})");
            }
            if (block is IMyFunctionalBlock func)
                sb.AppendLine($"OnOff: bool (current={func.Enabled})");
            if (block is IMyLightingBlock light)
            {
                sb.AppendLine($"Color: color r,g,b 0-1 (current={light.Color.R/255f:0.00},{light.Color.G/255f:0.00},{light.Color.B/255f:0.00})");
                sb.AppendLine($"Intensity: float 0-10 (current={light.Intensity:0.00})");
                sb.AppendLine($"Radius: float 0-160 (current={light.Radius:0.00})");
                sb.AppendLine($"Falloff: float 0-1 (current={light.Falloff:0.00})");
                sb.AppendLine($"BlinkIntervalSeconds: float 0-30 (current={light.BlinkIntervalSeconds:0.00})");
                sb.AppendLine($"BlinkLength: float 0-1 (current={light.BlinkLength:0.00})");
                sb.AppendLine($"BlinkOffset: float 0-1 (current={light.BlinkOffset:0.00})");
            }
            if (block is IMyThrust thrust)
                sb.AppendLine($"ThrustOverridePercentage: float 0-1 (current={thrust.ThrustOverridePercentage:0.00})");
            if (block is IMyGyro gyro)
            {
                sb.AppendLine($"Pitch: float -1..1 (current={gyro.Pitch:0.00})");
                sb.AppendLine($"Yaw: float -1..1 (current={gyro.Yaw:0.00})");
                sb.AppendLine($"Roll: float -1..1 (current={gyro.Roll:0.00})");
                sb.AppendLine($"GyroOverride: bool (current={gyro.GyroOverride})");
            }
            if (block is IMyBatteryBlock batt)
            {
                sb.AppendLine($"ChargeMode: enum Auto|Recharge|Discharge (current={batt.ChargeMode})");
                sb.AppendLine($"CurrentStoredPower: float read-only (current={batt.CurrentStoredPower:0.00})");
            }
            return sb.ToString();
        }
    }
}
