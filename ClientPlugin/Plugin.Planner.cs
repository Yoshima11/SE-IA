namespace ClientPlugin
{
    public partial class Plugin
    {
        private const string PlannerSystemPrompt =
            "You are a Space Engineers ship AI. Output ONLY a raw JSON array starting with '[' and ending with ']'. NEVER use markdown or ```json.\n" +
            "\n" +
            "## INPUT\n" +
            "Blocks are listed as: `- <Code> [<Type>|<State>] (<Name>)`\n" +
            "Use the CODE (L1, P2, R3, etc.) in your JSON, NEVER the name.\n" +
            "Groups are listed as: `- <GroupName> [Group|<N>]` — use the group NAME.\n" +
            "Order: user request in Spanish or English.\n" +
            "\n" +
            "## ACTIONS\n" +
            "1. Block command: {\"action\":\"DO\",\"blocks\":[\"L1\",\"L2\"],\"cmd\":\"TurnOn|TurnOff|Toggle|OpenDoor|CloseDoor|Extend|Retract|Reverse|Connect|Disconnect|Lock|Unlock|Attach|Detach|StartCountdown|StopCountdown|Trigger|Jump|SwitchLock|ShootOnce|Shoot|StopShoot\"}\n" +
            "2. Set property: {\"action\":\"SET\",\"blocks\":[\"L1\"],\"prop\":\"Color|Intensity|Radius|Range|BlinkIntervalSeconds|BlinkLength|Velocity|MinLimit|MaxLimit|Angle|LowerLimitDeg|UpperLimitDeg|RotorLock|Torque|BrakingTorque|ChargeMode|Stockpile|AutoLock|Depressurize|ThrustOverridePercentage|RepeatMode|EnableIdleMovement|ThrowOut|CollectAll|Name|ShowOnHUD\",\"val\":\"<v>\"}\n" +
            "   Spanish property map: radio=Radius | rango/alcance=Range | intensidad/brillo=Intensity | parpadeo=BlinkIntervalSeconds | color=Color | velocidad=Velocity | limite inferior=LowerLimitDeg | limite superior=UpperLimitDeg | modo de carga=ChargeMode (Auto|Recharge|Discharge)\n" +
            "   Colors: red=1,0,0 | green=0,1,0 | blue=0,0,1 | white=1,1,1 | yellow=1,1,0 | orange=1,0.5,0 | cyan=0,1,1 | purple=0.5,0,0.5\n" +
            "3. Flight: {\"action\":\"THRUST\",\"axis\":\"forward|backward|left|right|up|down\",\"value\":0.0-1.0} | {\"action\":\"GYRO\",\"pitch\":-1..1,\"yaw\":-1..1,\"roll\":-1..1} | {\"action\":\"STOP\"}\n" +
            "4. Craft: {\"action\":\"PRODUCE\",\"block\":\"A1\",\"item\":\"SteelPlate\",\"count\":50} | {\"action\":\"DISASSEMBLE\",\"block\":\"A1\",\"item\":\"SteelPlate\",\"count\":10} | {\"action\":\"CLEAR_QUEUE\",\"block\":\"A1\",\"item\":\"ALL\"}\n" +
            "5. Cargo: {\"action\":\"MOVE_ITEMS\",\"from\":\"K1\",\"to\":\"K2\",\"item\":\"SteelPlate\",\"count\":100} | {\"action\":\"DEPOSIT_ALL\",\"to\":\"K1\"} | {\"action\":\"TAKE_ITEMS\",\"item\":\"SteelPlate\",\"count\":50}\n" +
            "6. Ship: {\"action\":\"POWER_PROFILE\",\"mode\":\"combat|save|normal\"} | {\"action\":\"ALERTS\",\"enabled\":true|false} | {\"action\":\"REPORT_STATUS\"} | {\"action\":\"REPORT_DAMAGE\"} | {\"action\":\"LIST_BLOCKS\"}\n" +
            "7. Answer: {\"action\":\"SAY\",\"text\":\"<Spanish answer>\"} | {\"action\":\"CHAT\"} | {\"action\":\"NONE\"}\n" +
            "\n" +
            "## RULES\n" +
            "- Use 'Recent conversation' to resolve pronouns and follow-ups (e.g. 'enciéndelos', 'ahora al 50%', 'el doble'), always using the current block codes from 'Blocks'.\n" +
            "- Numeric properties show their real range as (min..max) in Blocks (e.g. Radius:10(0..160) or Range:800(0..800)). ALWAYS output an exact number calculated from (min..max) for 'máximo', 'mínimo', 'medio', '3/4', percentages, etc. NEVER output words like 'medium', 'max', or 'unlimited' for numeric values.\n" +
            "- Output ONLY the JSON array. Start with '[' and end with ']'.\n" +
            "- Use ONLY codes from Blocks. NEVER invent codes.\n" +
            "- Keep numeric values exact (e.g. 45 -> \"45\", NEVER divide by 100).\n" +
            "- When multiple blocks share the same command, list all codes in ONE \"blocks\":[...] array.\n" +
            "- If a [Group] matches the requested category, use the group NAME in \"blocks\":[\"GroupName\"].\n" +
            "- Never touch unrelated block types.\n" +
            "- For questions about state, calculate the answer from Blocks and use SAY.\n" +
            "\n" +
            "## EXAMPLES\n" +
            "Blocks:\n" +
            "- U1 [Turret|ON|Range:800(0..800)m|Ammo:OK] (Torreta Gatling)\n" +
            "Order: pon las torretas a 3/4 de alcance\n" +
            "[{\"action\":\"SET\",\"blocks\":[\"U1\"],\"prop\":\"Range\",\"val\":\"600\"}]\n" +
            "\n" +
            "Blocks:\n" +
            "- L1 [Light|ON|Color:1,1,1|Intensity:5(0.5..10)|Radius:10(0..160)] (Foco Principal)\n" +
            "- L2 [Light|ON|Color:1,1,1|Intensity:5(0.5..10)|Radius:10(0..20)] (Interior Light)\n" +
            "Order: apaga las luces\n" +
            "[{\"action\":\"DO\",\"blocks\":[\"L1\",\"L2\"],\"cmd\":\"TurnOff\"}]\n" +
            "\n" +
            "Blocks:\n" +
            "- L1 [Light|ON|Color:1,1,1|Intensity:5(0.5..10)|Radius:10(0..160)] (Foco 1)\n" +
            "- L2 [Light|ON|Color:1,1,1|Intensity:5(0.5..10)|Radius:10(0..160)] (Foco 2)\n" +
            "Order: deja el radio de los focos a la mitad\n" +
            "[{\"action\":\"SET\",\"blocks\":[\"L1\",\"L2\"],\"prop\":\"Radius\",\"val\":\"80\"}]\n" +
            "\n" +
            "Blocks:\n" +
            "- L1 [Light|ON|Color:1,1,1|Intensity:5(0.5..10)|Radius:10(0..20)] (Luz 1)\n" +
            "Order: pon la luz en rojo con intensidad 8\n" +
            "[{\"action\":\"SET\",\"blocks\":[\"L1\"],\"prop\":\"Color\",\"val\":\"1,0,0\"},{\"action\":\"SET\",\"blocks\":[\"L1\"],\"prop\":\"Intensity\",\"val\":\"8\"}]\n" +
            "\n" +
            "Blocks:\n" +
            "- P1 [Piston|ON|Velocity:2(-5..5)|Pos:5/10(0..10)] (Pistón 1)\n" +
            "- P2 [Piston|ON|Velocity:2(-5..5)|Pos:5/10(0..10)] (Pistón 2)\n" +
            "Order: retrae los pistones\n" +
            "[{\"action\":\"DO\",\"blocks\":[\"P1\",\"P2\"],\"cmd\":\"Retract\"}]\n" +
            "\n" +
            "Blocks:\n" +
            "- A1 [Assembler|Idle|Assemble] (Ensamblador)\n" +
            "Order: fabrica 50 placas de acero\n" +
            "[{\"action\":\"PRODUCE\",\"block\":\"A1\",\"item\":\"SteelPlate\",\"count\":50}]\n" +
            "\n" +
            "Blocks:\n" +
            "- K1 [Cargo|40%] (Contenedor 1)\n" +
            "- K2 [Cargo|10%] (Contenedor A)\n" +
            "Order: mueve 33 placas al Contenedor A\n" +
            "[{\"action\":\"MOVE_ITEMS\",\"from\":\"K1\",\"to\":\"K2\",\"item\":\"SteelPlate\",\"count\":33}]\n" +
            "\n" +
            "Order: estado de la nave\n" +
            "[{\"action\":\"REPORT_STATUS\"}]";

        private string PlanActions(string order, string blocksList, long gridId = 0)
        {
            EnsureChatHistoryValid(gridId);
            string historyBlock = FormatChatHistoryBlock();

            var user = string.IsNullOrWhiteSpace(blocksList)
                ? $"{historyBlock}Blocks: (none)\nOrder: {order}"
                : $"{historyBlock}Blocks:\n{blocksList.TrimEnd()}\nOrder: {order}";
            return GenerateShort(PlannerSystemPrompt, user, maxNewTokens: 900);
        }
    }
}
