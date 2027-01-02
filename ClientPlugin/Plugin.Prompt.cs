using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Sandbox.ModAPI;
using VRage.Utils;

namespace ClientPlugin
{
    public partial class Plugin
    {
        private static readonly Dictionary<string, string> MethodCatalog = new()
        {
            ["StartCountdown"] = "IMyTimerBlock",
            ["StopCountdown"]  = "IMyTimerBlock",
            ["Trigger"]        = "IMyTimerBlock",
            ["Connect"]        = "IMyShipConnector",
            ["Disconnect"]     = "IMyShipConnector",
            ["OpenDoor"]       = "IMyDoor",
            ["CloseDoor"]      = "IMyDoor",
            ["Open"]           = "IMyDoor",
            ["Close"]          = "IMyDoor",
            ["Extend"]         = "IMyPistonBase",
            ["Retract"]        = "IMyPistonBase",
            ["Reverse"]        = "IMyTerminalBlock",
            ["Attach"]         = "IMyMotorStator",
            ["Detach"]         = "IMyMotorStator",
            ["Lock"]           = "IMyLandingGear",
            ["Unlock"]         = "IMyLandingGear",
            ["Jump"]           = "IMyJumpDrive",
            ["ShootOnce"]      = "IMyUserControllableGun",
            ["Shoot"]          = "IMyUserControllableGun",
            ["StopShoot"]      = "IMyUserControllableGun",
            ["Toggle"]         = "IMyFunctionalBlock",
            ["TurnOn"]         = "IMyFunctionalBlock",
            ["TurnOff"]        = "IMyFunctionalBlock",
            ["Enable"]         = "IMyFunctionalBlock",
            ["Disable"]        = "IMyFunctionalBlock",
        };

        private static readonly HashSet<string> StopWords = new()
        {
            "the", "and", "for", "with", "this", "that",
            "todas", "todos", "todo", "las", "los", "una", "uno", "del", "que",
            "por", "para", "con", "como", "pero", "muy", "mas", "más", "hay",
            "ver", "les", "sus", "mis", "tus", "esta", "este", "esto", "estos",
            "estas", "esos", "esas", "aqui", "aquí", "alli", "allí", "alla",
            "allá", "ahi", "ahí", "donde", "cuando", "pues", "porque", "aunque",
            "sino", "solo", "sólo", "tan", "tanto", "poco", "nada", "nadie",
            "nunca", "siempre", "tambien", "también", "tampoco", "ademas",
            "además", "encima", "debajo", "antes", "despues", "después", "luego",
            "pronto", "tarde", "ahora", "entonces", "mientras", "cuanto",
            "cuanta", "cuantos", "cuantas", "cual", "cuales", "quien", "quienes",
            "adonde", "desde", "hasta", "hacia", "segun", "según", "durante",
            "mediante", "excepto", "salvo", "incluso", "menos", "igual",
            "distinto", "diferente", "mismo", "propia", "propio", "tal", "tales",
            "apaga", "apagar", "enciende", "encender", "prende", "prender",
            "turn", "off", "on", "sube", "baja", "arranca", "deten", "detener",
            "para", "parar", "activa", "activar", "desactiva", "desactivar",
            "pon", "poner", "quita", "quitar", "abre", "abrir", "cierra",
            "cerrar", "inicia", "iniciar", "lanza", "lanzar", "haz", "hacer",
            "encendidos", "encendidas", "apagados", "apagadas", "estan", "están",
            "muestra", "mostrar", "oculta", "ocultar",
        };

        private static readonly Dictionary<string, string> ColorMap = new()
        {
            ["red"] = "1,0,0", ["rojo"] = "1,0,0",
            ["green"] = "0,1,0", ["verde"] = "0,1,0",
            ["blue"] = "0,0,1", ["azul"] = "0,0,1",
            ["white"] = "1,1,1", ["blanco"] = "1,1,1",
            ["yellow"] = "1,1,0", ["amarillo"] = "1,1,0",
            ["orange"] = "1,0.5,0", ["naranja"] = "1,0.5,0",
            ["purple"] = "0.5,0,0.5", ["morado"] = "0.5,0,0.5",
            ["violeta"] = "0.5,0,0.5", ["violet"] = "0.5,0,0.5",
            ["cyan"] = "0,1,1", ["cian"] = "0,1,1",
            ["magenta"] = "1,0,1",
            ["black"] = "0,0,0", ["negro"] = "0,0,0",
            ["rosado"] = "1,0.75,0.8",
            ["rosa"] = "1,0.75,0.8",
            ["celeste"] = "0.5,0.75,1",
            ["marron"] = "0.6,0.4,0.2",
            ["marrón"] = "0.6,0.4,0.2",
        };

        private static readonly object _dbgLock = new object();
        private static System.IO.StreamWriter _dbgWriter;
        private static DateTime _dbgLastFlushUtc = DateTime.MinValue;

        private static void Dbg(string msg)
        {
            try
            {
                lock (_dbgLock)
                {
                    if (_dbgWriter == null)
                        _dbgWriter = new System.IO.StreamWriter(DebugLog, append: true) { AutoFlush = false };
                    _dbgWriter.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {msg}");
                    var nowUtc = DateTime.UtcNow;
                    if ((nowUtc - _dbgLastFlushUtc).TotalMilliseconds >= 250)
                    {
                        _dbgWriter.Flush();
                        _dbgLastFlushUtc = nowUtc;
                    }
                }
            }
            catch { }
            try { MyLog.Default.WriteLineAndConsole("SeAiController: " + msg); } catch { }
        }

        private static readonly object _chatDedupLock = new object();
        private static string _lastChatDedupKey = "";
        private static DateTime _lastChatDedupUtc = DateTime.MinValue;

        private static void ShowChat(string msg, string sender = null)
        {
            try
            {
                if (MyAPIGateway.Utilities != null)
                {
                    string clean = (msg ?? "").Trim();
                    if (clean.StartsWith("SeAI:", StringComparison.OrdinalIgnoreCase))
                        clean = clean.Substring(5).Trim();
                    if (clean.Length == 0) return;

                    string shipName = string.IsNullOrWhiteSpace(sender) ? "SeAI" : sender.Trim();
                    string dedupKey = shipName + "|" + clean.ToLowerInvariant();
                    var now = DateTime.UtcNow;
                    lock (_chatDedupLock)
                    {
                        if (dedupKey == _lastChatDedupKey && (now - _lastChatDedupUtc).TotalSeconds < 2.5)
                            return;
                        _lastChatDedupKey = dedupKey;
                        _lastChatDedupUtc = now;
                    }

                    MyAPIGateway.Utilities.ShowMessage(shipName, clean);
                }
            }
            catch { }
        }
    }
}
