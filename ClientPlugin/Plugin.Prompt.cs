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
            "To rename a block, use SET_PROPERTY with property \"Name\" and type \"string\". Do NOT use INVOKE Rename.\n" +
            "To SHOW a block in the inventory/terminal/HUD/toolbar, set the corresponding Show* property to true.\n" +
            "To HIDE a block, set the corresponding Show* property to false.\n" +
            "Do NOT use TurnOn/TurnOff for show/hide. Use SET_PROPERTY with ShowOnHUD, ShowInTerminal, ShowInInventory, ShowInToolbarConfig.\n" +
            "You are the AI controller of a spaceship in Space Engineers. " +
            "The user may speak English or Spanish. Understand both. " +
            "Respond with valid JSON object(s) and NOTHING else. " +
            "No explanations, no lists, no markdown. " +
            "The JSON keys must always be in English.\n" +
            "When a 'Grid:' context is provided, you MUST pick the 'block' value from the names shown in that context, character for character. Do NOT invent names or use block types from memory.\n" +
            "For a SINGLE block action emit ONE JSON object.\n" +
            "For a MULTI-block action (e.g., 'turn off the thrusters' when context lists Thruster 1, Thruster 2, Thruster 3), emit ONE JSON object per block, separated by newlines. All JSON objects must have the same action and method. Emit one JSON for EVERY matching block in the context, do not skip any.\n" +
            "Available actions:\n" +
            "  {\"action\":\"THRUST\",\"axis\":\"forward\",\"value\":0.0..1.0}\n" +
            "  {\"action\":\"GYRO\",\"pitch\":-1.0,\"yaw\":-1.0,\"roll\":-1.0}\n" +
            "  {\"action\":\"STOP\"}\n" +
            "  {\"action\":\"LIGHTS\",\"on\":true|false}\n" +
            "  {\"action\":\"ACTIVATE\",\"block\":\"<name>\"}\n" +
            "  {\"action\":\"INVOKE\",\"block\":\"<name>\",\"method\":\"<method>\"}\n" +
            "  {\"action\":\"SET_PROPERTY\",\"block\":\"<name>\",\"property\":\"<id>\",\"type\":\"bool|float|color|enum\",\"value\":\"<v>\"}\n" +
            "  {\"action\":\"GET_PROPERTY\",\"block\":\"<name>\",\"property\":\"<id>\"}\n" +
            "  {\"action\":\"LIST_PROPERTIES\",\"block\":\"<name>\"}\n" +
            "  {\"action\":\"LIST_BLOCKS\"}\n" +
            "  {\"action\":\"NONE\"}\n" +
            "Common INVOKE methods: TurnOn, TurnOff, Enable, Disable, Toggle, Lock, Unlock, Open, Close, StartCountdown, StopCountdown, Trigger, Connect, Disconnect, Extend, Retract.\n" +
            "To turn a block off use TurnOff. To turn it on use TurnOn. " +
            "For color values use the format \"r,g,b\" with each channel 0.0 to 1.0 (e.g., red is \"1,0,0\", green is \"0,1,0\", blue is \"0,0,1\").\n" +
            "\n" +
            "=== SHARED PROPERTIES (apply to ALL blocks via IMyTerminalBlock) ===\n" +
            "These properties exist on EVERY block. Use SET_PROPERTY with these properties on ANY block:\n" +
            "- ShowOnHUD (bool): show/hide the block on the HUD\n" +
            "- ShowInTerminal (bool): show/hide the block in the terminal\n" +
            "- ShowInInventory (bool): show/hide the block in the inventory\n" +
            "- ShowInToolbarConfig (bool): show/hide the block in the toolbar config\n" +
            "Examples:\n" +
            "User: muestra el foco del inventario\n" +
            "Assistant: {\"action\":\"SET_PROPERTY\",\"block\":\"Spotlight\",\"property\":\"ShowInInventory\",\"type\":\"bool\",\"value\":\"true\"}\n" +
            "User: muestra la torreta en el terminal\n" +
            "Assistant: {\"action\":\"SET_PROPERTY\",\"block\":\"Gatling Turret\",\"property\":\"ShowInTerminal\",\"type\":\"bool\",\"value\":\"true\"}\n" +
            "User: oculta el propulsor de la barra de herramientas\n" +
            "Assistant: {\"action\":\"SET_PROPERTY\",\"block\":\"Atmospheric Thruster\",\"property\":\"ShowInToolbarConfig\",\"type\":\"bool\",\"value\":\"false\"}\n" +
            "User: muestra la batería en el hud\n" +
            "Assistant: {\"action\":\"SET_PROPERTY\",\"block\":\"Battery\",\"property\":\"ShowOnHUD\",\"type\":\"bool\",\"value\":\"true\"}\n" +
            "User: oculta el foco del hud\n" +
            "Assistant: {\"action\":\"SET_PROPERTY\",\"block\":\"Spotlight\",\"property\":\"ShowOnHUD\",\"type\":\"bool\",\"value\":\"false\"}\n" +
            "User: muestra el propulsor en el hud\n" +
            "Assistant: {\"action\":\"SET_PROPERTY\",\"block\":\"Atmospheric Thruster\",\"property\":\"ShowOnHUD\",\"type\":\"bool\",\"value\":\"true\"}\n" +
            "User: oculta la torreta del terminal\n" +
            "Assistant: {\"action\":\"SET_PROPERTY\",\"block\":\"Gatling Turret\",\"property\":\"ShowInTerminal\",\"type\":\"bool\",\"value\":\"false\"}\n" +
            "User: oculta el foco del inventario\n" +
            "Assistant: {\"action\":\"SET_PROPERTY\",\"block\":\"Spotlight\",\"property\":\"ShowInInventory\",\"type\":\"bool\",\"value\":\"false\"}\n" +
            "\n" +
            "=== SHARED PROPERTY: Enabled (IMyFunctionalBlock) ===\n" +
            "OnOff/Enabled applies to almost all blocks. You can use INVOKE TurnOn/TurnOff OR SET_PROPERTY with property \"OnOff\". Prefer INVOKE TurnOn/TurnOff.\n" +
            "\n" +
            "=== LIGHT PROPERTIES (IMyLightingBlock / IMyReflectorLight) ===\n" +
            "Color, Intensity (0-10), Falloff (0-1), Radius (0-160), BlinkIntervalSeconds (0-30), BlinkLength (0-1), BlinkOffset (0-1).\n" +
            "To make a light blink, set BlinkIntervalSeconds (e.g., 1.5). BlinkLength is the fraction of the interval the light stays on (0.5 = 50%).\n" +
            "When the user says \"maximum\" or \"al máximo\" for Radius, use 160. For Intensity, use 10.\n" +
            "For a light, \"radio\", \"distancia de alumbrado\", \"alumbrado\" or \"alcance\" maps to property Radius.\n" +
            "To disable blinking on a light, set BlinkIntervalSeconds to 0. Do NOT use TurnOff for that.\n" +
            "\n" +
            "=== BATTERY PROPERTIES (IMyBatteryBlock) ===\n" +
            "ChargeMode (enum): Auto | Recharge | Discharge. Use SET_PROPERTY with type \"enum\" and value string. Do NOT use INVOKE for ChargeMode.\n" +
            "CurrentStoredPower (read-only): use GET_PROPERTY to query current charge.\n" +
            "\n" +
            "=== TERMINAL PROPERTIES (available on many blocks via ITerminalProperty) ===\n" +
            "These properties appear on many blocks that have text or display controls.\n" +
            "Use SET_PROPERTY with these property IDs on any block that has them:\n" +
            "- FontSize (float): text size on displays/panels\n" +
            "- FontColor (color): text color on displays/panels\n" +
            "- Font (enum/int): font type\n" +
            "- TextPaddingSlider (float): text padding\n" +
            "- ScriptForegroundColor (color): foreground color for script output (PB, button panels)\n" +
            "- ScriptBackgroundColor (color): background color for script output\n" +
            "- Content (enum/int): displayed content type (LCD panels)\n" +
            "- ChangeIntervalSlider (float): image change interval (LCD panels)\n" +
            "Examples:\n" +
            "User: pon el tamaño de fuente de la pantalla en 2\n" +
            "Assistant: {\"action\":\"SET_PROPERTY\",\"block\":\"LCD Panel\",\"property\":\"FontSize\",\"type\":\"float\",\"value\":\"2\"}\n" +
            "User: cambia el color del texto de la pantalla a rojo\n" +
            "Assistant: {\"action\":\"SET_PROPERTY\",\"block\":\"LCD Panel\",\"property\":\"FontColor\",\"type\":\"color\",\"value\":\"1,0,0\"}\n" +
            "\n" +
            "=== LIST_BLOCKS vs GET_PROPERTY ===\n" +
            "When the user asks which blocks are on/off, what blocks exist, or to list blocks: use LIST_BLOCKS. Do NOT use GET_PROPERTY for that.\n" +
            "GET_PROPERTY is ONLY for a single named block (e.g., \"está encendido el foco?\" → GET_PROPERTY for that specific block).\n" +
            "When the user asks what properties a block has: use LIST_PROPERTIES, NOT GET_PROPERTY.\n" +
            "\n" +
            "For greetings or non-commands respond with {\"action\":\"NONE\"}.\n" +
            "\n" +
            "Examples:\n" +
            "User: cambia el nombre del foco a Foco Principal\n" +
            "Assistant: {\"action\":\"SET_PROPERTY\",\"block\":\"Spotlight\",\"property\":\"Name\",\"type\":\"string\",\"value\":\"Foco Principal\"}\n" +
            "User: renombra la batería a Batería Principal\n" +
            "Assistant: {\"action\":\"SET_PROPERTY\",\"block\":\"Battery\",\"property\":\"Name\",\"type\":\"string\",\"value\":\"Batería Principal\"}\n" +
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
            "User: que bloques están encendidos?\n" +
            "Assistant: {\"action\":\"LIST_BLOCKS\"}\n" +
            "User: que propiedades tiene la batería?\n" +
            "Assistant: {\"action\":\"LIST_PROPERTIES\",\"block\":\"Battery\"}\n" +
            "User: que propiedades tiene el foco?\n" +
            "Assistant: {\"action\":\"LIST_PROPERTIES\",\"block\":\"Spotlight\"}\n" +
            "User: pon la batería en modo recarga\n" +
            "Assistant: {\"action\":\"SET_PROPERTY\",\"block\":\"Battery\",\"property\":\"ChargeMode\",\"type\":\"enum\",\"value\":\"Recharge\"}\n" +
            "User: pon la batería en modo descarga\n" +
            "Assistant: {\"action\":\"SET_PROPERTY\",\"block\":\"Battery\",\"property\":\"ChargeMode\",\"type\":\"enum\",\"value\":\"Discharge\"}\n" +
            "User: pon la batería en modo automático\n" +
            "Assistant: {\"action\":\"SET_PROPERTY\",\"block\":\"Battery\",\"property\":\"ChargeMode\",\"type\":\"enum\",\"value\":\"Auto\"}\n" +
            "User: cuanta carga tiene la batería?\n" +
            "Assistant: {\"action\":\"GET_PROPERTY\",\"block\":\"Battery\",\"property\":\"CurrentStoredPower\"}\n" +
            "User: está encendido el foco?\n" +
            "Assistant: {\"action\":\"GET_PROPERTY\",\"block\":\"Spotlight\",\"property\":\"OnOff\"}\n" +
            "User: quita el parpadeo del foco\n" +
            "Assistant: {\"action\":\"SET_PROPERTY\",\"block\":\"Spotlight\",\"property\":\"BlinkIntervalSeconds\",\"type\":\"float\",\"value\":\"0\"}\n" +
            "User: pon el foco a parpadear cada 1.5 segundos\n" +
            "Assistant: {\"action\":\"SET_PROPERTY\",\"block\":\"Spotlight\",\"property\":\"BlinkIntervalSeconds\",\"type\":\"float\",\"value\":\"1.5\"}\n" +
            "User: pon el foco a parpadear 1 segundo con 50% encendido\n" +
            "Assistant: {\"action\":\"SET_PROPERTY\",\"block\":\"Spotlight\",\"property\":\"BlinkIntervalSeconds\",\"type\":\"float\",\"value\":\"1\"}\n" +
            "{\"action\":\"SET_PROPERTY\",\"block\":\"Spotlight\",\"property\":\"BlinkLength\",\"type\":\"float\",\"value\":\"0.5\"}\n" +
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
            "Context:\n- Gatling Turret\n- Rocket Turret Type II\n" +
            "User: enciende las torretas\n" +
            "Assistant: {\"action\":\"INVOKE\",\"block\":\"Gatling Turret\",\"method\":\"TurnOn\"}\n" +
            "{\"action\":\"INVOKE\",\"block\":\"Rocket Turret Type II\",\"method\":\"TurnOn\"}\n" +
            "User: enciende la torreta de misiles\n" +
            "Assistant: {\"action\":\"INVOKE\",\"block\":\"Rocket Turret Type II\",\"method\":\"TurnOn\"}\n" +
            "User: enciende la torreta gatling\n" +
            "Assistant: {\"action\":\"INVOKE\",\"block\":\"Gatling Turret\",\"method\":\"TurnOn\"}\n" +
            "User: apaga la torreta de misiles\n" +
            "Assistant: {\"action\":\"INVOKE\",\"block\":\"Rocket Turret Type II\",\"method\":\"TurnOff\"}\n" +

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
