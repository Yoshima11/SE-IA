using System;
using System.Collections.Generic;
using Sandbox.Game.Entities;
using Sandbox.ModAPI.Ingame;
using SpaceEngineers.Game.ModAPI.Ingame;

namespace ClientPlugin
{
    public partial class Plugin
    {
        private bool _alertsEnabled = true;
        private DateTime _nextAlertCheckUtc = DateTime.MinValue;
        private readonly Dictionary<string, DateTime> _alertCooldowns = new();

        private static readonly TimeSpan AlertCheckInterval = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan AlertRepeatCooldown = TimeSpan.FromMinutes(3);

        private void CheckGridAlerts()
        {
            if (!_alertsEnabled) return;
            var now = DateTime.UtcNow;
            if (now < _nextAlertCheckUtc) return;
            _nextAlertCheckUtc = now + AlertCheckInterval;

            try
            {
                var (_, grid) = FindTarget(null, silent: true);
                if (grid == null || !IsInSuitRange(grid, silent: true)) return;

                string gridKey = grid.EntityId.ToString();

                // 1. Baterías bajas (< 15% y descargando)
                float curPower = 0f, maxPower = 0f;
                bool anyRecharging = false;
                foreach (var b in grid.GetFatBlocks<MyCubeBlock>())
                {
                    if (b is IMyBatteryBlock bat && bat.Enabled)
                    {
                        curPower += bat.CurrentStoredPower;
                        maxPower += bat.MaxStoredPower;
                        if (bat.ChargeMode == ChargeMode.Recharge) anyRecharging = true;
                    }
                }
                if (maxPower > 0f && !anyRecharging)
                {
                    float pct = (curPower / maxPower) * 100f;
                    EvaluateAlert($"{gridKey}:low_power", pct < 15f,
                        $"ALERTA en '{grid.DisplayName}': Baterías al {pct:0}% ({curPower:0.0}/{maxPower:0.0} MWh).", now);
                }

                // 2. Tanques de Hidrógeno bajos (< 15%)
                double h2Cur = 0, h2Cap = 0;
                foreach (var b in grid.GetFatBlocks<MyCubeBlock>())
                {
                    if (b is IMyGasTank tank && tank.Enabled)
                    {
                        string sub = "";
                        try { sub = b.BlockDefinition.Id.SubtypeName ?? ""; } catch { }
                        if (sub.IndexOf("Hydrogen", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            h2Cap += tank.Capacity;
                            h2Cur += tank.Capacity * tank.FilledRatio;
                        }
                    }
                }
                if (h2Cap > 0)
                {
                    double h2Pct = (h2Cur / h2Cap) * 100.0;
                    EvaluateAlert($"{gridKey}:low_h2", h2Pct < 15.0,
                        $"ALERTA en '{grid.DisplayName}': Hidrógeno al {h2Pct:0}%.", now);
                }

                // 3. Fuga de oxígeno / despresurización
                string leakedVent = null;
                foreach (var b in grid.GetFatBlocks<MyCubeBlock>())
                {
                    if (b is IMyAirVent vent && vent.Enabled && !vent.Depressurize && !vent.CanPressurize)
                    {
                        var tb = b as IMyTerminalBlock;
                        leakedVent = string.IsNullOrEmpty(tb?.CustomName) ? "Air Vent" : tb.CustomName;
                        break;
                    }
                }
                EvaluateAlert($"{gridKey}:o2_leak", leakedVent != null,
                    $"ALERTA en '{grid.DisplayName}': Fuga de presión detectada en '{leakedVent}'.", now);

                // 4. Contenedores llenos (>= 95%)
                string fullCargo = null;
                foreach (var b in grid.GetFatBlocks<MyCubeBlock>())
                {
                    if (b is IMyCargoContainer && b.HasInventory)
                    {
                        var inv = b.GetInventory(0);
                        if (inv != null && (float)inv.MaxVolume > 0f)
                        {
                            float fill = (float)inv.CurrentVolume / (float)inv.MaxVolume;
                            if (fill >= 0.95f)
                            {
                                var tb = b as IMyTerminalBlock;
                                fullCargo = string.IsNullOrEmpty(tb?.CustomName) ? "Contenedor" : tb.CustomName;
                                break;
                            }
                        }
                    }
                }
                EvaluateAlert($"{gridKey}:full_cargo", fullCargo != null,
                    $"AVISO en '{grid.DisplayName}': '{fullCargo}' está casi lleno (>95%).", now);
            }
            catch (Exception ex)
            {
                Dbg("ERROR CheckGridAlerts: " + ex.Message);
            }
        }

        private void EvaluateAlert(string key, bool conditionActive, string message, DateTime now)
        {
            if (!conditionActive)
            {
                _alertCooldowns.Remove(key);
                return;
            }

            if (_alertCooldowns.TryGetValue(key, out var nextAllowed) && now < nextAllowed)
                return;

            _alertCooldowns[key] = now + AlertRepeatCooldown;
            Dbg($"[alert] {message}");
            ShowChat(message);
        }
    }
}
