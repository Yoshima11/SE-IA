using System.Collections.Generic;
using System.IO;
using System;
using Sandbox.Game;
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
            ["Reverse"]        = "IMyPistonBase",
            ["Attach"]         = "IMyMotorStator",
            ["Detach"]         = "IMyMotorStator",
            ["Lock"]           = "IMyLandingGear",
            ["Unlock"]         = "IMyLandingGear",
            ["Toggle"]         = "IMyFunctionalBlock",
            ["TurnOn"]         = "IMyFunctionalBlock",
            ["TurnOff"]        = "IMyFunctionalBlock",
            ["Enable"]         = "IMyFunctionalBlock",
            ["Disable"]        = "IMyFunctionalBlock",
        };

        private const string SystemPrompt =
            "You are the AI controller in Space Engineers. Respond with ONLY JSON, no text, no markdown.\n" +
            "When a 'Blocks:' list is shown, use the EXACT block names from it. Never invent names.\n" +
            "For multi-block actions, emit ONE JSON per block (newline-separated). Same action+method for all.\n" +
            "Available actions:\n" +
            "{\"action\":\"THRUST\",\"axis\":\"forward|backward|left|right|up|down\",\"value\":0.0-1.0}\n" +
            "{\"action\":\"GYRO\",\"pitch\":-1.0,\"yaw\":-1.0,\"roll\":-1.0}\n" +
            "{\"action\":\"STOP\"}\n" +
            "{\"action\":\"LIGHTS\",\"on\":true|false}\n" +
            "{\"action\":\"INVOKE\",\"block\":\"<name>\",\"method\":\"TurnOn|TurnOff|Toggle|StartCountdown|StopCountdown|Connect|Disconnect|Lock|Unlock|OpenDoor|CloseDoor|Extend|Retract|Attach|Detach\"}\n" +
            "{\"action\":\"SET_PROPERTY\",\"block\":\"<name>\",\"property\":\"<id>\",\"type\":\"bool|float|color|enum|string\",\"value\":\"<v>\"}\n" +
            "{\"action\":\"GET_PROPERTY\",\"block\":\"<name>\",\"property\":\"<id>\"}\n" +
            "{\"action\":\"LIST_PROPERTIES\",\"block\":\"<name>\"}\n" +
            "{\"action\":\"LIST_BLOCKS\"}\n" +
            "{\"action\":\"NONE\"}\n" +
            "Properties:\n" +
            "ALL blocks: ShowOnHUD, ShowInTerminal, ShowInInventory, ShowInToolbarConfig (bool); Name (string)\n" +
            "Functional: OnOff (bool) — prefer INVOKE TurnOn/TurnOff\n" +
            "Lights: Color (color), Intensity (0-10), Falloff (0-1), Radius (0-160), BlinkIntervalSeconds (0-30), BlinkLength (0-1)\n" +
            "Thruster: ThrustOverridePercentage (0-1)\n" +
            "Battery: ChargeMode (enum: Auto|Recharge|Discharge); CurrentStoredPower (read-only, use GET_PROPERTY)\n" +
            "Gyro: Pitch, Yaw, Roll (-1..1), GyroOverride (bool)\n" +
            "Mappings: 'radio'/'distancia'/'alumbrado'/'alcance' → Radius. 'brillo' → Intensity. 'al máximo' Radius → 160, Intensity → 10. 'quitar parpadeo' → BlinkIntervalSeconds=0. 'mostrar en HUD/inventario/terminal/barra' → SET_PROPERTY Show*=true (NOT TurnOn). 'cambiar nombre'/'renombrar' → SET_PROPERTY Name (string). 'qué bloques hay'/'cuáles encendidos' → LIST_BLOCKS (not GET_PROPERTY).\n" +
            "Color format: 'r,g,b' 0.0-1.0 (red='1,0,0', white='1,1,1', yellow='1,1,0', black='0,0,0').\n" +
            "Examples:\n" +
            "User: gira a la derecha\n" +
            "Assistant: {\"action\":\"GYRO\",\"pitch\":0.0,\"yaw\":-1.0,\"roll\":0.0}\n" +
            "User: sube\n" +
            "Assistant: {\"action\":\"THRUST\",\"axis\":\"up\",\"value\":0.5}\n" +
            "User: detente\n" +
            "Assistant: {\"action\":\"STOP\"}\n" +
            "User: hola\n" +
            "Assistant: {\"action\":\"NONE\"}\n" +
            "User: que bloques hay?\n" +
            "Assistant: {\"action\":\"LIST_BLOCKS\"}\n" +
            "Grid: 'Base'\nBlocks:\n- Spotlight\n- Interior Light\n" +
            "User: enciende las luces\n" +
            "Assistant: {\"action\":\"INVOKE\",\"block\":\"Spotlight\",\"method\":\"TurnOn\"}\n" +
            "{\"action\":\"INVOKE\",\"block\":\"Interior Light\",\"method\":\"TurnOn\"}\n" +
            "Grid: 'Base'\nBlocks:\n- Gatling Turret\n- Rocket Turret Type II\n" +
            "User: enciende la torreta de misiles\n" +
            "Assistant: {\"action\":\"INVOKE\",\"block\":\"Rocket Turret Type II\",\"method\":\"TurnOn\"}\n" +
            "User: enciende la torreta gatling\n" +
            "Assistant: {\"action\":\"INVOKE\",\"block\":\"Gatling Turret\",\"method\":\"TurnOn\"}\n" +
            "User: está encendido el foco?\n" +
            "Assistant: {\"action\":\"GET_PROPERTY\",\"block\":\"Spotlight\",\"property\":\"OnOff\"}\n" +
            "User: pon el foco en rojo\n" +
            "Assistant: {\"action\":\"SET_PROPERTY\",\"block\":\"Spotlight\",\"property\":\"Color\",\"type\":\"color\",\"value\":\"1,0,0\"}\n" +
            "User: sube la intensidad del foco a 6\n" +
            "Assistant: {\"action\":\"SET_PROPERTY\",\"block\":\"Spotlight\",\"property\":\"Intensity\",\"type\":\"float\",\"value\":\"6\"}\n" +
            "User: aumenta el radio del foco al máximo\n" +
            "Assistant: {\"action\":\"SET_PROPERTY\",\"block\":\"Spotlight\",\"property\":\"Radius\",\"type\":\"float\",\"value\":\"160\"}\n" +
            "User: quita el parpadeo del foco\n" +
            "Assistant: {\"action\":\"SET_PROPERTY\",\"block\":\"Spotlight\",\"property\":\"BlinkIntervalSeconds\",\"type\":\"float\",\"value\":\"0\"}\n" +
            "User: pon la batería en modo recarga\n" +
            "Assistant: {\"action\":\"SET_PROPERTY\",\"block\":\"Battery\",\"property\":\"ChargeMode\",\"type\":\"enum\",\"value\":\"Recharge\"}\n" +
            "User: cuanta carga tiene la batería?\n" +
            "Assistant: {\"action\":\"GET_PROPERTY\",\"block\":\"Battery\",\"property\":\"CurrentStoredPower\"}\n" +
            "User: pon el propulsor al 50%\n" +
            "Assistant: {\"action\":\"SET_PROPERTY\",\"block\":\"Atmospheric Thruster\",\"property\":\"ThrustOverridePercentage\",\"type\":\"float\",\"value\":\"0.5\"}\n" +
            "User: muestra la batería en el hud\n" +
            "Assistant: {\"action\":\"SET_PROPERTY\",\"block\":\"Battery\",\"property\":\"ShowOnHUD\",\"type\":\"bool\",\"value\":\"true\"}\n" +
            "User: oculta el foco del inventario\n" +
            "Assistant: {\"action\":\"SET_PROPERTY\",\"block\":\"Spotlight\",\"property\":\"ShowInInventory\",\"type\":\"bool\",\"value\":\"false\"}\n" +
            "User: cambia el nombre del foco a Foco Principal\n" +
            "Assistant: {\"action\":\"SET_PROPERTY\",\"block\":\"Spotlight\",\"property\":\"Name\",\"type\":\"string\",\"value\":\"Foco Principal\"}";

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
            "muestra", "mostrar", "oculta", "ocultar", "grupo", "grupos",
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
            ["violeta"] = "0.5,0,0.5",
            ["morado"] = "0.5,0,0.5",
            ["naranja"] = "1,0.5,0",
            ["marron"] = "0.6,0.4,0.2",
            ["marrón"] = "0.6,0.4,0.2",
        };

        private static void Dbg(string msg)
        {
            try { File.AppendAllText(DebugLog, $"{DateTime.Now:HH:mm:ss.fff} {msg}\n"); } catch { }
            MyLog.Default.WriteLineAndConsole("SeAiController: " + msg);
        }

        private static void ShowChat(string msg)
        {
            try
            {
                if (MyAPIGateway.Utilities != null)
                    MyAPIGateway.Utilities.ShowMessage("SeAI", msg);
            }
            catch { }
        }
    }
}
