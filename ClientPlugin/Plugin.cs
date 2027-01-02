using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using Sandbox.ModAPI.Ingame;
using VRage.Game.ModAPI;
using VRage.Plugins;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin
{
    public partial class Plugin : IPlugin
    {
        public const string Name = "SeAiController";

        private static readonly string PluginDir =
            Path.GetDirectoryName(typeof(Plugin).Assembly.Location) ?? ".";

        private static readonly string ModelPath =
            Path.Combine(PluginDir, "models", "gguf");

        private static readonly string DebugLog =
            Path.Combine(PluginDir, "seai_debug.log");

        private bool _ready;
        private const string PbName = "[AI_CTRL]";
        private const float SuitAntennaRange = 200f;
        private const int MaxBatchSize = 50;

        private class Order { public string Text; public string TargetGrid; }
        private readonly ConcurrentQueue<Order> _inputQueue = new();
        private readonly ConcurrentQueue<(string text, string targetGrid)> _outputQueue = new();
        private readonly ConcurrentQueue<(string planJson, string orderText, string targetGrid, int step, string observations)> _planQueue = new();

        private volatile bool _inferenceBusy;
        private bool _chatSubscribed;
        private bool _dumped;
        private readonly Dictionary<long, Sandbox.ModAPI.Ingame.IMyProgrammableBlock> _pbByGrid = new();
        private long _currentPbGridId;

        private Sandbox.ModAPI.Ingame.IMyProgrammableBlock _lastPb
        {
            get
            {
                if (_currentPbGridId != 0 && _pbByGrid.TryGetValue(_currentPbGridId, out var cur))
                    return cur;
                foreach (var kv in _pbByGrid)
                    return kv.Value;
                return null;
            }
            set
            {
                if (value == null)
                {
                    if (_currentPbGridId != 0)
                        _pbByGrid.Remove(_currentPbGridId);
                    _currentPbGridId = 0;
                }
                else if (value.CubeGrid != null)
                {
                    long gid = value.CubeGrid.EntityId;
                    _pbByGrid[gid] = value;
                    _currentPbGridId = gid;
                }
            }
        }
        private string _lastSentPayload, _lastSentGrid;
        private readonly Dictionary<string, string> _stateCache = new();

        public Plugin() { Dbg("Constructor ejecutado"); }

        public void Init(object gameInstance)
        {
            Dbg("Init ejecutado");
            Dbg($"PluginDir: {PluginDir}");
            Dbg($"ModelPath: {ModelPath}");

            try
            {
                Dbg("Cargando modelo GGUF con LLamaSharp (Vulkan/CUDA)...");
                LoadModelManual();
                _ready = true;
                Dbg("Modelo GGUF y contexto cargados.");
            }
            catch (Exception ex) { Dbg("ERROR Init: " + ex); }
            TrySubscribeChat();
        }

        private void TrySubscribeChat()
        {
            if (_chatSubscribed) return;
            if (MyAPIGateway.Utilities == null) return;
            try
            {
                MyAPIGateway.Utilities.MessageEntered += OnMessageEntered;
                _chatSubscribed = true;
                Dbg("Suscrito al chat. Prefijos: 'ai ' o 'ia '");
            }
            catch (Exception ex) { Dbg("ERROR suscripción chat: " + ex); }
        }

        private void OnMessageEntered(string messageText, ref bool sendToOthers)
        {
            if (string.IsNullOrEmpty(messageText)) return;
            string order = null;
            if (messageText.StartsWith("ai ", StringComparison.OrdinalIgnoreCase)) order = messageText.Substring(3);
            else if (messageText.StartsWith("ia ", StringComparison.OrdinalIgnoreCase)) order = messageText.Substring(3);
            else return;
            sendToOthers = false;
            order = order.Trim();
            if (order.Length == 0) return;

            var shipMatches = System.Text.RegularExpressions.Regex.Matches(order, @"(?<!\S)@([^\s,;:]+)");
            if (shipMatches.Count >= 2)
            {
                int enqueued = 0;
                for (int i = 0; i < shipMatches.Count; i++)
                {
                    var m = shipMatches[i];
                    string segTarget = m.Groups[1].Value.Trim();
                    int textStart = m.Index + m.Length;
                    int textEnd = (i + 1 < shipMatches.Count) ? shipMatches[i + 1].Index : order.Length;
                    string segText = order.Substring(textStart, textEnd - textStart).Trim();
                    segText = System.Text.RegularExpressions.Regex.Replace(
                        segText,
                        @"(?:[,;:.\s]+\b(?:y|e|luego|despues|despu\u00e9s|ademas|adem\u00e1s|and|then)\b|[,;:\s]+)+$",
                        "",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
                    if (segText.Length == 0) continue;
                    _inputQueue.Enqueue(new Order { Text = segText, TargetGrid = segTarget });
                    enqueued++;
                    Dbg($"Orden[{enqueued}/{shipMatches.Count}]: \"{segText}\" @{segTarget}");
                }
                if (enqueued > 0) return;
            }

            string targetGrid = null;
            if (order.StartsWith("@"))
            {
                int space = order.IndexOf(' ');
                if (space > 1) { targetGrid = order.Substring(1, space - 1).Trim(); order = order.Substring(space + 1).Trim(); }
            }
            if (order.Length == 0) return;
            _inputQueue.Enqueue(new Order { Text = order, TargetGrid = targetGrid });
            Dbg($"Orden: \"{order}\" @{(targetGrid ?? "(auto)")}");
        }

        private static bool IsEmergencyStopCommand(string text)
        {
            string clean = RemoveAccents((text ?? "").Trim().ToLowerInvariant());
            if (clean == "alto" || clean == "detente" || clean == "para" ||
                clean == "parar" || clean == "stop" || clean == "frena")
                return true;
            if (clean.StartsWith("alto ") || clean.StartsWith("para ") ||
                clean.StartsWith("parar ") || clean.StartsWith("detente "))
                return true;
            return false;
        }

        public void Update()
        {
            if (!_ready) return;
            if (MyAPIGateway.Session == null)
            {
                if (_activeFlights.Count > 0 || _missionsByGrid.Count > 0 || _combatStates.Count > 0) { StopAllActiveAi(); _combatStates.Clear(); }
                return;
            }
            if (MyAPIGateway.Input == null) return;
            if (MyAPIGateway.Session.Player == null) return;

            if (!_dumped) { _dumped = true; DumpGridsAndPbs(); }
            TrySubscribeChat();

            try
            {
                PollStateFromLastPb();
                ProcessNativeAiFlightMonitor();
                TickAllCombatShips60Hz();
                ProcessActiveSequences();
                ProcessActiveMission();
                CheckGridAlerts();

                if (_inputQueue.TryPeek(out var peekOrd) && IsEmergencyStopCommand(peekOrd.Text))
                {
                    _inputQueue.TryDequeue(out var stopOrd);
                    var (_, stopGrid) = FindTarget(stopOrd.TargetGrid);
                    AbortMission("SeAI: Parada de emergencia ejecutada. Sistemas estabilizados.");
                    if (stopGrid != null)
                        SendBatchToPb(new List<string> { "STOP" }, stopGrid.DisplayName);
                    return;
                }

                if (!_inferenceBusy && _inputQueue.TryDequeue(out var ord))
                {
                    var text = ord.Text;
                    var targetGrid = ord.TargetGrid;
                    var (_, grid) = FindTarget(targetGrid);
                    string gridName = grid?.DisplayName;
                    long gridId = grid?.EntityId ?? 0;

                    string lowerTrim = RemoveAccents(text.Trim().ToLowerInvariant());
                    if (lowerTrim == "nueva charla" || lowerTrim == "olvida todo" || lowerTrim == "limpiar memoria" || lowerTrim == "reset")
                    {
                        ClearChatHistory("comando manual");
                        AbortMission("Memoria de conversación y tareas activas reiniciadas.");
                        return;
                    }
                    if (lowerTrim == "cancela secuencia" || lowerTrim == "cancelar secuencia" || lowerTrim == "detener secuencia" || lowerTrim == "abortar")
                    {
                        int cancelled = _activeSequences.Count + (_mission != null ? 1 : 0);
                        AbortMission(cancelled > 0 ? $"Tareas y secuencias canceladas ({cancelled})." : "No había tareas activas.");
                        if (grid != null)
                            SendBatchToPb(new List<string> { "STOP" }, grid.DisplayName);
                        return;
                    }

                    _lastOrderText = text;
                    _lastShipSummary = grid != null ? BuildFullShipReport(grid) : "";

                    bool answeredLocally = false;
                    if (grid != null)
                    {
                        string localAnswer = TryAnswerLocalQuery(text, grid);
                        if (localAnswer != null)
                        {
                            Dbg($"[planner] respuesta local: {localAnswer}");
                            RecordChatTurn(gridId, text, $"SAY: {localAnswer}");
                            _outputQueue.Enqueue((localAnswer, gridName));
                            answeredLocally = true;
                        }
                    }

                    if (!answeredLocally && grid != null && TryStartLearnedSequence(text, grid, out string seqMsg))
                    {
                        Dbg($"[sequence] Secuencia aprendida iniciada: {seqMsg}");
                        RecordChatTurn(gridId, text, $"SEQUENCE: {seqMsg}");
                        _outputQueue.Enqueue((seqMsg, gridName));
                        answeredLocally = true;
                    }

                    if (!answeredLocally)
                    {
                        if (grid == null)
                        {
                            ShowChat("No hay ninguna nave o base activa dentro del alcance.");
                        }
                        else
                        {
                            StartMission(text, grid);
                        }
                    }
                }

                while (_planQueue.TryDequeue(out var plan))
                {
                    if (_inferenceBusy)
                    {
                        // Re-encolar y salir para no procesar mientras hay inferencia en curso
                        _planQueue.Enqueue(plan);
                        break;
                    }

                    var (_, grid) = FindTarget(plan.targetGrid);
                    if (grid != null)
                    {
                        _currentMissionGridId = grid.EntityId;
                        _currentFlightGridId = grid.EntityId;
                        _currentPbGridId = grid.EntityId;
                    }
                    if (grid == null)
                    {
                        AbortMission("No encontré ninguna grilla activa en rango, capitán.");
                        continue;
                    }

                    var newObs = TryExecuteInspectActions(plan.planJson, grid);
                    if (newObs.Count > 0 && plan.step < 3)
                    {
                        string combinedObs = string.IsNullOrWhiteSpace(plan.observations)
                            ? string.Join("\n", newObs)
                            : plan.observations + "\n" + string.Join("\n", newObs);

                        Dbg($"[react] Paso {plan.step} -> Observación: {string.Join(" | ", newObs)}");

                        // Guardar el plan original para que el siguiente paso del LLM sepa qué se pidió
                        // y no se pierda el resto de acciones no-inspect.
                        var remainingActions = ParseMultipleJsons(plan.planJson)
                            .Where(a => GetAction(a) != "INSPECT_BLOCK" && GetAction(a) != "INSPECT_INVENTORY")
                            .ToList();
                        if (remainingActions.Count > 0 && _mission != null)
                        {
                            foreach (var ra in remainingActions)
                                _mission.PendingStepJsons.Enqueue(ra);
                        }

                        _inferenceBusy = true;
                        string blocksList = BuildAgentEnvironmentContext(grid, plan.orderText);
                        long gridId = grid.EntityId;
                        int nextStep = plan.step + 1;

                        Task.Run(() =>
                        {
                            try
                            {
                                string nextJson = PlanActions(plan.orderText, blocksList, gridId, combinedObs);
                                _lastPlanJson = nextJson;
                                Dbg($"[planner step {nextStep}] {nextJson}");
                                _planQueue.Enqueue((nextJson, plan.orderText, plan.targetGrid, nextStep, combinedObs));
                            }
                            catch (Exception ex)
                            {
                                Dbg("ERROR react task: " + ex);
                                AbortMission("Error de inferencia en ReAct.");
                            }
                            finally { _inferenceBusy = false; }
                        });
                        continue;
                    }

                    var immediateResults = ExecutePlan(plan.planJson, grid, out bool sentToPb);
                    _lastExecutionResult = string.Join(" | ", immediateResults);
                    if (!sentToPb)
                    {
                        string summary = immediateResults.Count > 0
                            ? $"{plan.planJson} -> {_lastExecutionResult}"
                            : plan.planJson;
                        RecordChatTurn(grid.EntityId, plan.orderText, summary);
                    }
                    LogOrderSummary();
                    if (!sentToPb && immediateResults.Count > 0)
                        FormatAndShowResponse(immediateResults);
                }

                while (_outputQueue.TryDequeue(out var result))
                {
                    if (!string.IsNullOrEmpty(result.text)) ShowChat(result.text, result.targetGrid);
                }
            }
            catch (Exception ex) { Dbg("ERROR Update: " + ex.GetType().Name + ": " + ex.Message); }
        }

        private List<string> TryExecuteInspectActions(string json, MyCubeGrid grid)
        {
            var obs = new List<string>();
            var actions = ParseMultipleJsons(json);
            foreach (var a in actions)
            {
                var act = GetAction(a);
                if (act == "INSPECT_BLOCK")
                {
                    var blk = Extract(a, "block");
                    if (string.IsNullOrEmpty(blk) || blk == "0")
                    {
                        var arr = ExtractStringArray(a, "blocks");
                        if (arr.Count > 0) blk = arr[0];
                    }
                    obs.Add(InspectBlockSchemaAndValues(grid, blk));
                }
                else if (act == "INSPECT_INVENTORY")
                {
                    var blk = Extract(a, "block");
                    if (string.IsNullOrEmpty(blk) || blk == "0") blk = "ALL";
                    obs.Add(InspectBlockInventory(grid, blk));
                }
            }
            return obs;
        }

        private void DumpGridsAndPbs()
        {
            try
            {
                int grids = 0, pbs = 0;
                foreach (var entity in MyEntities.GetEntities())
                {
                    if (entity is MyCubeGrid grid)
                    {
                        grids++;
                        foreach (var block in GetConstructBlocks(grid))
                        {
                            if (block is Sandbox.ModAPI.Ingame.IMyProgrammableBlock pb)
                            {
                                pbs++;
                                Dbg($"PB: '{pb.CustomName}' en '{grid.DisplayName}' (IsStatic={grid.IsStatic})");
                            }
                        }
                    }
                }
                Dbg($"Total: {grids} grids, {pbs} PB(s)");
            }
            catch (Exception ex) { Dbg("ERROR DumpGridsAndPbs: " + ex); }
        }

        private void StopAllActiveAi()
        {
            var gids = new HashSet<long>(_activeFlights.Keys);
            foreach (var gid in _missionsByGrid.Keys) gids.Add(gid);
            foreach (var gid in gids)
            {
                try
                {
                    var grid = Sandbox.Game.Entities.MyEntities.GetEntityById(gid) as Sandbox.Game.Entities.MyCubeGrid;
                    if (grid != null) StopNativeAi(grid);
                }
                catch { }
            }
            _activeFlights.Clear();
            _missionsByGrid.Clear();
            _autoModeByGrid.Clear();
            _activeSequences.Clear();
            _currentFlightGridId = 0;
            _currentMissionGridId = 0;
        }

        public void Dispose()
        {
            StopAllActiveAi();
            if (_chatSubscribed) { try { MyAPIGateway.Utilities.MessageEntered -= OnMessageEntered; } catch { } _chatSubscribed = false; }
            DisposeInference();
            Dbg("Plugin desechado");
        }
    }
}
