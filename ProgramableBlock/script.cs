private string _last = "";

public Program()
{
    Runtime.UpdateFrequency = UpdateFrequency.Update10;
}

public void Main(string argument, UpdateType updateSource)
{
    string data = Me.CustomData;
    if (string.IsNullOrEmpty(data)) return;
    if (data.StartsWith("STATE|")) return;
    if (data == _last) return;
    _last = data;
    Me.CustomData = "";

    var commands = data.Split(';');
    foreach (var cmd in commands)
    {
        string trimmed = cmd.Trim();
        if (string.IsNullOrEmpty(trimmed)) continue;
        ProcessCommand(trimmed);
    }
}

private void ProcessCommand(string data)
{
    var p = data.Split('|');
    if (p.Length == 0) return;

    Echo("CMD: " + data);

    if (p[0] == "STOP")       { HandleStop(); return; }
    if (p[0] == "LIGHTS")     { HandleLights(p); return; }
    if (p[0] == "THRUST")     { HandleThrust(p); return; }
    if (p[0] == "GYRO")       { HandleGyro(p); return; }
    if (p[0] == "ACTIVATE")   { HandleActivate(p); return; }
    if (p[0] == "INVOKE")     { HandleInvoke(p); return; }
    if (p[0] == "SET_PROP")   { HandleSetProperty(p); return; }
    if (p[0] == "GET_PROP")   { HandleGetProperty(p); return; }
    if (p[0] == "LIST_PROPS") { HandleListProps(p); return; }

    Echo("Accion desconocida: " + p[0]);
}

private IMyTerminalBlock FindBlock(string name)
{
    var block = GridTerminalSystem.GetBlockWithName(name);
    if (block != null) return block;

    var all = new List<IMyTerminalBlock>();
    GridTerminalSystem.GetBlocksOfType<IMyTerminalBlock>(all, null);

    foreach (var b in all)
    {
        string cn = b.CustomName;
        if (cn != null && cn.Equals(name, StringComparison.OrdinalIgnoreCase))
            return b;
    }

    foreach (var b in all)
    {
        string sub = b.BlockDefinition.SubtypeName;
        if (sub != null && sub.Equals(name, StringComparison.OrdinalIgnoreCase))
            return b;
    }

    foreach (var b in all)
    {
        string cn = b.CustomName;
        if (cn != null && cn.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
            return b;
    }

    foreach (var b in all)
    {
        string sub = b.BlockDefinition.SubtypeName;
        if (sub != null && sub.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
            return b;
    }

    return null;
}

private float ParseF(string s)
{
    float v;
    float.TryParse(s, out v);
    return v;
}

private List<IMyThrust> Thrusters()
{
    var list = new List<IMyThrust>();
    GridTerminalSystem.GetBlocksOfType<IMyThrust>(list, null);
    return list;
}

private List<IMyGyro> Gyros()
{
    var list = new List<IMyGyro>();
    GridTerminalSystem.GetBlocksOfType<IMyGyro>(list, null);
    return list;
}

private void HandleStop()
{
    foreach (var t in Thrusters()) t.ThrustOverridePercentage = 0f;
    foreach (var g in Gyros()) { g.GyroOverride = false; g.Pitch = 0f; g.Yaw = 0f; g.Roll = 0f; }

    var ships = new List<IMyShipController>();
    GridTerminalSystem.GetBlocksOfType<IMyShipController>(ships, null);
    foreach (var s in ships) s.DampenersOverride = true;
    Echo("STOP");
}

private void HandleLights(string[] p)
{
    if (p.Length < 2) return;
    bool on = p[1] == "true";
    int count = 0;

    var lights = new List<IMyLightingBlock>();
    GridTerminalSystem.GetBlocksOfType<IMyLightingBlock>(lights, null);
    foreach (var l in lights) { l.Enabled = on; count++; }

    var reflectors = new List<IMyReflectorLight>();
    GridTerminalSystem.GetBlocksOfType<IMyReflectorLight>(reflectors, null);
    foreach (var r in reflectors) { r.Enabled = on; count++; }

    Echo($"LIGHTS {(on ? "ON" : "OFF")} ({count} bloques)");
}

private void HandleThrust(string[] p)
{
    if (p.Length < 3) return;
    string axis = p[1];
    float value = Math.Abs(ParseF(p[2]));
    if (value > 1f) value = 1f;

    var grid = Me.CubeGrid.WorldMatrix;
    Vector3D target;
    if      (axis == "forward")  target = -grid.Forward;
    else if (axis == "backward") target =  grid.Forward;
    else if (axis == "left")     target = -grid.Right;
    else if (axis == "right")    target =  grid.Right;
    else if (axis == "up")       target = -grid.Up;
    else if (axis == "down")     target =  grid.Up;
    else { Echo("THRUST eje desconocido: " + axis); return; }

    int applied = 0;
    foreach (var t in Thrusters())
    {
        var dir = t.WorldMatrix.Forward;
        bool aligned = Vector3D.Dot(dir, target) > 0.9;
        t.ThrustOverridePercentage = aligned ? value : 0f;
        if (aligned) applied++;
    }
    Echo($"THRUST {axis} {value} ({applied} thrusters)");
}

private void HandleGyro(string[] p)
{
    if (p.Length < 4) return;
    float pitch = ParseF(p[1]);
    float yaw   = ParseF(p[2]);
    float roll  = ParseF(p[3]);

    int count = 0;
    foreach (var g in Gyros())
    {
        g.GyroOverride = true;
        g.Pitch = pitch;
        g.Yaw   = yaw;
        g.Roll  = roll;
        count++;
    }
    Echo($"GYRO {pitch} {yaw} {roll} ({count} gyros)");
}

private void HandleActivate(string[] p)
{
    if (p.Length < 2) return;
    string blockName = p[1];
    var block = FindBlock(blockName);
    if (block == null) { Echo("ACTIVATE: bloque no encontrado: " + blockName); return; }

    var timer = block as IMyTimerBlock;
    if (timer != null) { timer.StartCountdown(); Echo("ACTIVATE Timer: " + blockName); return; }

    var functional = block as IMyFunctionalBlock;
    if (functional != null) { functional.Enabled = true; Echo("ACTIVATE Functional: " + blockName); return; }

    Echo("ACTIVATE: tipo no soportado: " + blockName);
}

private void HandleInvoke(string[] p)
{
    if (p.Length < 3) return;
    string blockName = p[1];
    string method = p[2];

    var block = FindBlock(blockName);
    if (block == null) { Echo("INVOKE: bloque no encontrado: " + blockName); return; }

    if (method == "StartCountdown")  { var t = block as IMyTimerBlock; if (t != null) { t.StartCountdown();  Echo("INVOKE " + blockName + ".StartCountdown"); return; } }
    if (method == "StopCountdown")   { var t = block as IMyTimerBlock; if (t != null) { t.StopCountdown();   Echo("INVOKE " + blockName + ".StopCountdown"); return; } }
    if (method == "Trigger")         { var t = block as IMyTimerBlock; if (t != null) { t.Trigger();         Echo("INVOKE " + blockName + ".Trigger"); return; } }

    if (method == "Connect")         { var c = block as IMyShipConnector; if (c != null) { c.Connect();    Echo("INVOKE " + blockName + ".Connect"); return; } }
    if (method == "Disconnect")      { var c = block as IMyShipConnector; if (c != null) { c.Disconnect(); Echo("INVOKE " + blockName + ".Disconnect"); return; } }

    if (method == "OpenDoor")        { var d = block as IMyDoor; if (d != null) { d.OpenDoor();  Echo("INVOKE " + blockName + ".OpenDoor"); return; } }
    if (method == "CloseDoor")       { var d = block as IMyDoor; if (d != null) { d.CloseDoor(); Echo("INVOKE " + blockName + ".CloseDoor"); return; } }
    if (method == "Open")            { var d = block as IMyDoor; if (d != null) { d.OpenDoor();  Echo("INVOKE " + blockName + ".Open"); return; } }
    if (method == "Close")           { var d = block as IMyDoor; if (d != null) { d.CloseDoor(); Echo("INVOKE " + blockName + ".Close"); return; } }

    if (method == "Extend")          { var pi = block as IMyPistonBase; if (pi != null) { pi.Extend();  Echo("INVOKE " + blockName + ".Extend"); return; } }
    if (method == "Retract")         { var pi = block as IMyPistonBase; if (pi != null) { pi.Retract(); Echo("INVOKE " + blockName + ".Retract"); return; } }
    if (method == "Reverse")         { var pi = block as IMyPistonBase; if (pi != null) { pi.Reverse(); Echo("INVOKE " + blockName + ".Reverse"); return; } }

    if (method == "Attach")          { var r = block as IMyMotorStator; if (r != null) { r.Attach(); Echo("INVOKE " + blockName + ".Attach"); return; } }
    if (method == "Detach")          { var r = block as IMyMotorStator; if (r != null) { r.Detach(); Echo("INVOKE " + blockName + ".Detach"); return; } }

    if (method == "Lock")            { var lg = block as IMyLandingGear; if (lg != null) { lg.Lock();   Echo("INVOKE " + blockName + ".Lock"); return; } }
    if (method == "Unlock")          { var lg = block as IMyLandingGear; if (lg != null) { lg.Unlock(); Echo("INVOKE " + blockName + ".Unlock"); return; } }

    if (method == "Toggle")          { var f = block as IMyFunctionalBlock; if (f != null) { f.Enabled = !f.Enabled; Echo("INVOKE " + blockName + ".Toggle"); return; } }
    if (method == "TurnOn")          { var f = block as IMyFunctionalBlock; if (f != null) { f.Enabled = true;   Echo("INVOKE " + blockName + ".TurnOn"); return; } }
    if (method == "TurnOff")         { var f = block as IMyFunctionalBlock; if (f != null) { f.Enabled = false;  Echo("INVOKE " + blockName + ".TurnOff"); return; } }
    if (method == "Enable")          { var f = block as IMyFunctionalBlock; if (f != null) { f.Enabled = true;   Echo("INVOKE " + blockName + ".Enable"); return; } }
    if (method == "Disable")         { var f = block as IMyFunctionalBlock; if (f != null) { f.Enabled = false;  Echo("INVOKE " + blockName + ".Disable"); return; } }

    Echo("INVOKE: método no soportado o bloque incompatible: " + blockName + "." + method);
}

private void HandleSetProperty(string[] p)
{
    if (p.Length < 5) return;
    string blockName = p[1];
    string propId = p[2];
    string value = p[4];

    var block = FindBlock(blockName);
    if (block == null) { Echo("SET_PROP: bloque no encontrado: " + blockName); return; }

    var terminal = block as IMyTerminalBlock;
    if (terminal != null)
    {
        if (propId == "ShowOnHUD")
        {
            terminal.ShowOnHUD = (value == "true");
            Echo($"SET_PROP {blockName}.ShowOnHUD = {terminal.ShowOnHUD}");
            return;
        }
        if (propId == "ShowInTerminal")
        {
            terminal.ShowInTerminal = (value == "true");
            Echo($"SET_PROP {blockName}.ShowInTerminal = {terminal.ShowInTerminal}");
            return;
        }
        if (propId == "ShowInInventory")
        {
            terminal.ShowInInventory = (value == "true");
            Echo($"SET_PROP {blockName}.ShowInInventory = {terminal.ShowInInventory}");
            return;
        }
        if (propId == "ShowInToolbarConfig")
        {
            terminal.ShowInToolbarConfig = (value == "true");
            Echo($"SET_PROP {blockName}.ShowInToolbarConfig = {terminal.ShowInToolbarConfig}");
            return;
        }
        if (propId == "Name" || propId == "CustomName")
        {
            terminal.CustomName = value;
            Echo($"SET_PROP {blockName}.CustomName = {value}");
            return;
        }
    }

    var light = block as IMyLightingBlock;
    if (light != null)
    {
        if (propId == "Intensity") { float v; float.TryParse(value, out v); light.Intensity = v; Echo($"SET_PROP {blockName}.Intensity = {v}"); return; }
        if (propId == "Color")
        {
            var parts = value.Split(',');
            if (parts.Length == 3)
            {
                light.Color = new Color(float.Parse(parts[0]), float.Parse(parts[1]), float.Parse(parts[2]));
                Echo($"SET_PROP {blockName}.Color = {value}");
                return;
            }
        }
        if (propId == "Falloff") { float v; float.TryParse(value, out v); light.Falloff = v; Echo($"SET_PROP {blockName}.Falloff = {v}"); return; }
        if (propId == "Radius") { float v; float.TryParse(value, out v); light.Radius = v; Echo($"SET_PROP {blockName}.Radius = {v}"); return; }
        if (propId == "BlinkIntervalSeconds") { float v; float.TryParse(value, out v); light.BlinkIntervalSeconds = v; Echo($"SET_PROP {blockName}.BlinkIntervalSeconds = {v}"); return; }
        if (propId == "BlinkLength") { float v; float.TryParse(value, out v); light.BlinkLength = v; Echo($"SET_PROP {blockName}.BlinkLength = {v}"); return; }
        if (propId == "BlinkOffset") { float v; float.TryParse(value, out v); light.BlinkOffset = v; Echo($"SET_PROP {blockName}.BlinkOffset = {v}"); return; }
    }

    var thrust = block as IMyThrust;
    if (thrust != null)
    {
        if (propId == "ThrustOverridePercentage" || propId == "ThrustOverride")
        {
            float v; float.TryParse(value, out v);
            thrust.ThrustOverridePercentage = v;
            Echo($"SET_PROP {blockName}.ThrustOverridePercentage = {v}");
            return;
        }
    }

    var battery = block as IMyBatteryBlock;
    if (battery != null)
    {
        if (propId == "ChargeMode")
        {
            if (value == "Recharge") battery.ChargeMode = ChargeMode.Recharge;
            else if (value == "Discharge") battery.ChargeMode = ChargeMode.Discharge;
            else battery.ChargeMode = ChargeMode.Auto;
            Echo($"SET_PROP {blockName}.ChargeMode = {battery.ChargeMode}");
            return;
        }
    }

    var props = new List<ITerminalProperty>();
    block.GetProperties(props, null);
    ITerminalProperty target = null;
    foreach (var pr in props)
        if (pr.Id == propId) { target = pr; break; }
    if (target == null) { Echo("SET_PROP: propiedad no encontrada: " + propId + " en " + blockName); return; }

    try
    {
        if (target.TypeName == "Boolean")
            target.AsBool().SetValue(block, value == "true");
        else if (target.TypeName == "Float")
        {
            float v; float.TryParse(value, out v);
            target.AsFloat().SetValue(block, v);
        }
        else if (target.TypeName == "Color")
        {
            var parts = value.Split(',');
            if (parts.Length == 3)
            {
                var c = new Color(float.Parse(parts[0]), float.Parse(parts[1]), float.Parse(parts[2]));
                target.AsColor().SetValue(block, c);
            }
        }
        else if (target.TypeName == "Int64" || target.TypeName == "Enum")
        {
            long v; long.TryParse(value, out v);
            var intProp = target as ITerminalProperty<long>;
            if (intProp != null) intProp.SetValue(block, v);
            else { Echo("SET_PROP: no se pudo convertir a Int64"); return; }
        }
        else if (target.TypeName == "String")
        {
            var strProp = target as ITerminalProperty<string>;
            if (strProp != null) strProp.SetValue(block, value);
            else { Echo("SET_PROP: no se pudo convertir a String"); return; }
        }
        else { Echo("SET_PROP: tipo no soportado: " + target.TypeName); return; }
        Echo($"SET_PROP {blockName}.{propId} = {value}");
    }
    catch (Exception ex) { Echo("SET_PROP error: " + ex.Message); }
}

private void HandleGetProperty(string[] p)
{
    if (p.Length < 3) return;
    string blockName = p[1];
    string propId = p[2];

    var block = FindBlock(blockName);
    if (block == null) { Echo("GET_PROP: bloque no encontrado: " + blockName); return; }

    var battery = block as IMyBatteryBlock;
    if (battery != null && (propId == "CurrentStoredPower" || propId == "charge" || propId == "energy"))
    {
        string v = battery.CurrentStoredPower.ToString();
        Me.CustomData = $"STATE|GET|{blockName}|CurrentStoredPower|{v}";
        Echo($"GET_PROP {blockName}.CurrentStoredPower = {v}");
        return;
    }

    if (battery != null && (propId == "MaxStoredPower" || propId == "maxpower" || propId == "capacidad"))
    {
        string v = battery.MaxStoredPower.ToString();
        Me.CustomData = $"STATE|GET|{blockName}|MaxStoredPower|{v}";
        Echo($"GET_PROP {blockName}.MaxStoredPower = {v}");
        return;
    }

    var props = new List<ITerminalProperty>();
    block.GetProperties(props, null);

    ITerminalProperty target = null;
    foreach (var pr in props)
        if (pr.Id == propId) { target = pr; break; }

    if (target == null) { Echo("GET_PROP: propiedad no encontrada: " + propId); return; }

    string valueStr = "";

    try
    {
        if (target.TypeName == "Boolean")
            valueStr = target.AsBool().GetValue(block).ToString();
        else if (target.TypeName == "Float")
            valueStr = target.AsFloat().GetValue(block).ToString();
        else if (target.TypeName == "Color")
        {
            var c = target.AsColor().GetValue(block);
            valueStr = $"{c.R},{c.G},{c.B}";
        }
        else if (target.TypeName == "Int64" || target.TypeName == "Enum")
        {
            var intProp = target as ITerminalProperty<long>;
            if (intProp != null) valueStr = intProp.GetValue(block).ToString();
            else { Echo("GET_PROP: no se pudo leer Int64"); return; }
        }
        else if (target.TypeName == "String")
        {
            var strProp = target as ITerminalProperty<string>;
            if (strProp != null) valueStr = strProp.GetValue(block);
            else { Echo("GET_PROP: no se pudo leer String"); return; }
        }
        else { Echo("GET_PROP: tipo no soportado: " + target.TypeName); return; }
    }
    catch (Exception ex) { Echo("GET_PROP error: " + ex.Message); return; }

    Me.CustomData = $"STATE|GET|{blockName}|{propId}|{valueStr}";
    Echo($"GET_PROP {blockName}.{propId} = {valueStr}");
}

private void HandleListProps(string[] p)
{
    if (p.Length < 2) return;
    string blockName = p[1];

    var block = FindBlock(blockName);
    if (block == null) { Echo("LIST_PROPS: bloque no encontrado: " + blockName); return; }

    var props = new List<ITerminalProperty>();
    block.GetProperties(props, null);

    var sb = new System.Text.StringBuilder();
    sb.Append("STATE|LIST|").Append(blockName).Append("|");
    foreach (var pr in props)
        sb.Append(pr.Id).Append(":").Append(pr.TypeName).Append(";");

    Me.CustomData = sb.ToString();
    Echo($"LIST_PROPS {blockName}: {props.Count} propiedades");
}
