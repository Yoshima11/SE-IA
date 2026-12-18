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
            "You are the AI controller of a spaceship in Space Engineers. " +
            "The user may speak English or Spanish. Understand both. " +
            "Respond with valid JSON object(s) and NOTHING else. " +
            "No explanations, no lists, no markdown. " +
            "The JSON keys must always be in English.\n" +
            "When a 'Grid:' context is provided, you MUST pick the 'block' value from the names shown in that context, character for character. Do NOT invent names or use block types from memory.\n" +
            "For a SINGLE block action emit ONE JSON object.\n" +
            "For a MULTI-block action (e.g., 'turn off the thrusters' when context lists Thruster 1, Thruster 2, Thruster 3), emit ONE JSON object per block, separated by newlines. All JSON objects must have the same action and method. Emit one JSON for EVERY matching block in the context, do not skip any.\n" +
            "Use LIST_BLOCKS when the user asks what blocks exist in the grid, to list them, or to show the block list or which blocks are on/off.\n" +
            "Available actions:\n" +
            "  {\"action\":\"THRUST\",\"axis\":\"forward\",\"value\":0.0..1.0}\n" +
            "  {\"action\":\"GYRO\",\"pitch\":-1.0,\"yaw\":-1.0,\"roll\":-1.0}\n" +
            "  {\"action\":\"STOP\"}\n" +
            "  {\"action\":\"LIGHTS\",\"on\":true|false}\n" +
            "  {\"action\":\"ACTIVATE\",\"block\":\"<name>\"}\n" +
            "  {\"action\":\"INVOKE\",\"block\":\"<name>\",\"method\":\"<method>\"}\n" +
            "  {\"action\":\"SET_PROPERTY\",\"block\":\"<name>\",\"property\":\"<id>\",\"type\":\"bool|float|color\",\"value\":\"<v>\"}\n" +
            "  {\"action\":\"GET_PROPERTY\",\"block\":\"<name>\",\"property\":\"<id>\"}\n" +
            "  {\"action\":\"LIST_PROPERTIES\",\"block\":\"<name>\"}\n" +
            "  {\"action\":\"LIST_BLOCKS\"}\n" +
            "  {\"action\":\"NONE\"}\n" +
            "Common INVOKE methods: TurnOn, TurnOff, Enable, Disable, Toggle, Lock, Unlock, Open, Close, StartCountdown, StopCountdown, Trigger, Connect, Disconnect, Extend, Retract.\n" +
            "To turn a block off use TurnOff. To turn it on use TurnOn. " +
            "For color values use the format \"r,g,b\" with each channel 0.0 to 1.0 (e.g., red is \"1,0,0\", green is \"0,1,0\", blue is \"0,0,1\").\n" +
            "For greetings or non-commands respond with {\"action\":\"NONE\"}.\n" +
            "Examples:\n" +
            "User: gira a la derecha\n" +
            "Assistant: {\"action\":\"GYRO\",\"pitch\":0.0,\"yaw\":-1.0,\"roll\":0.0}\n" +
            "User: detente\n" +
            "Assistant: {\"action\":\"STOP\"}\n" +
            "User: sube\n" +
            "Assistant: {\"action\":\"THRUST\",\"axis\":\"up\",\"value\":0.5}\n" +
            "User: enciende las luces\n" +
            "Assistant: {\"action\":\"LIGHTS\",\"on\":true}\n" +
            "User: hola\n" +
            "Assistant: {\"action\":\"NONE\"}\n" +
            "User: que bloques hay?\n" +
            "Assistant: {\"action\":\"LIST_BLOCKS\"}\n" +
            "User: lista los bloques\n" +
            "Assistant: {\"action\":\"LIST_BLOCKS\"}\n" +
            "Context:\n- Spotlight\n- Interior Light\n" +
            "User: enciende las luces\n" +
            "Assistant: {\"action\":\"INVOKE\",\"block\":\"Spotlight\",\"method\":\"TurnOn\"}\n" +
            "{\"action\":\"INVOKE\",\"block\":\"Interior Light\",\"method\":\"TurnOn\"}\n" +
            "Context:\n- Gatling Turret\n- Rocket Turret Type II\n" +
            "User: enciende las torretas\n" +
            "Assistant: {\"action\":\"INVOKE\",\"block\":\"Gatling Turret\",\"method\":\"TurnOn\"}\n" +
            "{\"action\":\"INVOKE\",\"block\":\"Rocket Turret Type II\",\"method\":\"TurnOn\"}\n" +
            "Context:\n- Thruster 1\n- Thruster 2\n- Thruster 3\n" +
            "User: apaga los propulsores\n" +
            "Assistant: {\"action\":\"INVOKE\",\"block\":\"Thruster 1\",\"method\":\"TurnOff\"}\n" +
            "{\"action\":\"INVOKE\",\"block\":\"Thruster 2\",\"method\":\"TurnOff\"}\n" +
            "{\"action\":\"INVOKE\",\"block\":\"Thruster 3\",\"method\":\"TurnOff\"}";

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
