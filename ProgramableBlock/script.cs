private string _last = "";
private readonly StringBuilder _batchOut = new StringBuilder();
private readonly System.Globalization.CultureInfo _inv = System.Globalization.CultureInfo.InvariantCulture;

public Program()
{
    Runtime.UpdateFrequency = UpdateFrequency.Update10;
}

public void Main(string argument, UpdateType updateSource)
{
    string data = Me.CustomData;
    if (string.IsNullOrEmpty(data)) return;
    if (data.StartsWith("RES|") || data.StartsWith("STATE|")) return;
    if (data == _last) return;

    _last = data;
    Me.CustomData = "";
    _batchOut.Clear();

    var commands = data.Split(';');
    foreach (var cmd in commands)
    {
        string trimmed = cmd.Trim();
        if (string.IsNullOrEmpty(trimmed)) continue;
        ProcessCommand(trimmed);
    }

    if (_batchOut.Length > 0)
    {
        Me.CustomData = "RES|" + _batchOut.ToString();
    }
}

private void Reply(string status, string detail)
{
    Echo($"{status}: {detail}");
    string clean = (detail ?? "").Replace("|", "/").Replace(";", ",");
    _batchOut.Append(status).Append('|').Append(clean).Append(';');
}

private void ProcessCommand(string data)
{
    var p = data.Split('|');
    if (p.Length == 0) return;

    switch (p[0])
    {
        case "STOP":       HandleStop(); break;
        case "LIGHTS":     HandleLights(p); break;
        case "THRUST":     HandleThrust(p); break;
        case "GYRO":       HandleGyro(p); break;
        case "ACTIVATE":   HandleActivate(p); break;
        case "INVOKE":     HandleInvoke(p); break;
        case "SET_PROP":   HandleSetProperty(p); break;
        case "GET_PROP":   HandleGetProperty(p); break;
        case "LIST_PROPS": HandleListProps(p); break;
        default:           Reply("ERR", $"Acción desconocida: {p[0]}"); break;
    }
}

private IMyTerminalBlock FindBlock(string name)
{
    if (string.IsNullOrEmpty(name)) return null;

    var all = new List<IMyTerminalBlock>();
    GridTerminalSystem.GetBlocksOfType<IMyTerminalBlock>(all, b => b.CubeGrid == Me.CubeGrid);

    foreach (var b in all)
        if (!string.IsNullOrEmpty(b.CustomName) && b.CustomName.Equals(name, StringComparison.OrdinalIgnoreCase))
            return b;

    foreach (var b in all)
        if (!string.IsNullOrEmpty(b.BlockDefinition.SubtypeName) && b.BlockDefinition.SubtypeName.Equals(name, StringComparison.OrdinalIgnoreCase))
            return b;

    foreach (var b in all)
        if (!string.IsNullOrEmpty(b.CustomName) && b.CustomName.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
            return b;

    foreach (var b in all)
        if (!string.IsNullOrEmpty(b.BlockDefinition.SubtypeName) && b.BlockDefinition.SubtypeName.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
            return b;

    return null;
}

private List<IMyTerminalBlock> FindBlocksOrGroup(string name)
{
    var result = new List<IMyTerminalBlock>();
    if (string.IsNullOrEmpty(name)) return result;

    var groups = new List<IMyBlockGroup>();
    GridTerminalSystem.GetBlockGroups(groups);

    IMyBlockGroup matchedGroup = null;
    foreach (var g in groups)
    {
        if (g.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) { matchedGroup = g; break; }
    }
    if (matchedGroup == null)
    {
        foreach (var g in groups)
        {
            if (g.Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) { matchedGroup = g; break; }
        }
    }

    if (matchedGroup != null)
    {
        var groupBlocks = new List<IMyTerminalBlock>();
        matchedGroup.GetBlocksOfType<IMyTerminalBlock>(groupBlocks, b => b.CubeGrid == Me.CubeGrid);
        if (groupBlocks.Count > 0) return groupBlocks;
    }

    var single = FindBlock(name);
    if (single != null) result.Add(single);

    return result;
}

private float ParseF(string s, float fallback = 0f)
{
    float v;
    return float.TryParse(s, System.Globalization.NumberStyles.Float, _inv, out v) ? v : fallback;
}

private List<IMyThrust> Thrusters()
{
    var list = new List<IMyThrust>();
    GridTerminalSystem.GetBlocksOfType<IMyThrust>(list, b => b.CubeGrid == Me.CubeGrid);
    return list;
}

private List<IMyGyro> Gyros()
{
    var list = new List<IMyGyro>();
    GridTerminalSystem.GetBlocksOfType<IMyGyro>(list, b => b.CubeGrid == Me.CubeGrid);
    return list;
}

private void HandleStop()
{
    foreach (var t in Thrusters()) t.ThrustOverridePercentage = 0f;
    foreach (var g in Gyros())
    {
        g.GyroOverride = false;
        g.Pitch = 0f;
        g.Yaw = 0f;
        g.Roll = 0f;
    }

    var ships = new List<IMyShipController>();
    GridTerminalSystem.GetBlocksOfType<IMyShipController>(ships, b => b.CubeGrid == Me.CubeGrid);
    foreach (var s in ships) s.DampenersOverride = true;

    Reply("OK", "Nave detenida e inercia activada");
}

private void HandleLights(string[] p)
{
    if (p.Length < 2) { Reply("ERR", "LIGHTS sin parámetro"); return; }
    bool on = p[1].Equals("true", StringComparison.OrdinalIgnoreCase);
    int count = 0;

    var lights = new List<IMyLightingBlock>();
    GridTerminalSystem.GetBlocksOfType<IMyLightingBlock>(lights, b => b.CubeGrid == Me.CubeGrid);
    foreach (var l in lights) { l.Enabled = on; count++; }

    Reply("OK", $"{count} luces {(on ? "encendidas" : "apagadas")}");
}

private void HandleThrust(string[] p)
{
    if (p.Length < 3) { Reply("ERR", "THRUST incompleto"); return; }
    string axis = p[1].ToLowerInvariant();
    float value = Math.Abs(ParseF(p[2]));
    if (value > 1f) value = 1f;

    var grid = Me.CubeGrid.WorldMatrix;
    Vector3D target;
    switch (axis)
    {
        case "forward":  target = -grid.Forward; break;
        case "backward": target =  grid.Forward; break;
        case "left":     target = -grid.Right;   break;
        case "right":    target =  grid.Right;   break;
        case "up":       target = -grid.Up;      break;
        case "down":     target =  grid.Up;      break;
        default:
            Reply("ERR", $"Eje de empuje desconocido: {axis}");
            return;
    }

    int applied = 0;
    foreach (var t in Thrusters())
    {
        bool aligned = Vector3D.Dot(t.WorldMatrix.Forward, target) > 0.9;
        t.ThrustOverridePercentage = aligned ? value : 0f;
        if (aligned) applied++;
    }

    if (applied == 0)
        Reply("ERR", $"No hay propulsores en dirección {axis}");
    else
        Reply("OK", $"Empuje {axis} al {(value * 100f):0}% ({applied} propulsores)");
}

private void HandleGyro(string[] p)
{
    if (p.Length < 4) { Reply("ERR", "GYRO incompleto"); return; }
    float pitch = ParseF(p[1]);
    float yaw   = ParseF(p[2]);
    float roll  = ParseF(p[3]);

    var gyros = Gyros();
    if (gyros.Count == 0) { Reply("ERR", "No hay giroscopios en la nave"); return; }

    foreach (var g in gyros)
    {
        g.GyroOverride = true;
        g.Pitch = pitch;
        g.Yaw   = yaw;
        g.Roll  = roll;
    }
    Reply("OK", $"Giroscopios ({gyros.Count}) ajustados P:{pitch:0.##} Y:{yaw:0.##} R:{roll:0.##}");
}

private void HandleActivate(string[] p)
{
    if (p.Length < 2) { Reply("ERR", "ACTIVATE sin bloque"); return; }
    string blockName = p[1];
    var block = FindBlock(blockName);
    if (block == null) { Reply("ERR", $"Bloque '{blockName}' no encontrado"); return; }

    var timer = block as IMyTimerBlock;
    if (timer != null) { timer.StartCountdown(); Reply("OK", $"Temporizador '{block.CustomName}' iniciado"); return; }

    var functional = block as IMyFunctionalBlock;
    if (functional != null) { functional.Enabled = true; Reply("OK", $"'{block.CustomName}' activado"); return; }

    Reply("ERR", $"'{block.CustomName}' no soporta activación");
}

private void HandleInvoke(string[] p)
{
    if (p.Length < 3) { Reply("ERR", "INVOKE incompleto"); return; }
    string targetName = p[1];
    string method = p[2];

    var targets = FindBlocksOrGroup(targetName);
    if (targets.Count == 0) { Reply("ERR", $"Bloque o grupo '{targetName}' no encontrado"); return; }

    int okCount = 0;
    string lastMsg = "";
    foreach (var block in targets)
    {
        string msg;
        if (InvokeOnSingleBlock(block, method, out msg))
        {
            okCount++;
            lastMsg = msg;
        }
    }

    if (okCount == 0)
        Reply("ERR", $"Ningún bloque en '{targetName}' soporta '{method}'");
    else if (targets.Count == 1)
        Reply("OK", lastMsg);
    else
        Reply("OK", $"Grupo '{targetName}': {method} aplicado a {okCount}/{targets.Count} bloques");
}

private bool InvokeOnSingleBlock(IMyTerminalBlock block, string method, out string msg)
{
    string label = string.IsNullOrEmpty(block.CustomName) ? block.BlockDefinition.SubtypeName : block.CustomName;
    msg = "";

    switch (method)
    {
        case "StartCountdown":
            var t1 = block as IMyTimerBlock;
            if (t1 != null) { t1.StartCountdown(); msg = $"{label}: cuenta regresiva iniciada"; return true; }
            break;
        case "StopCountdown":
            var t2 = block as IMyTimerBlock;
            if (t2 != null) { t2.StopCountdown(); msg = $"{label}: cuenta regresiva detenida"; return true; }
            break;
        case "Trigger":
            var t3 = block as IMyTimerBlock;
            if (t3 != null) { t3.Trigger(); msg = $"{label}: activado"; return true; }
            break;
        case "Connect":
            var c1 = block as IMyShipConnector;
            if (c1 != null) { c1.Connect(); msg = $"{label}: conectado"; return true; }
            break;
        case "Disconnect":
            var c2 = block as IMyShipConnector;
            if (c2 != null) { c2.Disconnect(); msg = $"{label}: desconectado"; return true; }
            break;
        case "OpenDoor":
        case "Open":
            var d1 = block as IMyDoor;
            if (d1 != null) { d1.OpenDoor(); msg = $"{label}: puerta abierta"; return true; }
            break;
        case "CloseDoor":
        case "Close":
            var d2 = block as IMyDoor;
            if (d2 != null) { d2.CloseDoor(); msg = $"{label}: puerta cerrada"; return true; }
            break;
        case "Extend":
            var pi1 = block as IMyPistonBase;
            if (pi1 != null) { pi1.Extend(); msg = $"{label}: extendiendo"; return true; }
            break;
        case "Retract":
            var pi2 = block as IMyPistonBase;
            if (pi2 != null) { pi2.Retract(); msg = $"{label}: retrayendo"; return true; }
            break;
        case "Reverse":
            var pi3 = block as IMyPistonBase;
            if (pi3 != null) { pi3.Reverse(); msg = $"{label}: invertido"; return true; }
            break;
        case "Attach":
            var r1 = block as IMyMotorStator;
            if (r1 != null) { r1.Attach(); msg = $"{label}: rotor acoplado"; return true; }
            break;
        case "Detach":
            var r2 = block as IMyMotorStator;
            if (r2 != null) { r2.Detach(); msg = $"{label}: rotor desacoplado"; return true; }
            break;
        case "Lock":
            var lg1 = block as IMyLandingGear;
            if (lg1 != null) { lg1.Lock(); msg = $"{label}: tren bloqueado"; return true; }
            break;
        case "Unlock":
            var lg2 = block as IMyLandingGear;
            if (lg2 != null) { lg2.Unlock(); msg = $"{label}: tren desbloqueado"; return true; }
            break;
        case "Toggle":
            var f1 = block as IMyFunctionalBlock;
            if (f1 != null) { f1.Enabled = !f1.Enabled; msg = $"{label}: {(f1.Enabled ? "encendido" : "apagado")}"; return true; }
            break;
        case "TurnOn":
        case "Enable":
            var f2 = block as IMyFunctionalBlock;
            if (f2 != null) { f2.Enabled = true; msg = $"{label}: encendido"; return true; }
            break;
        case "TurnOff":
        case "Disable":
            var f3 = block as IMyFunctionalBlock;
            if (f3 != null) { f3.Enabled = false; msg = $"{label}: apagado"; return true; }
            break;
    }

    try
    {
        var action = block.GetActionWithName(method);
        if (action != null)
        {
            block.ApplyAction(method);
            msg = $"{label}: {method}";
            return true;
        }
    }
    catch { }

    return false;
}

private void HandleSetProperty(string[] p)
{
    if (p.Length < 5) { Reply("ERR", "SET_PROP incompleto"); return; }
    string targetName = p[1];
    string propId = p[2];
    string value = p[4];

    var targets = FindBlocksOrGroup(targetName);
    if (targets.Count == 0) { Reply("ERR", $"Bloque o grupo '{targetName}' no encontrado"); return; }

    int okCount = 0;
    string lastMsg = "";
    foreach (var block in targets)
    {
        string msg;
        if (SetPropertyOnSingleBlock(block, propId, value, out msg))
        {
            okCount++;
            lastMsg = msg;
        }
    }

    if (okCount == 0)
        Reply("ERR", $"Propiedad '{propId}' no aplicable en '{targetName}'");
    else if (targets.Count == 1)
        Reply("OK", lastMsg);
    else
        Reply("OK", $"Grupo '{targetName}': {propId} = {value} ({okCount}/{targets.Count} bloques)");
}

private bool SetPropertyOnSingleBlock(IMyTerminalBlock block, string propId, string value, out string msg)
{
    string label = string.IsNullOrEmpty(block.CustomName) ? block.BlockDefinition.SubtypeName : block.CustomName;
    msg = "";

    if (TrySetInterfaceProperty(block, propId, value, label, out msg)) return true;

    var prop = block.GetProperty(propId);
    if (prop != null)
    {
        try
        {
            switch (prop.TypeName)
            {
                case "Boolean":
                    prop.AsBool().SetValue(block, value.Equals("true", StringComparison.OrdinalIgnoreCase));
                    break;
                case "Float":
                    prop.AsFloat().SetValue(block, ParseF(value));
                    break;
                case "Color":
                    var parts = value.Split(',');
                    if (parts.Length == 3)
                        prop.AsColor().SetValue(block, new Color(ParseF(parts[0]), ParseF(parts[1]), ParseF(parts[2])));
                    else return false;
                    break;
                case "Int64":
                case "Enum":
                    long v;
                    if (long.TryParse(value, out v))
                    {
                        var ip = prop as ITerminalProperty<long>;
                        if (ip != null) ip.SetValue(block, v); else return false;
                    }
                    else return false;
                    break;
                case "String":
                    var sp = prop as ITerminalProperty<string>;
                    if (sp != null) sp.SetValue(block, value); else return false;
                    break;
                default:
                    return false;
            }
            msg = $"{label}.{prop.Id} = {value}";
            return true;
        }
        catch { return false; }
    }

    return false;
}

private bool TrySetInterfaceProperty(IMyTerminalBlock block, string propId, string value, string label, out string msg)
{
    msg = "";

    if (propId == "ShowOnHUD")           { block.ShowOnHUD = value.Equals("true", StringComparison.OrdinalIgnoreCase); msg = $"{label}.ShowOnHUD = {block.ShowOnHUD}"; return true; }
    if (propId == "ShowInTerminal")      { block.ShowInTerminal = value.Equals("true", StringComparison.OrdinalIgnoreCase); msg = $"{label}.ShowInTerminal = {block.ShowInTerminal}"; return true; }
    if (propId == "ShowInInventory")     { block.ShowInInventory = value.Equals("true", StringComparison.OrdinalIgnoreCase); msg = $"{label}.ShowInInventory = {block.ShowInInventory}"; return true; }
    if (propId == "ShowInToolbarConfig") { block.ShowInToolbarConfig = value.Equals("true", StringComparison.OrdinalIgnoreCase); msg = $"{label}.ShowInToolbarConfig = {block.ShowInToolbarConfig}"; return true; }
    if (propId == "Name" || propId == "CustomName") { block.CustomName = value; msg = $"Bloque renombrado a '{value}'"; return true; }

    var light = block as IMyLightingBlock;
    if (light != null)
    {
        if (propId == "Intensity")            { light.Intensity = ParseF(value); msg = $"{label}.Intensity = {light.Intensity:0.##}"; return true; }
        if (propId == "Falloff")              { light.Falloff = ParseF(value); msg = $"{label}.Falloff = {light.Falloff:0.##}"; return true; }
        if (propId == "Radius")               { light.Radius = ParseF(value); msg = $"{label}.Radius = {light.Radius:0.##}"; return true; }
        if (propId == "BlinkIntervalSeconds") { light.BlinkIntervalSeconds = ParseF(value); msg = $"{label}.BlinkInterval = {light.BlinkIntervalSeconds:0.##}s"; return true; }
        if (propId == "BlinkLength")          { light.BlinkLength = ParseF(value); msg = $"{label}.BlinkLength = {light.BlinkLength:0.##}"; return true; }
        if (propId == "BlinkOffset")          { light.BlinkOffset = ParseF(value); msg = $"{label}.BlinkOffset = {light.BlinkOffset:0.##}"; return true; }
        if (propId == "Color")
        {
            var parts = value.Split(',');
            if (parts.Length == 3)
            {
                light.Color = new Color(ParseF(parts[0]), ParseF(parts[1]), ParseF(parts[2]));
                msg = $"{label}.Color = {value}";
                return true;
            }
            return false;
        }
    }

    var thrust = block as IMyThrust;
    if (thrust != null && (propId == "ThrustOverridePercentage" || propId == "ThrustOverride"))
    {
        thrust.ThrustOverridePercentage = ParseF(value);
        msg = $"{label}.Thrust = {(thrust.ThrustOverridePercentage * 100f):0}%";
        return true;
    }

    var piston = block as IMyPistonBase;
    if (piston != null)
    {
        if (propId == "Velocity")    { piston.Velocity = ParseF(value); msg = $"{label}.Velocity = {piston.Velocity:0.##}"; return true; }
        if (propId == "MinLimit")    { piston.MinLimit = ParseF(value); msg = $"{label}.MinLimit = {piston.MinLimit:0.##}"; return true; }
        if (propId == "MaxLimit")    { piston.MaxLimit = ParseF(value); msg = $"{label}.MaxLimit = {piston.MaxLimit:0.##}"; return true; }
    }

    var rotor = block as IMyMotorStator;
    if (rotor != null)
    {
        if (propId == "RotorLock")     { rotor.RotorLock = value.Equals("true", StringComparison.OrdinalIgnoreCase); msg = $"{label}.RotorLock = {rotor.RotorLock}"; return true; }
        if (propId == "Angle")
        {
            float a = ParseF(value);
            var dir = a < 0 ? MyRotationDirection.CCW : MyRotationDirection.CW;
            rotor.RotateToAngle(dir, Math.Abs(a), 5f);
            msg = $"{label}.RotateToAngle = {a:0.##}";
            return true;
        }
        if (propId == "Torque")        { rotor.Torque = ParseF(value); msg = $"{label}.Torque = {rotor.Torque:0.##}"; return true; }
        if (propId == "BrakingTorque") { rotor.BrakingTorque = ParseF(value); msg = $"{label}.BrakingTorque = {rotor.BrakingTorque:0.##}"; return true; }
        if (propId == "LowerLimitDeg") { rotor.LowerLimitDeg = ParseF(value); msg = $"{label}.LowerLimitDeg = {rotor.LowerLimitDeg:0.##}"; return true; }
        if (propId == "UpperLimitDeg") { rotor.UpperLimitDeg = ParseF(value); msg = $"{label}.UpperLimitDeg = {rotor.UpperLimitDeg:0.##}"; return true; }
    }
    var door = block as IMyDoor;
    if (door != null && propId == "Open")
    {
        if (value.Equals("true", StringComparison.OrdinalIgnoreCase)) door.OpenDoor(); else door.CloseDoor();
        msg = $"{label}.Open = {value}";
        return true;
    }

    var connector = block as IMyShipConnector;
    if (connector != null && propId == "IsConnected")
    {
        if (value.Equals("true", StringComparison.OrdinalIgnoreCase)) connector.Connect(); else connector.Disconnect();
        msg = $"{label}.Connect = {value}";
        return true;
    }

    var gear = block as IMyLandingGear;
    if (gear != null)
    {
        if (propId == "AutoLock") { gear.AutoLock = value.Equals("true", StringComparison.OrdinalIgnoreCase); msg = $"{label}.AutoLock = {gear.AutoLock}"; return true; }
        if (propId == "Lock")     { if (value.Equals("true", StringComparison.OrdinalIgnoreCase)) gear.Lock(); else gear.Unlock(); msg = $"{label}.Lock = {value}"; return true; }
    }

    var tank = block as IMyGasTank;
    if (tank != null && propId == "Stockpile")
    {
        tank.Stockpile = value.Equals("true", StringComparison.OrdinalIgnoreCase);
        msg = $"{label}.Stockpile = {tank.Stockpile}";
        return true;
    }

    var battery = block as IMyBatteryBlock;
    if (battery != null && propId == "ChargeMode")
    {
        if (value.Equals("Recharge", StringComparison.OrdinalIgnoreCase)) battery.ChargeMode = ChargeMode.Recharge;
        else if (value.Equals("Discharge", StringComparison.OrdinalIgnoreCase)) battery.ChargeMode = ChargeMode.Discharge;
        else battery.ChargeMode = ChargeMode.Auto;
        msg = $"{label}.ChargeMode = {battery.ChargeMode}";
        return true;
    }

    return false;
}

private void HandleGetProperty(string[] p)
{
    if (p.Length < 3) { Reply("ERR", "GET_PROP incompleto"); return; }
    string blockName = p[1];
    string propId = p[2];

    var block = FindBlock(blockName);
    if (block == null) { Reply("ERR", $"Bloque '{blockName}' no encontrado"); return; }

    string label = string.IsNullOrEmpty(block.CustomName) ? blockName : block.CustomName;

    string ifaceResult;
    if (TryGetInterfaceProperty(block, propId, label, out ifaceResult)) { Reply("OK", ifaceResult); return; }

    var prop = block.GetProperty(propId);
    if (prop == null) { Reply("ERR", $"Propiedad '{propId}' no existe en '{label}'"); return; }

    try
    {
        string valueStr;
        switch (prop.TypeName)
        {
            case "Boolean": valueStr = prop.AsBool().GetValue(block) ? "true" : "false"; break;
            case "Float":   valueStr = prop.AsFloat().GetValue(block).ToString("0.##", _inv); break;
            case "Color":
                var c = prop.AsColor().GetValue(block);
                valueStr = $"{c.R},{c.G},{c.B}";
                break;
            case "Int64":
            case "Enum":
                var ip = prop as ITerminalProperty<long>;
                if (ip != null) valueStr = ip.GetValue(block).ToString(); else { Reply("ERR", $"No se pudo leer '{propId}'"); return; }
                break;
            case "String":
                var sp = prop as ITerminalProperty<string>;
                if (sp != null) valueStr = sp.GetValue(block); else { Reply("ERR", $"No se pudo leer '{propId}'"); return; }
                break;
            default:
                Reply("ERR", $"Tipo '{prop.TypeName}' no soportado");
                return;
        }
        Reply("OK", $"{label}.{prop.Id} = {valueStr}");
    }
    catch (Exception ex) { Reply("ERR", $"Error leyendo {label}.{propId}: {ex.Message}"); }
}

private bool TryGetInterfaceProperty(IMyTerminalBlock block, string propId, string label, out string result)
{
    result = null;

    var battery = block as IMyBatteryBlock;
    if (battery != null)
    {
        if (propId.Equals("CurrentStoredPower", StringComparison.OrdinalIgnoreCase) || propId == "charge" || propId == "energy")
        {
            float pct = battery.MaxStoredPower > 0f ? (battery.CurrentStoredPower / battery.MaxStoredPower) * 100f : 0f;
            result = $"{label}: {battery.CurrentStoredPower:0.00}/{battery.MaxStoredPower:0.00} MWh ({pct:0}%)";
            return true;
        }
        if (propId.Equals("MaxStoredPower", StringComparison.OrdinalIgnoreCase))
        {
            result = $"{label} capacidad: {battery.MaxStoredPower:0.00} MWh";
            return true;
        }
    }

    var piston = block as IMyPistonBase;
    if (piston != null)
    {
        if (propId == "Velocity")    { result = $"{label}.Velocity = {piston.Velocity:0.##}"; return true; }
        if (propId == "MaxVelocity") { result = $"{label}.MaxVelocity = {piston.MaxVelocity:0.##}"; return true; }
        if (propId == "CurrentPosition") { result = $"{label}.Position = {piston.CurrentPosition:0.##}"; return true; }
    }

    var rotor = block as IMyMotorStator;
    if (rotor != null)
    {
        if (propId == "Angle")         { result = $"{label}.Angle = {rotor.Angle:0.##}"; return true; }
        if (propId == "RotorLock")     { result = $"{label}.RotorLock = {rotor.RotorLock}"; return true; }
        if (propId == "Torque")        { result = $"{label}.Torque = {rotor.Torque:0.##}"; return true; }
        if (propId == "BrakingTorque") { result = $"{label}.BrakingTorque = {rotor.BrakingTorque:0.##}"; return true; }
    }

    var door = block as IMyDoor;
    if (door != null)
    {
        if (propId == "Open")      { result = $"{label}.Open = {(door.Status == DoorStatus.Open || door.Status == DoorStatus.Opening)}"; return true; }
        if (propId == "OpenRatio") { result = $"{label}.OpenRatio = {door.OpenRatio:0.##}"; return true; }
        if (propId == "Status")    { result = $"{label}.Status = {door.Status}"; return true; }
    }

    var connector = block as IMyShipConnector;
    if (connector != null)
    {
        if (propId == "IsConnected") { result = $"{label}.IsConnected = {connector.IsConnected}"; return true; }
        if (propId == "Status")      { result = $"{label}.Status = {connector.Status}"; return true; }
    }

    var gear = block as IMyLandingGear;
    if (gear != null)
    {
        if (propId == "IsLocked") { result = $"{label}.IsLocked = {gear.IsLocked}"; return true; }
        if (propId == "LockMode") { result = $"{label}.LockMode = {gear.LockMode}"; return true; }
        if (propId == "AutoLock") { result = $"{label}.AutoLock = {gear.AutoLock}"; return true; }
    }

    var tank = block as IMyGasTank;
    if (tank != null)
    {
        if (propId == "FilledRatio") { result = $"{label}.FilledRatio = {(tank.FilledRatio * 100f):0.##}%"; return true; }
        if (propId == "Stockpile")   { result = $"{label}.Stockpile = {tank.Stockpile}"; return true; }
    }

    var prod = block as IMyProductionBlock;
    if (prod != null)
    {
        if (propId == "IsProducing")   { result = $"{label}.IsProducing = {prod.IsProducing}"; return true; }
        if (propId == "IsQueueEmpty")  { result = $"{label}.IsQueueEmpty = {prod.IsQueueEmpty}"; return true; }
    }

    var power = block as IMyPowerProducer;
    if (power != null)
    {
        if (propId == "CurrentOutput") { result = $"{label}.CurrentOutput = {power.CurrentOutput:0.##} MW"; return true; }
        if (propId == "MaxOutput")     { result = $"{label}.MaxOutput = {power.MaxOutput:0.##} MW"; return true; }
    }

    var gyro = block as IMyGyro;
    if (gyro != null)
    {
        if (propId == "Pitch") { result = $"{label}.Pitch = {gyro.Pitch:0.##}"; return true; }
        if (propId == "Yaw")   { result = $"{label}.Yaw = {gyro.Yaw:0.##}"; return true; }
        if (propId == "Roll")  { result = $"{label}.Roll = {gyro.Roll:0.##}"; return true; }
    }

    var thrust = block as IMyThrust;
    if (thrust != null && (propId == "ThrustOverridePercentage" || propId == "ThrustOverride"))
    {
        result = $"{label}.ThrustOverride = {(thrust.ThrustOverridePercentage * 100f):0.##}%";
        return true;
    }

    return false;
}

private void HandleListProps(string[] p)
{
    if (p.Length < 2) { Reply("ERR", "LIST_PROPS sin bloque"); return; }
    string blockName = p[1];

    var block = FindBlock(blockName);
    if (block == null) { Reply("ERR", $"Bloque '{blockName}' no encontrado"); return; }

    var props = new List<ITerminalProperty>();
    block.GetProperties(props, null);

    var names = new List<string>();
    foreach (var pr in props)
        names.Add($"{pr.Id}({pr.TypeName})");

    string label = string.IsNullOrEmpty(block.CustomName) ? blockName : block.CustomName;
    Reply("OK", $"Props de {label}: {string.Join(", ", names)}");
}
