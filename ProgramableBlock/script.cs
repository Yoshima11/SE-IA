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
        case "STOP":         HandleStop(); break;
        case "LIGHTS":       HandleLights(p); break;
        case "THRUST":       HandleThrust(p); break;
        case "GYRO":         HandleGyro(p); break;
        case "ACTIVATE":     HandleActivate(p); break;
        case "INVOKE":       HandleInvoke(p); break;
        case "INVOKE_ID":    HandleInvokeById(p); break;
        case "SET_PROP":     HandleSetProperty(p); break;
        case "SET_PROP_ID":  HandleSetPropertyById(p); break;
        case "GET_PROP":     HandleGetProperty(p); break;
        case "LIST_PROPS":   HandleListProps(p); break;
        case "PRODUCE":      HandleProduce(p, false); break;
        case "DISASSEMBLE":  HandleProduce(p, true); break;
        case "CLEAR_QUEUE":  HandleClearQueue(p); break;
        case "MOVE":         HandleMoveItems(p); break;
        case "ACTIVATE_ID":  HandleActivateById(p); break;
        case "GET_PROP_ID":  HandleGetPropertyById(p); break;
        case "LIST_PROPS_ID":HandleListPropsById(p); break;
        default:             Reply("ERR", $"Acción desconocida: {p[0]}"); break;
    }
}

private IMyTerminalBlock FindBlockById(long entityId)
{
    var block = GridTerminalSystem.GetBlockWithId(entityId);
    if (block == null || !Me.IsSameConstructAs(block)) return null;
    return block;
}

private IMyTerminalBlock FindBlock(string name)
{
    var matches = FindAllMatchingBlocks(name);
    return matches.Count > 0 ? matches[0] : null;
}

private List<IMyTerminalBlock> FindAllMatchingBlocks(string name)
{
    var matches = new List<IMyTerminalBlock>();
    if (string.IsNullOrEmpty(name)) return matches;

    var all = new List<IMyTerminalBlock>();
    GridTerminalSystem.GetBlocksOfType<IMyTerminalBlock>(all, b => Me.IsSameConstructAs(b));
    Echo($"FindAllMatchingBlocks('{name}'): PB ve {all.Count} bloques");

    // 1. Coincidencia exacta de CustomName
    foreach (var b in all)
        if (!string.IsNullOrEmpty(b.CustomName) && b.CustomName.Equals(name, StringComparison.OrdinalIgnoreCase))
            matches.Add(b);
    if (matches.Count > 0) return matches;

    // 2. Coincidencia exacta de SubtypeName
    foreach (var b in all)
        if (!string.IsNullOrEmpty(b.BlockDefinition.SubtypeName) && b.BlockDefinition.SubtypeName.Equals(name, StringComparison.OrdinalIgnoreCase))
            matches.Add(b);
    if (matches.Count > 0) return matches;

    // 3. Subcadena en CustomName
    foreach (var b in all)
        if (!string.IsNullOrEmpty(b.CustomName) && b.CustomName.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
        {
            matches.Add(b);
            if (matches.Count <= 5) Echo($"Match parcial: '{b.CustomName}'");
        }

    // 4. Subcadena en SubtypeName
    foreach (var b in all)
        if (!string.IsNullOrEmpty(b.BlockDefinition.SubtypeName) && b.BlockDefinition.SubtypeName.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
            matches.Add(b);

    return matches;
}

private List<IMyTerminalBlock> FindBlocksOrGroup(string name)
{
    if (string.IsNullOrEmpty(name)) return new List<IMyTerminalBlock>();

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
        matchedGroup.GetBlocksOfType<IMyTerminalBlock>(groupBlocks, b => Me.IsSameConstructAs(b));
        if (groupBlocks.Count > 0) return groupBlocks;
    }

    return FindAllMatchingBlocks(name);
}

private float ParseF(string s, float fallback = 0f)
{
    float v;
    return float.TryParse(s, System.Globalization.NumberStyles.Float, _inv, out v) ? v : fallback;
}

private List<IMyThrust> Thrusters()
{
    var list = new List<IMyThrust>();
    GridTerminalSystem.GetBlocksOfType<IMyThrust>(list, b => Me.IsSameConstructAs(b));
    return list;
}

private List<IMyGyro> Gyros()
{
    var list = new List<IMyGyro>();
    GridTerminalSystem.GetBlocksOfType<IMyGyro>(list, b => Me.IsSameConstructAs(b));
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
    GridTerminalSystem.GetBlocksOfType<IMyShipController>(ships, b => Me.IsSameConstructAs(b));
    foreach (var s in ships) s.DampenersOverride = true;

    Reply("OK", "Nave detenida e inercia activada");
}

private void HandleLights(string[] p)
{
    if (p.Length < 2) { Reply("ERR", "LIGHTS sin parámetro"); return; }
    bool on = p[1].Equals("true", StringComparison.OrdinalIgnoreCase);
    int count = 0;

    var lights = new List<IMyLightingBlock>();
    GridTerminalSystem.GetBlocksOfType<IMyLightingBlock>(lights, b => Me.IsSameConstructAs(b));
    foreach (var l in lights) { l.Enabled = on; count++; }

    Reply("OK", $"{count} luces {(on ? "encendidas" : "apagadas")}");
}

private MatrixD GetReferenceOrientation()
{
    var controllers = new List<IMyShipController>();
    GridTerminalSystem.GetBlocksOfType<IMyShipController>(controllers, b => Me.IsSameConstructAs(b) && b.CanControlShip);

    IMyShipController best = null;
    foreach (var c in controllers)
    {
        if (c.IsUnderControl) { best = c; break; }
        if (c.IsMainCockpit && best == null) best = c;
    }
    if (best == null && controllers.Count > 0)
        best = controllers[0];

    return best != null ? best.WorldMatrix : Me.WorldMatrix;
}

private void HandleThrust(string[] p)
{
    if (p.Length < 3) { Reply("ERR", "THRUST incompleto"); return; }
    string axis = p[1].ToLowerInvariant();
    float value = Math.Abs(ParseF(p[2]));
    if (value > 1f) value = 1f;

    var refMatrix = GetReferenceOrientation();
    Vector3D target;
    switch (axis)
    {
        // En SE, los propulsores apuntan su escape (Forward) en dirección opuesta al movimiento deseado
        case "forward":  target = -refMatrix.Forward; break;
        case "backward": target =  refMatrix.Forward; break;
        case "left":     target = -refMatrix.Right;   break;
        case "right":    target =  refMatrix.Right;   break;
        case "up":       target = -refMatrix.Up;      break;
        case "down":     target =  refMatrix.Up;      break;
        default:
            Reply("ERR", $"Eje de empuje desconocido: {axis}");
            return;
    }

    int applied = 0;
    foreach (var t in Thrusters())
    {
        if (!t.Enabled) t.Enabled = true;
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

private void HandleInvokeById(string[] p)
{
    if (p.Length < 3) { Reply("ERR", "INVOKE_ID incompleto"); return; }
    long entityId;
    if (!long.TryParse(p[1], out entityId)) { Reply("ERR", $"EntityId inválido: '{p[1]}'"); return; }
    string method = p[2];

    var block = FindBlockById(entityId);
    if (block == null) { Reply("ERR", $"Bloque ID {entityId} no encontrado"); return; }

    string msg;
    if (InvokeOnSingleBlock(block, method, out msg))
        Reply("OK", msg);
    else
        Reply("ERR", $"Bloque ID {entityId} no soporta '{method}'");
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
    else if (okCount == 1)
        Reply("OK", lastMsg);
    else
        Reply("OK", $"'{targetName}': {method} aplicado a {okCount}/{targets.Count} bloques");
}

private bool InvokeOnSingleBlock(IMyTerminalBlock block, string method, out string msg)
{
    string label = string.IsNullOrEmpty(block.CustomName) ? block.BlockDefinition.SubtypeName : block.CustomName;
    msg = "";

    switch (method)
    {
        case "StartCountdown":
            var t1 = block as IMyTimerBlock;
            if (t1 != null) { t1.Enabled = true; t1.StartCountdown(); msg = $"{label}: cuenta regresiva iniciada"; return true; }
            break;
        case "StopCountdown":
            var t2 = block as IMyTimerBlock;
            if (t2 != null) { t2.StopCountdown(); msg = $"{label}: cuenta regresiva detenida"; return true; }
            break;
        case "Trigger":
            var t3 = block as IMyTimerBlock;
            if (t3 != null) { t3.Enabled = true; t3.Trigger(); msg = $"{label}: activado"; return true; }
            break;
        case "Connect":
            var c1 = block as IMyShipConnector;
            if (c1 != null)
            {
                c1.Enabled = true;
                c1.Connect();
                if (c1.Status == MyShipConnectorStatus.Connected)
                {
                    string otherName = c1.OtherConnector?.CubeGrid?.CustomName ?? "otra grilla";
                    msg = $"{label}: conectado con '{otherName}'";
                }
                else
                {
                    msg = $"{label}: sin conector en rango para acoplar ({c1.Status})";
                }
                return true;
            }
            break;
        case "Disconnect":
            var c2 = block as IMyShipConnector;
            if (c2 != null)
            {
                c2.Disconnect();
                msg = $"{label}: desconectado";
                return true;
            }
            break;
        case "SwitchLock":
            var c3 = block as IMyShipConnector;
            if (c3 != null)
            {
                c3.Enabled = true;
                c3.ToggleConnect();
                msg = $"{label}: {(c3.Status == MyShipConnectorStatus.Connected ? "conectado" : "desconectado")}";
                return true;
            }
            var lg3 = block as IMyLandingGear;
            if (lg3 != null)
            {
                lg3.Enabled = true;
                lg3.ToggleLock();
                msg = $"{label}: {(lg3.IsLocked ? "bloqueado" : "desbloqueado")}";
                return true;
            }
            break;
        case "OpenDoor":
        case "Open":
            var d1 = block as IMyDoor;
            if (d1 != null)
            {
                d1.Enabled = true;
                d1.OpenDoor();
                msg = $"{label}: abriendo puerta";
                return true;
            }
            break;
        case "CloseDoor":
        case "Close":
            var d2 = block as IMyDoor;
            if (d2 != null)
            {
                d2.Enabled = true;
                d2.CloseDoor();
                msg = $"{label}: cerrando puerta";
                return true;
            }
            break;
        case "Extend":
            var pi1 = block as IMyPistonBase;
            if (pi1 != null)
            {
                pi1.Enabled = true;
                if (Math.Abs(pi1.Velocity) < 0.05f) pi1.Velocity = 2.0f;
                pi1.Extend();
                msg = $"{label}: extendiendo ({pi1.Velocity:0.##} m/s)";
                return true;
            }
            break;
        case "Retract":
            var pi2 = block as IMyPistonBase;
            if (pi2 != null)
            {
                pi2.Enabled = true;
                if (Math.Abs(pi2.Velocity) < 0.05f) pi2.Velocity = -2.0f;
                pi2.Retract();
                msg = $"{label}: retrayendo ({pi2.Velocity:0.##} m/s)";
                return true;
            }
            break;
        case "Reverse":
            var dRev = block as IMyDoor;
            if (dRev != null)
            {
                dRev.Enabled = true;
                dRev.ToggleDoor();
                bool opening = dRev.Status == DoorStatus.Opening || dRev.Status == DoorStatus.Open;
                msg = $"{label}: {(opening ? "abriendo" : "cerrando")} puerta";
                return true;
            }
            var pi3 = block as IMyPistonBase;
            if (pi3 != null) { pi3.Enabled = true; pi3.Reverse(); msg = $"{label}: invertido"; return true; }
            var rRev = block as IMyMotorStator;
            if (rRev != null) { rRev.Enabled = true; rRev.TargetVelocityRPM = -rRev.TargetVelocityRPM; msg = $"{label}: sentido invertido"; return true; }
            break;
        case "Attach":
            var r1 = block as IMyMotorStator;
            if (r1 != null) { r1.Attach(); msg = $"{label}: acoplado"; return true; }
            break;
        case "Detach":
            var r2 = block as IMyMotorStator;
            if (r2 != null) { r2.Detach(); msg = $"{label}: desacoplado"; return true; }
            break;
        case "Lock":
            var lg1 = block as IMyLandingGear;
            if (lg1 != null)
            {
                lg1.Enabled = true;
                lg1.Lock();
                msg = lg1.IsLocked
                    ? $"{label}: bloqueado"
                    : $"{label}: sin contacto (bloqueo automático activado)";
                if (!lg1.IsLocked) lg1.AutoLock = true;
                return true;
            }
            break;
        case "Unlock":
            var lg2 = block as IMyLandingGear;
            if (lg2 != null)
            {
                lg2.AutoLock = false;
                lg2.Unlock();
                msg = $"{label}: desbloqueado";
                return true;
            }
            break;
        case "ShootOnce":
            var gun1 = block as IMyUserControllableGun;
            if (gun1 != null)
            {
                gun1.Enabled = true;
                gun1.ShootOnce();
                msg = $"{label}: disparo efectuado";
                return true;
            }
            break;
        case "Shoot":
            var gun2 = block as IMyUserControllableGun;
            if (gun2 != null)
            {
                gun2.Enabled = true;
                gun2.Shoot = true;
                msg = $"{label}: fuego continuo activado";
                return true;
            }
            break;
        case "StopShoot":
            var gun3 = block as IMyUserControllableGun;
            if (gun3 != null)
            {
                gun3.Shoot = false;
                msg = $"{label}: alto el fuego";
                return true;
            }
            break;
        case "Toggle":
            var dTog = block as IMyDoor;
            if (dTog != null)
            {
                dTog.Enabled = true;
                dTog.ToggleDoor();
                bool opening = dTog.Status == DoorStatus.Opening || dTog.Status == DoorStatus.Open;
                msg = $"{label}: {(opening ? "abriendo" : "cerrando")} puerta";
                return true;
            }
            var cTog = block as IMyShipConnector;
            if (cTog != null)
            {
                cTog.Enabled = true;
                cTog.ToggleConnect();
                msg = $"{label}: {(cTog.Status == MyShipConnectorStatus.Connected ? "conectado" : "desconectado")}";
                return true;
            }
            var lgTog = block as IMyLandingGear;
            if (lgTog != null)
            {
                lgTog.Enabled = true;
                lgTog.ToggleLock();
                msg = $"{label}: {(lgTog.IsLocked ? "bloqueado" : "desbloqueado")}";
                return true;
            }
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

private void HandleSetPropertyById(string[] p)
{
    if (p.Length < 5) { Reply("ERR", "SET_PROP_ID incompleto"); return; }
    long entityId;
    if (!long.TryParse(p[1], out entityId)) { Reply("ERR", $"EntityId inválido: '{p[1]}'"); return; }
    string propId = p[2];
    string value = p[4];

    var block = FindBlockById(entityId);
    if (block == null) { Reply("ERR", $"Bloque ID {entityId} no encontrado"); return; }

    string msg;
    if (SetPropertyOnSingleBlock(block, propId, value, out msg))
        Reply("OK", msg);
    else
        Reply("ERR", $"Propiedad '{propId}' no aplicable en ID {entityId}");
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
    else if (okCount == 1)
        Reply("OK", lastMsg);
    else
        Reply("OK", $"'{targetName}': {propId} = {value} ({okCount}/{targets.Count} bloques)");
}

private float ClampWithBlockLimit(IMyTerminalBlock block, string propId, float val)
{
    var prop = block.GetProperty(propId);
    if (prop != null && prop.TypeName == "Float")
    {
        var fp = prop.AsFloat();
        float min = fp.GetMinimum(block);
        float max = fp.GetMaximum(block);
        if (val < min) return min;
        if (val > max) return max;
    }
    return val;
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
                {
                    var fp = prop.AsFloat();
                    float val = ParseF(value);
                    float min = fp.GetMinimum(block);
                    float max = fp.GetMaximum(block);
                    if (val < min) val = min;
                    if (val > max) val = max;
                    fp.SetValue(block, val);
                    value = val.ToString("0.##", _inv);
                    break;
                }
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
        if (propId == "Intensity")            { light.Intensity = ParseWithBlockLimit(block, "Intensity", value); msg = $"{label}.Intensity = {light.Intensity:0.##}"; return true; }
        if (propId == "Falloff")              { light.Falloff = ParseWithBlockLimit(block, "Falloff", value); msg = $"{label}.Falloff = {light.Falloff:0.##}"; return true; }
        if (propId == "Radius")               { light.Radius = ParseWithBlockLimit(block, "Radius", value); msg = $"{label}.Radius = {light.Radius:0.##}"; return true; }
        if (propId == "BlinkIntervalSeconds") { light.BlinkIntervalSeconds = ParseWithBlockLimit(block, "BlinkIntervalSeconds", value); msg = $"{label}.BlinkInterval = {light.BlinkIntervalSeconds:0.##}s"; return true; }
        if (propId == "BlinkLength")          { light.BlinkLength = ParseWithBlockLimit(block, "BlinkLength", value); msg = $"{label}.BlinkLength = {light.BlinkLength:0.##}"; return true; }
        if (propId == "BlinkOffset")          { light.BlinkOffset = ParseWithBlockLimit(block, "BlinkOffset", value); msg = $"{label}.BlinkOffset = {light.BlinkOffset:0.##}"; return true; }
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
        thrust.ThrustOverridePercentage = ClampWithBlockLimit(block, "ThrustOverride", ParseF(value));
        msg = $"{label}.Thrust = {(thrust.ThrustOverridePercentage * 100f):0}%";
        return true;
    }

    var piston = block as IMyPistonBase;
    if (piston != null)
    {
        if (propId == "Velocity")
        {
            piston.Enabled = true;
            piston.Velocity = ClampWithBlockLimit(block, "Velocity", ParseF(value));
            msg = $"{label}.Velocity = {piston.Velocity:0.##} m/s";
            return true;
        }
        if (propId == "MinLimit" || propId == "LowerLimitDeg")
        {
            float v = ClampWithBlockLimit(block, "LowerLimit", ParseF(value));
            if (v > piston.MaxLimit) piston.MaxLimit = v;
            piston.MinLimit = v;
            if (piston.CurrentPosition < v && piston.Velocity <= 0f)
            {
                piston.Enabled = true;
                piston.Velocity = 2.0f;
            }
            msg = $"{label}.MinLimit = {piston.MinLimit:0.##} m";
            return true;
        }
        if (propId == "MaxLimit" || propId == "UpperLimitDeg")
        {
            float v = ClampWithBlockLimit(block, "UpperLimit", ParseF(value));
            if (v < piston.MinLimit) piston.MinLimit = v;
            piston.MaxLimit = v;
            if (piston.CurrentPosition > v && piston.Velocity >= 0f)
            {
                piston.Enabled = true;
                piston.Velocity = -2.0f;
            }
            msg = $"{label}.MaxLimit = {piston.MaxLimit:0.##} m";
            return true;
        }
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
        if (propId == "Torque")        { rotor.Torque = ClampWithBlockLimit(block, "Torque", ParseF(value)); msg = $"{label}.Torque = {rotor.Torque:0.##}"; return true; }
        if (propId == "BrakingTorque") { rotor.BrakingTorque = ClampWithBlockLimit(block, "BrakingTorque", ParseF(value)); msg = $"{label}.BrakingTorque = {rotor.BrakingTorque:0.##}"; return true; }
        if (propId == "LowerLimitDeg" || propId == "MinLimit")
        {
            bool unlim = value.Equals("unlimited", StringComparison.OrdinalIgnoreCase) || value.Equals("ilimitado", StringComparison.OrdinalIgnoreCase);
            float target = unlim ? float.MinValue : ParseF(value);
            rotor.LowerLimitDeg = ClampWithBlockLimit(block, "LowerLimit", target);
            bool isActuallyUnlim = rotor.LowerLimitDeg <= -360.5f;
            msg = isActuallyUnlim ? $"{label}.LowerLimit = ilimitado" : $"{label}.LowerLimitDeg = {rotor.LowerLimitDeg:0.##}°";
            return true;
        }
        if (propId == "UpperLimitDeg" || propId == "MaxLimit")
        {
            bool unlim = value.Equals("unlimited", StringComparison.OrdinalIgnoreCase) || value.Equals("ilimitado", StringComparison.OrdinalIgnoreCase);
            float target = unlim ? float.MaxValue : ParseF(value);
            rotor.UpperLimitDeg = ClampWithBlockLimit(block, "UpperLimit", target);
            bool isActuallyUnlim = rotor.UpperLimitDeg >= 360.5f;
            msg = isActuallyUnlim ? $"{label}.UpperLimit = ilimitado" : $"{label}.UpperLimitDeg = {rotor.UpperLimitDeg:0.##}°";
            return true;
        }
        if (propId == "Velocity")      { rotor.TargetVelocityRPM = ClampWithBlockLimit(block, "Velocity", ParseF(value)); msg = $"{label}.Velocity = {rotor.TargetVelocityRPM:0.##}"; return true; }
    }

    var asm = block as IMyAssembler;
    if (asm != null && (propId == "RepeatMode" || propId == "Repeating"))
    {
        asm.Repeating = value.Equals("true", StringComparison.OrdinalIgnoreCase);
        msg = $"{label}.Repeating = {asm.Repeating}";
        return true;
    }

    var door = block as IMyDoor;
    if (door != null && propId == "Open")
    {
        door.Enabled = true;
        if (value.Equals("true", StringComparison.OrdinalIgnoreCase)) door.OpenDoor(); else door.CloseDoor();
        msg = $"{label}.Open = {value}";
        return true;
    }

    var connector = block as IMyShipConnector;
    if (connector != null && propId == "IsConnected")
    {
        connector.Enabled = true;
        if (value.Equals("true", StringComparison.OrdinalIgnoreCase)) connector.Connect(); else connector.Disconnect();
        msg = $"{label}.Connect = {value}";
        return true;
    }

    var gear = block as IMyLandingGear;
    if (gear != null)
    {
        if (propId == "AutoLock") { gear.AutoLock = value.Equals("true", StringComparison.OrdinalIgnoreCase); msg = $"{label}.AutoLock = {gear.AutoLock}"; return true; }
        if (propId == "Lock")     { gear.Enabled = true; if (value.Equals("true", StringComparison.OrdinalIgnoreCase)) gear.Lock(); else gear.Unlock(); msg = $"{label}.Lock = {value}"; return true; }
    }

    var tank = block as IMyGasTank;
    if (tank != null && propId == "Stockpile")
    {
        tank.Stockpile = value.Equals("true", StringComparison.OrdinalIgnoreCase);
        msg = $"{label}.Stockpile = {tank.Stockpile}";
        return true;
    }

    var vent = block as IMyAirVent;
    if (vent != null && propId == "Depressurize")
    {
        vent.Enabled = true;
        vent.Depressurize = value.Equals("true", StringComparison.OrdinalIgnoreCase);
        if (!vent.Depressurize && !vent.CanPressurize)
            msg = $"{label}.Depressurize = false (ATENCIÓN: sala sin hermeticidad / fuga detectada)";
        else
            msg = $"{label}: {(vent.Depressurize ? "despresurizando" : "presurizando")}";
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

    var turret = block as IMyLargeTurretBase;
    if (turret != null)
    {
        if (propId == "Range" || propId == "Radius")
        {
            turret.Range = ParseWithBlockLimit(block, "Range", value);
            msg = $"{label}.Range = {turret.Range:0} m";
            return true;
        }
        if (propId == "EnableIdleMovement")
        {
            bool enable = value.Equals("true", StringComparison.OrdinalIgnoreCase);
            turret.SetValueBool("EnableIdleMovement", enable);
            msg = $"{label}.IdleMovement = {enable}";
            return true;
        }
    }

    return false;
}

private float ParseWithBlockLimit(IMyTerminalBlock block, string propId, string rawValue)
{
    string v = (rawValue ?? "").Trim();
    bool isMax = v.Equals("max", StringComparison.OrdinalIgnoreCase) ||
                 v.Equals("maximum", StringComparison.OrdinalIgnoreCase) ||
                 v.Equals("maximo", StringComparison.OrdinalIgnoreCase) ||
                 v.Equals("máximo", StringComparison.OrdinalIgnoreCase) ||
                 v.Equals("unlimited", StringComparison.OrdinalIgnoreCase) ||
                 v.Equals("ilimitado", StringComparison.OrdinalIgnoreCase);

    bool isMin = v.Equals("min", StringComparison.OrdinalIgnoreCase) ||
                 v.Equals("minimum", StringComparison.OrdinalIgnoreCase) ||
                 v.Equals("minimo", StringComparison.OrdinalIgnoreCase) ||
                 v.Equals("mínimo", StringComparison.OrdinalIgnoreCase);

    float val = isMax ? float.MaxValue : (isMin ? float.MinValue : ParseF(v));
    return ClampWithBlockLimit(block, propId, val);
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
        if (propId == "Velocity")        { result = $"{label}.Velocity = {piston.Velocity:0.##}"; return true; }
        if (propId == "MaxVelocity")     { result = $"{label}.MaxVelocity = {piston.MaxVelocity:0.##}"; return true; }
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

private void HandleProduce(string[] p, bool disassemble)
{
    if (p.Length < 4) { Reply("ERR", "PRODUCE incompleto"); return; }
    string blockName = p[1];
    string bpName = p[2];
    float amount = ParseF(p[3], 1f);
    if (amount <= 0f) amount = 1f;

    IMyAssembler assembler = null;
    if (!string.IsNullOrEmpty(blockName) && !blockName.Equals("auto", StringComparison.OrdinalIgnoreCase))
    {
        long id;
        if (long.TryParse(blockName, out id))
            assembler = FindBlockById(id) as IMyAssembler;
        if (assembler == null)
            assembler = FindBlock(blockName) as IMyAssembler;
    }
    if (assembler == null)
    {
        var list = new List<IMyAssembler>();
        GridTerminalSystem.GetBlocksOfType<IMyAssembler>(list, b => Me.IsSameConstructAs(b));
        foreach (var a in list)
        {
            string sub = a.BlockDefinition.SubtypeName;
            if (sub.IndexOf("SurvivalKit", StringComparison.OrdinalIgnoreCase) < 0 &&
                sub.IndexOf("Basic", StringComparison.OrdinalIgnoreCase) < 0)
            {
                assembler = a;
                break;
            }
        }
        if (assembler == null && list.Count > 0) assembler = list[0];
    }
    if (assembler == null)
    {
        Reply("ERR", "No se encontró ningún ensamblador operativo");
        return;
    }

    string fullBpId = bpName.StartsWith("MyObjectBuilder_", StringComparison.OrdinalIgnoreCase)
        ? bpName
        : "MyObjectBuilder_BlueprintDefinition/" + bpName;

    MyDefinitionId bpId;
    if (!MyDefinitionId.TryParse(fullBpId, out bpId))
    {
        Reply("ERR", $"Blueprint inválido: '{bpName}'");
        return;
    }
    if (!assembler.CanUseBlueprint(bpId))
    {
        var allAsm = new List<IMyAssembler>();
        GridTerminalSystem.GetBlocksOfType<IMyAssembler>(allAsm, b => Me.IsSameConstructAs(b) && b.CanUseBlueprint(bpId));
        if (allAsm.Count > 0)
        {
            assembler = allAsm[0];
        }
        else
        {
            Reply("ERR", $"Ningún ensamblador de la nave puede fabricar '{bpName}'");
            return;
        }
    }

    try
    {
        assembler.Enabled = true;
        assembler.Mode = disassemble ? MyAssemblerMode.Disassembly : MyAssemblerMode.Assembly;
        assembler.AddQueueItem(bpId, (MyFixedPoint)amount);
        string label = string.IsNullOrEmpty(assembler.CustomName) ? "Ensamblador" : assembler.CustomName;
        string modeWord = disassemble ? "desensamblar" : "fabricar";
        Reply("OK", $"{label}: encolados {amount:0}x {bpName} para {modeWord}");
    }
    catch (Exception ex)
    {
        Reply("ERR", $"No se pudo encolar '{bpName}': {ex.Message}");
    }
}

private void HandleClearQueue(string[] p)
{
    string blockName = p.Length >= 2 ? p[1] : "auto";
    string itemFilter = p.Length >= 3 ? p[2] : "ALL";

    var targets = new List<IMyAssembler>();
    if (!string.IsNullOrEmpty(blockName) && !blockName.Equals("auto", StringComparison.OrdinalIgnoreCase))
    {
        IMyAssembler single = null;
        long id;
        if (long.TryParse(blockName, out id))
            single = FindBlockById(id) as IMyAssembler;
        if (single == null)
            single = FindBlock(blockName) as IMyAssembler;
        if (single != null) targets.Add(single);
    }
    if (targets.Count == 0)
    {
        GridTerminalSystem.GetBlocksOfType<IMyAssembler>(targets, b => Me.IsSameConstructAs(b));
    }
    if (targets.Count == 0)
    {
        Reply("ERR", "No se encontró ningún ensamblador o kit de supervivencia");
        return;
    }

    int clearedTotal = 0;
    string lastLabel = "";
    foreach (var asm in targets)
    {
        string label = string.IsNullOrEmpty(asm.CustomName) ? "Ensamblador" : asm.CustomName;
        lastLabel = label;

        if (string.IsNullOrEmpty(itemFilter) || itemFilter.Equals("ALL", StringComparison.OrdinalIgnoreCase))
        {
            if (!asm.IsQueueEmpty)
            {
                asm.ClearQueue();
                clearedTotal++;
            }
        }
        else
        {
            var queue = new List<MyProductionItem>();
            asm.GetQueue(queue);
            for (int i = queue.Count - 1; i >= 0; i--)
            {
                string bpSub = queue[i].BlueprintId.SubtypeName;
                if (bpSub.IndexOf(itemFilter, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    asm.RemoveQueueItem(i, queue[i].Amount);
                    clearedTotal++;
                }
            }
        }
    }

    if (clearedTotal > 0)
        Reply("OK", itemFilter.Equals("ALL", StringComparison.OrdinalIgnoreCase)
            ? $"{lastLabel}: cola de producción vaciada"
            : $"{lastLabel}: eliminado '{itemFilter}' de la cola");
    else
        Reply("OK", $"{lastLabel}: la cola de producción ya estaba vacía");
}

private void HandleMoveItems(string[] p)
{
    if (p.Length < 5) { Reply("ERR", "MOVE incompleto"); return; }
    string srcName = p[1];
    string dstName = p[2];
    string itemSub = p[3];
    float requested = ParseF(p[4], 0f);

    if (string.IsNullOrEmpty(dstName) || dstName.Equals("NONE", StringComparison.OrdinalIgnoreCase))
    {
        Reply("ERR", "No se especificó un contenedor de destino válido");
        return;
    }

    var dstBlocks = FindBlocksOrGroup(dstName);
    IMyTerminalBlock dstBlock = null;
    foreach (var b in dstBlocks)
        if (b.HasInventory) { dstBlock = b; break; }

    if (dstBlock == null)
    {
        Reply("ERR", $"Destino '{dstName}' no encontrado o sin inventario");
        return;
    }

    var srcBlocks = new List<IMyTerminalBlock>();
    var seenIds = new HashSet<long>();
    bool explicitSource = !string.IsNullOrEmpty(srcName) && !srcName.Equals("auto", StringComparison.OrdinalIgnoreCase);

    if (explicitSource)
    {
        if (srcName.Equals(dstName, StringComparison.OrdinalIgnoreCase))
        {
            Reply("ERR", "El contenedor de origen y destino son el mismo");
            return;
        }
        foreach (var b in FindBlocksOrGroup(srcName))
        {
            if (b.HasInventory && b.EntityId != dstBlock.EntityId && seenIds.Add(b.EntityId))
                srcBlocks.Add(b);
        }
        if (srcBlocks.Count == 0)
        {
            Reply("ERR", $"Origen '{srcName}' no encontrado o sin inventario");
            return;
        }
    }
    else
    {
        var allInvBlocks = new List<IMyTerminalBlock>();
        GridTerminalSystem.GetBlocksOfType<IMyTerminalBlock>(allInvBlocks,
            b => Me.IsSameConstructAs(b) && b.HasInventory && b.EntityId != dstBlock.EntityId);
        foreach (var b in allInvBlocks)
        {
            if (seenIds.Add(b.EntityId))
                srcBlocks.Add(b);
        }
    }

    if (srcBlocks.Count == 0)
    {
        Reply("ERR", $"No hay bloques con inventario disponibles para mover hacia '{dstName}'");
        return;
    }

    bool wantIngot = itemSub.EndsWith("Ingot", StringComparison.OrdinalIgnoreCase) || itemSub.EndsWith("Nugget", StringComparison.OrdinalIgnoreCase);
    bool wantOre   = itemSub.EndsWith("Ore", StringComparison.OrdinalIgnoreCase);
    string cleanSub = itemSub;
    if (itemSub.EndsWith("Nugget", StringComparison.OrdinalIgnoreCase)) cleanSub = itemSub.Substring(0, itemSub.Length - 6);
    else if (wantIngot) cleanSub = itemSub.Substring(0, itemSub.Length - 5);
    else if (wantOre)   cleanSub = itemSub.Substring(0, itemSub.Length - 3);

    var dstInv = dstBlock.GetInventory(0);
    MyFixedPoint movedTotal = 0;
    MyFixedPoint remaining = requested > 0f ? (MyFixedPoint)requested : MyFixedPoint.MaxValue;

    foreach (var srcBlock in srcBlocks)
    {
        if (remaining <= 0 || dstInv.IsFull) break;
        if (!srcBlock.HasInventory || srcBlock.EntityId == dstBlock.EntityId) continue;

        for (int invIdx = 0; invIdx < srcBlock.InventoryCount && remaining > 0 && !dstInv.IsFull; invIdx++)
        {
            var srcInv = srcBlock.GetInventory(invIdx);
            var items = new List<MyInventoryItem>();
            srcInv.GetItems(items);

            for (int i = items.Count - 1; i >= 0 && remaining > 0 && !dstInv.IsFull; i--)
            {
                var it = items[i];
                string sub = it.Type.SubtypeId;
                string typeId = it.Type.TypeId;

                if (wantIngot && typeId.IndexOf("Ingot", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (wantOre   && typeId.IndexOf("Ore", StringComparison.OrdinalIgnoreCase) < 0) continue;

                bool match = string.IsNullOrEmpty(cleanSub) || cleanSub.Equals("ALL", StringComparison.OrdinalIgnoreCase)
                          || sub.Equals(cleanSub, StringComparison.OrdinalIgnoreCase)
                          || sub.IndexOf(cleanSub, StringComparison.OrdinalIgnoreCase) >= 0;
                if (!match) continue;

                MyFixedPoint toMove = it.Amount < remaining ? it.Amount : remaining;
                if (srcInv.TransferItemTo(dstInv, i, null, true, toMove))
                {
                    movedTotal += toMove;
                    remaining -= toMove;
                }
            }
        }
    }

    string dstLabel = string.IsNullOrEmpty(dstBlock.CustomName) ? dstName : dstBlock.CustomName;
    if (movedTotal > 0)
        Reply("OK", $"Transferidos {(double)movedTotal:0.##}x {itemSub} hacia '{dstLabel}'");
    else
        Reply("ERR", dstInv.IsFull
            ? $"El destino '{dstLabel}' está lleno"
            : $"No encontré '{itemSub}' disponible{(explicitSource ? $" en '{srcName}'" : "")} o no hay conexión de cintas hacia '{dstLabel}'");
}

private void HandleActivateById(string[] p)
{
    if (p.Length < 2) { Reply("ERR", "ACTIVATE_ID sin ID"); return; }
    long entityId;
    if (!long.TryParse(p[1], out entityId)) { Reply("ERR", $"EntityId inválido: '{p[1]}'"); return; }
    var block = FindBlockById(entityId);
    if (block == null) { Reply("ERR", $"Bloque ID {entityId} no encontrado"); return; }

    var timer = block as IMyTimerBlock;
    if (timer != null) { timer.Enabled = true; timer.StartCountdown(); Reply("OK", $"Temporizador '{block.CustomName}' iniciado"); return; }

    var functional = block as IMyFunctionalBlock;
    if (functional != null) { functional.Enabled = true; Reply("OK", $"'{block.CustomName}' activado"); return; }

    Reply("ERR", $"'{block.CustomName}' no soporta activación");
}

private void HandleGetPropertyById(string[] p)
{
    if (p.Length < 3) { Reply("ERR", "GET_PROP_ID incompleto"); return; }
    long entityId;
    if (!long.TryParse(p[1], out entityId)) { Reply("ERR", $"EntityId inválido: '{p[1]}'"); return; }
    string propId = p[2];

    var block = FindBlockById(entityId);
    if (block == null) { Reply("ERR", $"Bloque ID {entityId} no encontrado"); return; }

    string label = string.IsNullOrEmpty(block.CustomName) ? entityId.ToString() : block.CustomName;
    string ifaceResult;
    if (TryGetInterfaceProperty(block, propId, label, out ifaceResult)) { Reply("OK", ifaceResult); return; }

    var prop = block.GetProperty(propId);
    if (prop == null) { Reply("ERR", $"Propiedad '{propId}' no existe en '{label}'"); return; }
    Reply("OK", $"{label}.{prop.Id} = {ReadTerminalPropertyValue(block, prop)}");
}

private string ReadTerminalPropertyValue(IMyTerminalBlock block, ITerminalProperty prop)
{
    try
    {
        switch (prop.TypeName)
        {
            case "Boolean": return prop.AsBool().GetValue(block) ? "true" : "false";
            case "Float":   return prop.AsFloat().GetValue(block).ToString("0.##", _inv);
            case "Color":
                var c = prop.AsColor().GetValue(block);
                return $"{c.R},{c.G},{c.B}";
            case "Int64":
            case "Enum":
                var ip = prop as ITerminalProperty<long>;
                return ip != null ? ip.GetValue(block).ToString() : "(no legible)";
            case "String":
                var sp = prop as ITerminalProperty<string>;
                return sp != null ? sp.GetValue(block) : "(no legible)";
            default:
                return $"(tipo '{prop.TypeName}' no soportado)";
        }
    }
    catch (Exception ex)
    {
        return $"(error: {ex.Message})";
    }
}

private void HandleListPropsById(string[] p)
{
    if (p.Length < 2) { Reply("ERR", "LIST_PROPS_ID sin ID"); return; }
    long entityId;
    if (!long.TryParse(p[1], out entityId)) { Reply("ERR", $"EntityId inválido: '{p[1]}'"); return; }

    var block = FindBlockById(entityId);
    if (block == null) { Reply("ERR", $"Bloque ID {entityId} no encontrado"); return; }

    var props = new List<ITerminalProperty>();
    block.GetProperties(props, null);
    var names = new List<string>();
    foreach (var pr in props) names.Add($"{pr.Id}({pr.TypeName})");

    string label = string.IsNullOrEmpty(block.CustomName) ? entityId.ToString() : block.CustomName;
    Reply("OK", $"Props de {label}: {string.Join(", ", names)}");
}
