using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using Sandbox.ModAPI.Ingame;
using SpaceEngineers.Game.ModAPI.Ingame;
using VRage;
using VRage.Game.ModAPI.Ingame;

namespace ClientPlugin
{
    public partial class Plugin
    {
        private readonly List<string> _pendingLocalNotes = new();
        private string _lastOrderText = "";
        private string _lastShipSummary = "";

        private List<string> ExecutePlan(string json, MyCubeGrid grid, out bool sentToPb)
        {
            sentToPb = false;
            var localFeedback = new List<string>();
            var commands = new List<string>();
            var actions = ParseMultipleJsons(json);
            bool listedBlocks = false;
            bool invokedGroup = false;

            if (actions.Count == 0)
            {
                localFeedback.Add("ERR|No pude interpretar esa orden");
                return localFeedback;
            }

            foreach (var a in actions)
            {
                var act = GetAction(a);
                if (act == null) continue;

                switch (act)
                {
                    case "NONE":
                        localFeedback.Add("NONE|Sistemas en línea, capitán. ¿En qué puedo ayudarle?");
                        break;

                    case "CHAT":
                    {
                        string orderSnapshot = _lastOrderText;
                        string shipSnapshot = _lastShipSummary;
                        Task.Run(() =>
                        {
                            string reply = ChatWithAi(orderSnapshot, shipSnapshot);
                            _outputQueue.Enqueue((reply, null));
                        });
                        break;
                    }

                    case "ANSWER":
                    {
                        var text = Extract(a, "text");
                        if (!string.IsNullOrEmpty(text) && text != "0")
                            localFeedback.Add("OK|" + text);
                        break;
                    }

                    case "PRODUCE":
                    {
                        var blockName = Extract(a, "block");
                        if (string.IsNullOrEmpty(blockName) || blockName == "0") blockName = "auto";
                        var rawItem = Extract(a, "item");
                        var countStr = Extract(a, "count");

                        if (countStr == "0")
                        {
                            commands.Add($"CLEAR_QUEUE|{blockName}|ALL");
                            break;
                        }
                        if (string.IsNullOrEmpty(countStr)) countStr = "1";

                        string bpSubtype = ResolveBlueprintSubtype(rawItem);
                        commands.Add($"PRODUCE|{blockName}|{bpSubtype}|{countStr}");
                        break;
                    }

                    case "DISASSEMBLE":
                    {
                        var blockName = Extract(a, "block");
                        if (string.IsNullOrEmpty(blockName) || blockName == "0") blockName = "auto";
                        var rawItem = Extract(a, "item");
                        var countStr = Extract(a, "count");
                        if (string.IsNullOrEmpty(countStr) || countStr == "0") countStr = "1";

                        string bpSubtype = ResolveBlueprintSubtype(rawItem);
                        commands.Add($"DISASSEMBLE|{blockName}|{bpSubtype}|{countStr}");
                        break;
                    }

                    case "CLEAR_QUEUE":
                    {
                        var blockName = Extract(a, "block");
                        if (string.IsNullOrEmpty(blockName) || blockName == "0") blockName = "auto";
                        var rawItem = Extract(a, "item");
                        string itemSub = (string.IsNullOrEmpty(rawItem) || rawItem == "0" || rawItem.Equals("ALL", StringComparison.OrdinalIgnoreCase))
                            ? "ALL"
                            : ResolveBlueprintSubtype(rawItem);

                        commands.Add($"CLEAR_QUEUE|{blockName}|{itemSub}");
                        break;
                    }

                    case "MOVE_ITEMS":
                    {
                        var srcBlock = Extract(a, "from");
                        if (string.IsNullOrEmpty(srcBlock) || srcBlock == "0") srcBlock = "auto";
                        var dstBlock = Extract(a, "to");
                        var rawItem = Extract(a, "item");
                        var countStr = Extract(a, "count");
                        if (string.IsNullOrEmpty(countStr)) countStr = "0";

                        string itemSubtype = ResolveItemSubtype(rawItem);
                        commands.Add($"MOVE|{srcBlock}|{dstBlock}|{itemSubtype}|{countStr}");
                        break;
                    }

                    case "DEPOSIT_ALL":
                    {
                        var dstBlock = Extract(a, "to");
                        if (string.IsNullOrEmpty(dstBlock) || dstBlock == "0") dstBlock = "auto";
                        localFeedback.Add(DepositAllPlayerItems(grid, dstBlock));
                        break;
                    }

                    case "TAKE_ITEMS":
                    {
                        var rawItem = Extract(a, "item");
                        var countStr = Extract(a, "count");
                        float count = 10f;
                        float.TryParse(countStr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out count);
                        if (count <= 0f) count = 10f;

                        string itemSubtype = ResolveItemSubtype(rawItem);
                        localFeedback.Add(GiveItemsToPlayer(grid, itemSubtype, count));
                        break;
                    }

                    case "POWER_PROFILE":
                    {
                        var mode = (Extract(a, "mode") ?? "").ToLowerInvariant();
                        ApplyPowerProfile(grid, mode, commands, localFeedback);
                        break;
                    }

                    case "LIST_BLOCKS":
                        if (!listedBlocks) { listedBlocks = true; ShowBlockList(grid.DisplayName); }
                        break;

                    case "INVOKE":
                    {
                        var blockName = Extract(a, "block");
                        var method = Extract(a, "method");
                        bool isGroup = GetGridGroups(grid).Any(g => g != null && g.Name.Equals(blockName, StringComparison.OrdinalIgnoreCase));

                        if (isGroup)
                        {
                            invokedGroup = true;
                            commands.Add($"INVOKE|{blockName}|{method}");
                        }
                        else
                        {
                            if (invokedGroup) break;
                            var block = FindBlockInGrid(grid, blockName);
                            if (block == null) { localFeedback.Add($"ERR|Bloque o grupo '{blockName}' no encontrado"); break; }
                            if (!ValidateInvoke(grid, blockName, method, out var err)) { localFeedback.Add($"ERR|{err}"); break; }
                            commands.Add($"INVOKE|{blockName}|{method}");
                        }
                        break;
                    }

                    case "SET_PROPERTY":
                    {
                        var blockName = Extract(a, "block");
                        var prop = NormalizePropertyName(Extract(a, "property"));
                        var type = Extract(a, "type");
                        var value = Extract(a, "value");

                        if (string.IsNullOrEmpty(type) || type == "0")
                            type = InferPropertyType(prop, value);

                        if (type == "color" || prop == "Color") value = NormalizeColorValue(value);
                        else if (type == "float") value = ClampPropertyValue(prop, value);

                        commands.Add($"SET_PROP|{blockName}|{prop}|{type}|{value}");
                        break;
                    }

                    case "GET_PROPERTY":
                    {
                        var blockName = Extract(a, "block");
                        var prop = NormalizePropertyName(Extract(a, "property"));
                        commands.Add($"GET_PROP|{blockName}|{prop}");
                        break;
                    }

                    case "LIST_PROPERTIES":
                    {
                        if (commands.Any(c => c.StartsWith("LIST_PROPS|"))) break;
                        var blockName = Extract(a, "block");
                        commands.Add($"LIST_PROPS|{blockName}");
                        break;
                    }

                    case "THRUST":
                    {
                        var axis = Extract(a, "axis");
                        var value = ClampPropertyValue("ThrustOverridePercentage", Extract(a, "value"));
                        commands.Add($"THRUST|{axis}|{value}");
                        break;
                    }

                    case "GYRO":
                    {
                        var p = Extract(a, "pitch");
                        var y = Extract(a, "yaw");
                        var r = Extract(a, "roll");
                        commands.Add($"GYRO|{p}|{y}|{r}");
                        break;
                    }

                    case "STOP":
                        commands.Add("STOP");
                        break;

                    case "LIGHTS":
                    {
                        var onVal = Extract(a, "on");
                        var on = onVal.Equals("true", StringComparison.OrdinalIgnoreCase) ? "true" : "false";
                        commands.Add($"LIGHTS|{on}");
                        break;
                    }

                    case "QUERY":
                    {
                        var text = Extract(a, "text");
                        localFeedback.Add("OK|" + AnswerQuery(text, grid));
                        break;
                    }

                    case "ALERTS":
                    {
                        var enabledVal = Extract(a, "enabled");
                        bool enable = enabledVal.Equals("true", StringComparison.OrdinalIgnoreCase);
                        _alertsEnabled = enable;
                        if (!enable) _alertCooldowns.Clear();
                        localFeedback.Add(enable
                            ? "OK|Sistema de alertas proactivas activado"
                            : "OK|Sistema de alertas proactivas desactivado");
                        break;
                    }

                    case "REPORT_STATUS":
                        localFeedback.Add("OK|" + BuildFullShipReport(grid));
                        break;

                    case "REPORT_DAMAGE":
                        localFeedback.Add("OK|" + BuildDamageReport(grid));
                        break;

                    default:
                        localFeedback.Add($"ERR|Acción desconocida: {act}");
                        break;
                }
            }

            if (commands.Count > 0)
            {
                sentToPb = SendBatchToPb(commands, grid.DisplayName);
                if (sentToPb)
                {
                    _pendingLocalNotes.Clear();
                    _pendingLocalNotes.AddRange(localFeedback);
                }
                else
                {
                    localFeedback.Add("ERR|No se pudo contactar con el bloque [AI_CTRL]");
                }
            }

            return localFeedback;
        }

        private string DepositAllPlayerItems(MyCubeGrid grid, string dstBlockName)
        {
            try
            {
                var character = MySession.Static?.LocalHumanPlayer?.Character;
                if (character == null) return "ERR|Personaje no disponible";

                var playerInv = character.GetInventory() as IMyInventory;
                if (playerInv == null || playerInv.ItemCount == 0)
                    return "OK|Tu inventario ya estaba vacío";

                var targets = new List<IMyInventory>();
                if (!dstBlockName.Equals("auto", StringComparison.OrdinalIgnoreCase))
                {
                    var specific = FindBlockInGrid(grid, dstBlockName);
                    if (specific != null && specific.HasInventory)
                    {
                        var inv = specific.GetInventory(0) as IMyInventory;
                        if (inv != null) targets.Add(inv);
                    }
                }

                foreach (var b in GetConstructBlocks(grid))
                {
                    if (b is IMyCargoContainer && b.HasInventory)
                    {
                        var inv = b.GetInventory(0) as IMyInventory;
                        if (inv != null && !targets.Contains(inv)) targets.Add(inv);
                    }
                }

                if (targets.Count == 0)
                    return "ERR|No hay contenedores de carga disponibles en la nave";

                int movedStacks = 0;
                for (int i = playerInv.ItemCount - 1; i >= 0; i--)
                {
                    var item = playerInv.GetItemAt(i);
                    if (item == null) continue;
                    string sub = item.Value.Type.SubtypeId.ToString();
                    // No guardar herramientas ni armas ni botellas equipadas
                    if (sub.Contains("Item") || sub.Contains("Bottle")) continue;

                    foreach (var dstInv in targets)
                    {
                        if (playerInv.TransferItemTo(dstInv, i, null, true, item.Value.Amount))
                        {
                            movedStacks++;
                            break;
                        }
                    }
                }

                return movedStacks > 0
                    ? $"OK|Guardados {movedStacks} lotes de materiales en los contenedores de la nave"
                    : "OK|No tenías materiales sueltos para guardar (herramientas y botellas conservadas)";
            }
            catch (Exception ex) { return $"ERR|Error al depositar: {ex.Message}"; }
        }

        private string GiveItemsToPlayer(MyCubeGrid grid, string itemSub, float amount)
        {
            try
            {
                var character = MySession.Static?.LocalHumanPlayer?.Character;
                if (character == null) return "ERR|Personaje no disponible";

                var playerInv = character.GetInventory() as IMyInventory;
                if (playerInv == null) return "ERR|Inventario del personaje no disponible";

                MyFixedPoint remaining = (MyFixedPoint)amount;
                MyFixedPoint movedTotal = 0;

                foreach (var b in GetConstructBlocks(grid))
                {
                    if (remaining <= 0) break;
                    if (!b.HasInventory) continue;

                    var srcInv = b.GetInventory(b.InventoryCount - 1) as IMyInventory;
                    if (srcInv == null) continue;

                    for (int i = srcInv.ItemCount - 1; i >= 0 && remaining > 0; i--)
                    {
                        var it = srcInv.GetItemAt(i);
                        if (it == null) continue;
                        string sub = it.Value.Type.SubtypeId.ToString();
                        if (!sub.Equals(itemSub, StringComparison.OrdinalIgnoreCase) &&
                            sub.IndexOf(itemSub, StringComparison.OrdinalIgnoreCase) < 0) continue;

                        MyFixedPoint toMove = it.Value.Amount < remaining ? it.Value.Amount : remaining;
                        if (srcInv.TransferItemTo(playerInv, i, null, true, toMove))
                        {
                            movedTotal += toMove;
                            remaining -= toMove;
                        }
                    }
                }

                return movedTotal > 0
                    ? $"OK|Transferidos {(double)movedTotal:0.##}x {itemSub} a tu inventario"
                    : $"ERR|No encontré '{itemSub}' en los contenedores de la nave";
            }
            catch (Exception ex) { return $"ERR|Error al extraer ítems: {ex.Message}"; }
        }

        private static void ApplyPowerProfile(MyCubeGrid grid, string mode, List<string> commands, List<string> localFeedback)
        {
            int count = 0;
            foreach (var b in GetConstructBlocks(grid))
            {
                var tb = b as IMyTerminalBlock;
                if (tb == null || string.IsNullOrEmpty(tb.CustomName) || IsProtectedPb(b)) continue;

                if (mode == "combat" || mode == "combate")
                {
                    if (b is IMyLargeTurretBase || b is IMySmallGatlingGun || b is IMySmallMissileLauncher || b is IMyReactor)
                    {
                        commands.Add($"INVOKE|{tb.CustomName}|TurnOn");
                        count++;
                    }
                    else if (b is IMyBatteryBlock)
                    {
                        commands.Add($"SET_PROP|{tb.CustomName}|ChargeMode|enum|Auto");
                        count++;
                    }
                    else if (b is IMyRefinery || b is IMyAssembler)
                    {
                        commands.Add($"INVOKE|{tb.CustomName}|TurnOff");
                        count++;
                    }
                }
                else if (mode == "save" || mode == "ahorro" || mode == "eco")
                {
                    if (b is IMyRefinery || b is IMyAssembler || b is IMyShipWelder || b is IMyShipGrinder || b is IMyShipDrill)
                    {
                        commands.Add($"INVOKE|{tb.CustomName}|TurnOff");
                        count++;
                    }
                    else if (b is IMyBatteryBlock)
                    {
                        commands.Add($"SET_PROP|{tb.CustomName}|ChargeMode|enum|Auto");
                        count++;
                    }
                }
                else
                {
                    if (b is IMyRefinery || b is IMyAssembler || b is IMyReactor || b is IMyGasGenerator)
                    {
                        commands.Add($"INVOKE|{tb.CustomName}|TurnOn");
                        count++;
                    }
                }
            }

            if (count == 0)
                localFeedback.Add("ERR|No encontré sistemas modificables para ese perfil");
            else
                localFeedback.Add($"OK|Perfil '{mode}' aplicado sobre {count} sistemas");
        }

        private static string BuildFullShipReport(MyCubeGrid grid)
        {
            float batCur = 0f, batMax = 0f, powOut = 0f, powMax = 0f;
            double h2Cur = 0, h2Cap = 0, o2Cur = 0, o2Cap = 0;
            int damaged = 0, totalVents = 0, pressurizedVents = 0;

            foreach (var b in GetConstructBlocks(grid))
            {
                if (b.SlimBlock != null && !b.SlimBlock.IsFullIntegrity) damaged++;

                if (b is IMyBatteryBlock bat)
                {
                    batCur += bat.CurrentStoredPower;
                    batMax += bat.MaxStoredPower;
                    powOut += bat.CurrentOutput;
                    powMax += bat.MaxOutput;
                }
                else if (b is IMyPowerProducer prod)
                {
                    powOut += prod.CurrentOutput;
                    powMax += prod.MaxOutput;
                }
                else if (b is IMyGasTank tank)
                {
                    string sub = "";
                    try { sub = b.BlockDefinition.Id.SubtypeName ?? ""; } catch { }
                    if (sub.IndexOf("Hydrogen", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        h2Cap += tank.Capacity;
                        h2Cur += tank.Capacity * tank.FilledRatio;
                    }
                    else
                    {
                        o2Cap += tank.Capacity;
                        o2Cur += tank.Capacity * tank.FilledRatio;
                    }
                }
                else if (b is IMyAirVent vent)
                {
                    totalVents++;
                    if (vent.CanPressurize && vent.GetOxygenLevel() > 0.5f) pressurizedVents++;
                }
            }

            var parts = new List<string>();
            if (batMax > 0f) parts.Add($"Baterías: {(batCur / batMax * 100f):0}% ({batCur:0.0}/{batMax:0.0} MWh)");
            if (powMax > 0f) parts.Add($"Potencia: {powOut:0.00}/{powMax:0.00} MW");
            if (h2Cap > 0) parts.Add($"H2: {(h2Cur / h2Cap * 100.0):0}%");
            if (o2Cap > 0) parts.Add($"O2: {(o2Cur / o2Cap * 100.0):0}%");
            if (totalVents > 0) parts.Add($"Presurización: {pressurizedVents}/{totalVents} zonas OK");
            parts.Add(damaged == 0 ? "Sin daños estructurales" : $"{damaged} bloques dañados");

            return string.Join(" | ", parts);
        }

        private static string BuildDamageReport(MyCubeGrid grid)
        {
            var damagedList = new List<string>();
            foreach (var b in GetConstructBlocks(grid))
            {
                if (b.SlimBlock != null && !b.SlimBlock.IsFullIntegrity)
                {
                    var tb = b as IMyTerminalBlock;
                    string name = !string.IsNullOrEmpty(tb?.CustomName) ? tb.CustomName : b.BlockDefinition.Id.SubtypeName;
                    float hp = (b.SlimBlock.Integrity / b.SlimBlock.MaxIntegrity) * 100f;
                    float missing = 100f - hp;
                    string tag = b.IsFunctional ? $"daño {missing:0}%" : $"INOPERATIVO, {hp:0}% construido";
                    damagedList.Add($"{name} ({tag})");
                }
            }
            if (damagedList.Count == 0)
                return "Todos los bloques funcionales están al 100% de integridad";

            var shown = damagedList.Take(8);
            string extra = damagedList.Count > 8 ? $" y {damagedList.Count - 8} más" : "";
            return $"Bloques con daños o incompletos ({damagedList.Count}): {string.Join(", ", shown)}{extra}";
        }

        private static string InferPropertyType(string prop, string value)
        {
            if (prop == "Color") return "color";
            if (prop == "Name") return "string";
            if (prop == "ChargeMode") return "enum";
            if (value.Equals("true", StringComparison.OrdinalIgnoreCase) || value.Equals("false", StringComparison.OrdinalIgnoreCase))
                return "bool";
            return "float";
        }

        private bool SendBatchToPb(List<string> commands, string targetGrid)
        {
            if (commands == null || commands.Count == 0) return false;
            try
            {
                var (pb, grid) = FindTarget(targetGrid);
                if (pb == null || grid == null || !IsInSuitRange(grid)) return false;

                if (commands.Count > MaxBatchSize)
                    commands = commands.Take(MaxBatchSize).ToList();

                var batched = string.Join(";", commands);
                pb.CustomData = batched;
                _lastPb = pb;
                _lastSentPayload = batched;
                _lastSentGrid = grid.DisplayName;
                Dbg($"Enviado ({commands.Count}) a '{grid.DisplayName}': {batched}");
                return true;
            }
            catch (Exception ex) { Dbg("ERROR SendBatchToPb: " + ex); return false; }
        }

        private void PollStateFromLastPb()
        {
            try
            {
                if (_lastPb == null || _lastPb.CubeGrid == null) return;
                var pbData = _lastPb.CustomData;
                if (string.IsNullOrEmpty(pbData) || !pbData.StartsWith("RES|")) return;

                _lastPb.CustomData = "";
                Dbg($"RES recibido: {pbData}");

                var entries = pbData.Substring(4).Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
                var combined = new List<string>(_pendingLocalNotes);
                _pendingLocalNotes.Clear();
                combined.AddRange(entries);

                FormatAndShowResponse(combined);
            }
            catch (Exception ex) { Dbg("ERROR PollStateFromLastPb: " + ex); }
        }

        private void FormatAndShowResponse(List<string> allEntries)
        {
            var oks = new List<string>();
            var errs = new List<string>();

            foreach (var entry in allEntries)
            {
                var idx = entry.IndexOf('|');
                if (idx < 0) continue;

                var status = entry.Substring(0, idx);
                var detail = entry.Substring(idx + 1).Trim();

                if (status == "NONE")
                {
                    ShowChat(detail);
                    return;
                }
                if (status == "OK") oks.Add(detail);
                else if (status == "ERR") errs.Add(detail);
            }

            if (oks.Count == 0 && errs.Count == 0) return;

            var summaryParts = new List<string>();
            if (oks.Count > 0) summaryParts.Add("Completado: " + string.Join("; ", oks));
            if (errs.Count > 0) summaryParts.Add("Errores: " + string.Join("; ", errs));

            string rawResults = string.Join(" | ", summaryParts);
            string orderSnapshot = _lastOrderText;
            string shipSnapshot = _lastShipSummary;

            Task.Run(() =>
            {
                string narrated = NarrateExecution(orderSnapshot, rawResults, shipSnapshot);
                _outputQueue.Enqueue((narrated, null));
            });
        }

        private string AnswerQuery(string question, MyCubeGrid grid)
        {
            var lower = (question ?? "").ToLowerInvariant();
            if (lower.Contains("batería") || lower.Contains("bateria") || lower.Contains("battery"))
            {
                foreach (var b in GetConstructBlocks(grid))
                {
                    if (b is IMyBatteryBlock batt)
                    {
                        var tb = b as IMyTerminalBlock;
                        return $"{tb?.CustomName}: {batt.CurrentStoredPower:0.0} / {batt.MaxStoredPower:0.0} MWh";
                    }
                }
            }
            if (lower.Contains("luz") || lower.Contains("light"))
            {
                int on = 0, total = 0;
                foreach (var b in GetConstructBlocks(grid))
                {
                    if (b is IMyLightingBlock light)
                    {
                        total++;
                        if (light.Enabled) on++;
                    }
                }
                return $"Luces: {on}/{total} encendidas";
            }
            if (lower.Contains("propulsor") || lower.Contains("thruster"))
            {
                int on = 0, total = 0;
                foreach (var b in GetConstructBlocks(grid))
                {
                    if (b is IMyThrust t)
                    {
                        total++;
                        if (t.ThrustOverridePercentage > 0) on++;
                    }
                }
                return $"Propulsores: {on}/{total} con empuje";
            }
            return "No tengo información sobre eso";
        }

        private MyCubeBlock FindBlockInGrid(MyCubeGrid grid, string name)
        {
            foreach (var b in GetConstructBlocks(grid))
            {
                var tb = b as IMyTerminalBlock;
                if (tb != null && (tb.CustomName ?? "").Equals(name, StringComparison.OrdinalIgnoreCase))
                    return b;
            }
            foreach (var b in GetConstructBlocks(grid))
            {
                string subtype = "";
                try { subtype = b.BlockDefinition.Id.SubtypeName ?? ""; } catch { }
                if (subtype.Equals(name, StringComparison.OrdinalIgnoreCase))
                    return b;
            }
            foreach (var b in GetConstructBlocks(grid))
            {
                var tb = b as IMyTerminalBlock;
                if (tb != null && (tb.CustomName ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
                    return b;
            }
            return null;
        }

        private static bool BlockImplementsInterface(MyCubeBlock block, string interfaceName)
        {
            foreach (var iface in block.GetType().GetInterfaces())
                if (iface.Name == interfaceName) return true;
            return false;
        }

        private bool ValidateInvoke(MyCubeGrid grid, string blockName, string method, out string error)
        {
            error = null;
            var block = FindBlockInGrid(grid, blockName);
            if (block == null)
            {
                error = $"Bloque '{blockName}' no encontrado en '{grid.DisplayName}'";
                return false;
            }
            if (!MethodCatalog.TryGetValue(method, out var ifaceName))
            {
                error = $"Método '{method}' desconocido";
                return false;
            }
            if (!BlockImplementsInterface(block, ifaceName))
            {
                var sub = "";
                try { sub = block.BlockDefinition.Id.SubtypeName ?? ""; } catch { }
                error = $"Bloque '{blockName}' ({sub}) no soporta '{method}'";
                return false;
            }
            return true;
        }

        private void ShowBlockList(string targetGrid)
        {
            try
            {
                var (pb, grid) = FindTarget(targetGrid);
                if (grid == null)
                {
                    Dbg($"LIST_BLOCKS: no se encontró grid (target='{targetGrid ?? "(auto)"}')");
                    ShowChat("No se encontró la grid objetivo");
                    return;
                }

                var blocks = new List<(string name, string subtype, bool? enabled, bool isControl)>();
                foreach (var b in GetConstructBlocks(grid))
                {
                    var tb = b as IMyTerminalBlock;
                    if (tb == null) continue;
                    string subtype = "?";
                    try { subtype = b.BlockDefinition.Id.SubtypeName ?? "?"; } catch { }
                    string name = string.IsNullOrEmpty(tb.CustomName) ? subtype : tb.CustomName;
                    bool? enabled = null;
                    var func = b as IMyFunctionalBlock;
                    if (func != null) enabled = func.Enabled;
                    bool isControl = IsProtectedPb(b);
                    blocks.Add((name, subtype, enabled, isControl));
                }

                Dbg($"LIST_BLOCKS: grid '{grid.DisplayName}', {blocks.Count} bloques");
                ShowChat($"Bloques en '{grid.DisplayName}' ({blocks.Count}):");

                int n = 0;
                foreach (var (name, subtype, enabled, isControl) in blocks)
                {
                    n++;
                    if (n > 15) { ShowChat($"... y {blocks.Count - 15} más"); break; }
                    string state;
                    if (enabled == null) state = "(no funcional)";
                    else state = enabled.Value ? "ON" : "OFF";
                    if (isControl) state += " [CONTROL]";
                    ShowChat($"{n}. {name} [{subtype}] {state}");
                }
            }
            catch (Exception ex) { Dbg("ERROR ShowBlockList: " + ex); }
        }
    }
}
