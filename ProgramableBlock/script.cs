private string _last = "";
private readonly List<string> _results = new List<string>();
private readonly System.Globalization.CultureInfo _inv = System.Globalization.CultureInfo.InvariantCulture;

private string _autoMode = "NONE";
private string _pendingDoneMsg = "";
private Vector3D _moveTargetPos;
private Vector3D _navTargetPos;
private double _navStopRadius = 40.0;
private string _dockTargetName = "";
private Vector3D _dockTargetPos;
private Vector3D _dockTargetForward;
private long _dockTargetGridId = 0;
private int _dockPhase = 0;
private Vector3D _weldTargetPos;
private Vector3D _grindTargetPos;
private int _autoTicks = 0;

public Program()
{
    Runtime.UpdateFrequency = UpdateFrequency.Update10;
}

public void Main(string argument, UpdateType updateSource)
{
    if (_autoMode != "NONE" && (updateSource & (UpdateType.Update1 | UpdateType.Update10)) != 0)
    {
        UpdateAiMonitor();
        FlushReplies();
    }

    string data = Me.CustomData;
    if (string.IsNullOrWhiteSpace(data) || data == _last) return;
    if (data.StartsWith("RES|")) return;

    _last = data;
    _results.Clear();

    var cmds = data.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
    foreach (var raw in cmds)
    {
        var cmd = raw.Trim();
        if (string.IsNullOrEmpty(cmd)) continue;
        ProcessCommand(cmd);
    }

    FlushReplies();
}

private void FlushReplies()
{
    if (_results.Count == 0) return;
    string outStr = "RES|" + string.Join(";", _results) + ";";
    Me.CustomData = outStr;
    _last = outStr;
    Echo(outStr);
    _results.Clear();
}

private void ReplyDone(string msg) { _results.Add($"DONE|{msg}"); }
private void ReplyBusy(string msg) { _results.Add($"BUSY|{msg}"); }
private void ReplyFail(string msg) { _results.Add($"FAIL|{msg}"); }

private void Reply(string status, string msg)
{
    if (status == "OK") ReplyDone(msg);
    else if (status == "ERR") ReplyFail(msg);
    else _results.Add($"{status}|{msg}");
}

private void ProcessCommand(string data)
{
    var p = data.Split('|');
    var cmd = p[0].Trim().ToUpperInvariant();

    switch (cmd)
    {
        case "STOP":           HandleStop(); break;
        case "LIGHTS":         HandleLights(p); break;
        case "THRUST":         HandleThrust(p); break;
        case "GYRO":           HandleGyro(p); break;
        case "MOVE_REL":       HandleMoveRel(p); break;
        case "NAVIGATE":       HandleNavigate(p); break;
        case "SET_NAV":        HandleSetNav(p); break;
        case "LEVEL":          HandleLevel(); break;
        case "LAND":           HandleLand(); break;
        case "DOCK":           HandleDock(p); break;
        case "WELD_POS":       HandleWeldPos(p); break;
        case "GRIND_POS":      HandleGrindPos(p); break;
        case "ACTIVATE":       HandleActivate(p); break;
        case "ACTIVATE_ID":    HandleActivateById(p); break;
        case "INVOKE":         HandleInvoke(p); break;
        case "INVOKE_ID":      HandleInvokeById(p); break;
        case "SET_PROP":       HandleSetProperty(p); break;
        case "SET_PROP_ID":    HandleSetPropertyById(p); break;
        case "GET_PROP":       HandleGetProperty(p); break;
        case "GET_PROP_ID":    HandleGetPropertyById(p); break;
        case "LIST_PROPS":     HandleListProps(p); break;
        case "LIST_PROPS_ID":  HandleListPropsById(p); break;
        case "PRODUCE":        HandleProduce(p, false); break;
        case "DISASSEMBLE":    HandleProduce(p, true); break;
        case "CLEAR_QUEUE":    HandleClearQueue(p); break;
        case "MOVE":           HandleMoveItems(p); break;
        default:               ReplyFail($"Comando desconocido '{cmd}'"); break;
    }
}

private float ParseF(string s, float def = 0f)
{
    float v;
    return float.TryParse(s, System.Globalization.NumberStyles.Float, _inv, out v) ? v : def;
}

private double ParseD(string s, double def = 0.0)
{
    double v;
    return double.TryParse(s, System.Globalization.NumberStyles.Float, _inv, out v) ? v : def;
}

private IMyFlightMovementBlock GetAiFlight()
{
    var list = new List<IMyFlightMovementBlock>();
    GridTerminalSystem.GetBlocksOfType<IMyFlightMovementBlock>(list, b => Me.IsSameConstructAs(b) && b.IsFunctional);
    return list.Count > 0 ? list[0] : null;
}

private IMyShipController GetPrimaryController()
{
    var list = new List<IMyShipController>();
    GridTerminalSystem.GetBlocksOfType<IMyShipController>(list, b => Me.IsSameConstructAs(b) && b.IsFunctional);
    foreach (var c in list) if (c.IsUnderControl && c.CanControlShip) return c;
    foreach (var c in list) if (c.IsMainCockpit && c.CanControlShip) return c;
    foreach (var c in list) if (c is IMyCockpit && c.CanControlShip) return c;
    foreach (var c in list) if (c.CanControlShip) return c;
    return list.Count > 0 ? list[0] : null;
}

private IMyShipConnector GetPrimaryConnector()
{
    var list = new List<IMyShipConnector>();
    GridTerminalSystem.GetBlocksOfType<IMyShipConnector>(list, b => Me.IsSameConstructAs(b) && b.IsFunctional);
    foreach (var c in list) if (c.Status == MyShipConnectorStatus.Connectable || c.Status == MyShipConnectorStatus.Connected) return c;
    return list.Count > 0 ? list[0] : null;
}

private void KeepLandingGearsUnlocked()
{
    var gears = new List<IMyLandingGear>();
    GridTerminalSystem.GetBlocksOfType<IMyLandingGear>(gears, b => Me.IsSameConstructAs(b));
    foreach (var g in gears)
    {
        if (g.AutoLock) g.AutoLock = false;
        if (g.IsLocked) g.Unlock();
    }
}

private void UndockAndUnlockAll(long exceptGridId = 0)
{
    KeepLandingGearsUnlocked();
    var conns = new List<IMyShipConnector>();
    GridTerminalSystem.GetBlocksOfType<IMyShipConnector>(conns, b => Me.IsSameConstructAs(b));
    foreach (var c in conns)
    {
        if (c.Status == MyShipConnectorStatus.Connected)
        {
            long otherGridId = c.OtherConnector != null ? c.OtherConnector.CubeGrid.EntityId : 0;
            if (exceptGridId == 0 || otherGridId != exceptGridId)
                c.Disconnect();
        }
    }
}

private void ReleaseManualOverridesAndTools()
{
    var thrusters = new List<IMyThrust>();
    GridTerminalSystem.GetBlocksOfType<IMyThrust>(thrusters, b => Me.IsSameConstructAs(b));
    foreach (var t in thrusters) t.ThrustOverride = 0f;

    var gyros = new List<IMyGyro>();
    GridTerminalSystem.GetBlocksOfType<IMyGyro>(gyros, b => Me.IsSameConstructAs(b));
    foreach (var g in gyros)
    {
        g.GyroOverride = false;
        g.Pitch = 0f; g.Yaw = 0f; g.Roll = 0f;
    }

    var welders = new List<IMyShipWelder>();
    GridTerminalSystem.GetBlocksOfType<IMyShipWelder>(welders, b => Me.IsSameConstructAs(b));
    foreach (var w in welders) w.Enabled = false;

    var grinders = new List<IMyShipGrinder>();
    GridTerminalSystem.GetBlocksOfType<IMyShipGrinder>(grinders, b => Me.IsSameConstructAs(b));
    foreach (var g in grinders) g.Enabled = false;
}

private bool LevelShipToHorizon(IMyShipController rc)
{
    Vector3D grav = rc.GetNaturalGravity();
    if (grav.LengthSquared() < 0.01) return true;

    Vector3D planetUp = -Vector3D.Normalize(grav);
    Vector3D curUp = rc.WorldMatrix.Up;
    Vector3D rotError = Vector3D.Cross(curUp, planetUp);
    Vector3D angVel = rc.GetShipVelocities().AngularVelocity;
    Vector3D targetRot = (rotError * 2.5) - (angVel * 1.2);

    var gyros = new List<IMyGyro>();
    GridTerminalSystem.GetBlocksOfType<IMyGyro>(gyros, b => Me.IsSameConstructAs(b) && b.IsWorking);
    foreach (var g in gyros)
    {
        g.GyroOverride = true;
        g.Pitch = (float)MathHelper.Clamp(Vector3D.Dot(targetRot, g.WorldMatrix.Left),    -1.2, 1.2);
        g.Yaw   = (float)MathHelper.Clamp(Vector3D.Dot(targetRot, g.WorldMatrix.Down),    -1.2, 1.2);
        g.Roll  = (float)MathHelper.Clamp(Vector3D.Dot(targetRot, g.WorldMatrix.Forward), -1.2, 1.2);
    }

    return Vector3D.Distance(curUp, planetUp) < 0.03 && angVel.Length() < 0.05;
}

private void HandleMoveRel(string[] p)
{
    if (p.Length < 3) { ReplyFail("MOVE_REL incompleto"); return; }
    var rc = GetPrimaryController();
    if (rc == null) { ReplyFail("No hay cabina o control remoto operativo"); return; }

    string axis = p[1].Trim().ToLowerInvariant();
    double meters = ParseD(p[2], 20.0);
    if (meters <= 0) meters = 20.0;

    Vector3D dir;
    switch (axis)
    {
        case "forward":  dir = rc.WorldMatrix.Forward; break;
        case "backward": dir = rc.WorldMatrix.Backward; break;
        case "left":     dir = rc.WorldMatrix.Left; break;
        case "right":    dir = rc.WorldMatrix.Right; break;
        case "up":       dir = rc.WorldMatrix.Up; break;
        case "down":     dir = rc.WorldMatrix.Down; break;
        default: ReplyFail($"Eje inválido: '{axis}'"); return;
    }

    UndockAndUnlockAll();
    _moveTargetPos = rc.GetPosition() + (dir * meters);
    _autoMode = "MOVE_REL";
    _autoTicks = 0;
    Runtime.UpdateFrequency = UpdateFrequency.Update10;
    ReplyBusy($"Desplazando {meters:0.#} m ({axis})");
}

private void HandleNavigate(string[] p)
{
    if (p.Length < 5) { ReplyFail("NAVIGATE incompleto"); return; }
    var rc = GetPrimaryController();
    if (rc == null) { ReplyFail("No hay cabina o control remoto operativo"); return; }

    string name = p[1].Trim();
    _navTargetPos = new Vector3D(ParseD(p[2]), ParseD(p[3]), ParseD(p[4]));
    double standoff = p.Length >= 7 ? ParseD(p[6], 0.0) : 0.0;
    _navStopRadius = standoff > 0 ? 45.0 : 40.0;

    UndockAndUnlockAll();
    _autoMode = "NAVIGATE";
    _autoTicks = 0;
    Runtime.UpdateFrequency = UpdateFrequency.Update10;
    double dist = Vector3D.Distance(rc.GetPosition(), _navTargetPos);
    ReplyBusy($"Navegando hacia '{name}' ({dist:0} m)");
}

private void HandleSetNav(string[] p)
{
    var flight = GetAiFlight();
    if (flight == null) { ReplyFail("No hay bloque AI Flight operativo"); return; }
    double newSpeed = p.Length >= 2 ? ParseD(p[1], -1.0) : -1.0;
    double newAlt   = p.Length >= 3 ? ParseD(p[2], -1.0) : -1.0;

    if (newSpeed > 0) flight.SpeedLimit = (float)MathHelper.Clamp(newSpeed, 2.0, 100.0);
    if (newAlt > 0 && flight.GetProperty("MinimalMinAltitude") != null)
        flight.SetValueFloat("MinimalMinAltitude", (float)Math.Max(15.0, newAlt));

    ReplyDone("Parámetros de vuelo actualizados");
}

private void HandleLevel()
{
    var rc = GetPrimaryController();
    if (rc == null) { ReplyFail("No hay cabina o control remoto operativo"); return; }
    _pendingDoneMsg = "Nave nivelada con el horizonte.";
    _autoMode = "POST_LEVEL";
    _autoTicks = 0;
    Runtime.UpdateFrequency = UpdateFrequency.Update10;
    ReplyBusy("Nivelando nave con el horizonte");
}

private void HandleLand()
{
    var rc = GetPrimaryController();
    if (rc == null) { ReplyFail("No hay cabina o control remoto operativo"); return; }

    var gears = new List<IMyLandingGear>();
    GridTerminalSystem.GetBlocksOfType<IMyLandingGear>(gears, b => Me.IsSameConstructAs(b) && b.IsFunctional);
    foreach (var g in gears) g.AutoLock = true;

    _autoMode = "LAND";
    _autoTicks = 0;
    Runtime.UpdateFrequency = UpdateFrequency.Update10;
    ReplyBusy("Iniciando descenso de aterrizaje");
}

private void HandleDock(string[] p)
{
    if (p.Length < 11) { ReplyFail("DOCK incompleto"); return; }
    var rc = GetPrimaryController();
    var conn = GetPrimaryConnector();
    if (rc == null || conn == null) { ReplyFail("Se requiere cabina y conector operativo"); return; }

    _dockTargetName = p[1].Trim();
    _dockTargetPos = new Vector3D(ParseD(p[2]), ParseD(p[3]), ParseD(p[4]));
    var fwdRaw = new Vector3D(ParseD(p[5]), ParseD(p[6]), ParseD(p[7]));
    _dockTargetForward = fwdRaw.LengthSquared() > 0.001 ? Vector3D.Normalize(fwdRaw) : Vector3D.Forward;
    _dockTargetGridId = p.Length >= 12 ? long.Parse(p[11]) : 0;

    if (conn.Status == MyShipConnectorStatus.Connected &&
        _dockTargetGridId != 0 &&
        conn.OtherConnector != null &&
        conn.OtherConnector.CubeGrid.EntityId == _dockTargetGridId)
    {
        StopInternal();
        ReplyDone($"Ya estabas acoplado con '{_dockTargetName}'.");
        return;
    }

    UndockAndUnlockAll(_dockTargetGridId);
    conn.Enabled = true;
    _dockPhase = 0;
    _autoMode = "DOCK";
    _autoTicks = 0;
    Runtime.UpdateFrequency = UpdateFrequency.Update10;
    ReplyBusy($"Aproximando para acoplar con '{_dockTargetName}'");
}

private void HandleWeldPos(string[] p)
{
    if (p.Length < 4) { ReplyFail("WELD_POS incompleto"); return; }
    _weldTargetPos = new Vector3D(ParseD(p[1]), ParseD(p[2]), ParseD(p[3]));
    UndockAndUnlockAll();
    _autoMode = "WELD";
    _autoTicks = 0;
    Runtime.UpdateFrequency = UpdateFrequency.Update10;
    ReplyBusy("Soldando objetivo");
}

private void HandleGrindPos(string[] p)
{
    if (p.Length < 4) { ReplyFail("GRIND_POS incompleto"); return; }
    _grindTargetPos = new Vector3D(ParseD(p[1]), ParseD(p[2]), ParseD(p[3]));
    UndockAndUnlockAll();
    _autoMode = "GRIND";
    _autoTicks = 0;
    Runtime.UpdateFrequency = UpdateFrequency.Update10;
    ReplyBusy("Moliendo objetivo");
}

private void UpdateAiMonitor()
{
    var rc = GetPrimaryController();
    var flight = GetAiFlight();
    if (rc == null) { StopInternal(); return; }
    _autoTicks++;

    if (_autoMode != "LAND" && _autoMode != "NONE")
        KeepLandingGearsUnlocked();

    if (_autoMode == "MOVE_REL")
    {
        if (Vector3D.Distance(rc.GetPosition(), _moveTargetPos) <= 2.0)
        {
            rc.DampenersOverride = true;
            _pendingDoneMsg = "Desplazamiento completado. Nave nivelada y estabilizada.";
            _autoMode = "POST_LEVEL";
            _autoTicks = 0;
        }
    }
    else if (_autoMode == "NAVIGATE")
    {
        Vector3D grav = rc.GetNaturalGravity();
        Vector3D planetUp = grav.LengthSquared() > 0.01 ? -Vector3D.Normalize(grav) : rc.WorldMatrix.Up;
        Vector3D toTarget = _navTargetPos - rc.GetPosition();
        Vector3D horizToTarget = toTarget - Vector3D.Dot(toTarget, planetUp) * planetUp;
        double dist = grav.LengthSquared() > 0.01 ? horizToTarget.Length() : toTarget.Length();

        if (dist <= _navStopRadius)
        {
            rc.DampenersOverride = true;
            _pendingDoneMsg = "Destino alcanzado. Nave nivelada y estabilizada.";
            _autoMode = "POST_LEVEL";
            _autoTicks = 0;
        }
    }
    else if (_autoMode == "POST_LEVEL")
    {
        if (LevelShipToHorizon(rc) || _autoTicks > 15)
        {
            string msg = string.IsNullOrEmpty(_pendingDoneMsg) ? "Nave estabilizada." : _pendingDoneMsg;
            _pendingDoneMsg = "";
            StopInternal();
            ReplyDone(msg);
        }
    }
    else if (_autoMode == "LAND")
    {
        LevelShipToHorizon(rc);

        var gears = new List<IMyLandingGear>();
        GridTerminalSystem.GetBlocksOfType<IMyLandingGear>(gears, b => Me.IsSameConstructAs(b) && b.IsFunctional);
        foreach (var g in gears)
        {
            if (g.IsLocked || g.LockMode == LandingGearMode.ReadyToLock)
            {
                g.Lock();
                if (g.IsLocked)
                {
                    StopInternal();
                    ReplyDone("Aterrizaje completado. Trenes de aterrizaje anclados.");
                    return;
                }
            }
        }

        Vector3D grav = rc.GetNaturalGravity();
        double gravMag = grav.Length();
        bool hasGrav = gravMag > 0.01;
        Vector3D downDir = hasGrav ? (grav / gravMag) : rc.WorldMatrix.Down;

        double surfAlt = 99.0;
        if (hasGrav)
            rc.TryGetPlanetElevation(MyPlanetElevation.Surface, out surfAlt);

        Vector3D linVel = rc.GetShipVelocities().LinearVelocity;
        double vertSpeed = Vector3D.Dot(linVel, downDir);
        double horizSpeed = (linVel - downDir * vertSpeed).Length();

        if (_autoTicks > 8 && (!hasGrav || (surfAlt <= 3.5 && Math.Abs(vertSpeed) < 0.45)))
        {
            StopInternal();
            ReplyDone(horizSpeed > 0.6
                ? "Aterrizaje detenido sobre ladera inclinada; amortiguadores activados."
                : "Aterrizaje completado. Nave posada y estabilizada en superficie.");
            return;
        }

        double mass = rc.CalculateShipMass().PhysicalMass;
        if (mass <= 1.0) mass = 1000.0;

        double upThrustN = 0.0;
        var thrusters = new List<IMyThrust>();
        GridTerminalSystem.GetBlocksOfType<IMyThrust>(thrusters, b => Me.IsSameConstructAs(b) && b.IsWorking);
        Vector3D upDir = -downDir;
        foreach (var t in thrusters)
        {
            double align = Vector3D.Dot(t.WorldMatrix.Backward, upDir);
            if (align > 0.3)
                upThrustN += t.MaxEffectiveThrust * align;
        }

        double maxBrakeAccel = Math.Max(1.0, ((upThrustN / mass) - gravMag) * 0.65);
        double safeHeight = Math.Max(0.0, surfAlt - 4.0);
        double targetDescSpeed = MathHelper.Clamp(Math.Sqrt(2.0 * maxBrakeAccel * safeHeight), 1.8, 95.0);

        if (vertSpeed > targetDescSpeed)
            rc.DampenersOverride = true;
        else if (surfAlt > 12.0)
            rc.DampenersOverride = false;
        else
            rc.DampenersOverride = (_autoTicks % 3 == 0);
    }
    else if (_autoMode == "DOCK")
    {
        var myConn = GetPrimaryConnector();
        if (myConn == null) { StopInternal(); ReplyFail("Conector no disponible"); return; }

        if (myConn.Status == MyShipConnectorStatus.Connected)
        {
            StopInternal();
            ReplyDone($"Acoplamiento completado con '{_dockTargetName}'.");
            return;
        }
        if (myConn.Status == MyShipConnectorStatus.Connectable)
        {
            myConn.Connect();
            if (myConn.Status == MyShipConnectorStatus.Connected)
            {
                StopInternal();
                ReplyDone($"Acoplamiento completado con '{_dockTargetName}'.");
                return;
            }
        }

        if (_dockPhase == 0 && flight != null && Vector3D.Distance(myConn.GetPosition(), _dockTargetPos) < 14.0)
        {
            _dockPhase = 1;
            flight.CollisionAvoidance = false;
            flight.PrecisionMode = true;
            flight.SpeedLimit = 2.5f;
        }
    }
    else if (_autoMode == "WELD")
    {
        if (_autoTicks > 30) { StopInternal(); ReplyFail("Soldadura detenida por timeout"); return; }
        var welders = new List<IMyShipWelder>();
        GridTerminalSystem.GetBlocksOfType<IMyShipWelder>(welders, b => Me.IsSameConstructAs(b) && b.IsFunctional);
        if (welders.Count == 0) { StopInternal(); ReplyFail("Sin soldadores operativos"); return; }

        Vector3D center = Vector3D.Zero;
        foreach (var w in welders) center += w.GetPosition();
        center /= welders.Count;

        double d = Vector3D.Distance(center, _weldTargetPos);
        if (d <= 18.0 && flight != null && flight.CollisionAvoidance)
        {
            flight.CollisionAvoidance = false;
            flight.PrecisionMode = true;
            flight.SpeedLimit = 3.5f;
        }
        foreach (var w in welders) w.Enabled = (d <= 4.2);
    }
    else if (_autoMode == "GRIND")
    {
        if (_autoTicks > 30) { StopInternal(); ReplyFail("Molienda detenida por timeout"); return; }
        var grinders = new List<IMyShipGrinder>();
        GridTerminalSystem.GetBlocksOfType<IMyShipGrinder>(grinders, b => Me.IsSameConstructAs(b) && b.IsFunctional);
        if (grinders.Count == 0) { StopInternal(); ReplyFail("Sin amoladoras operativas"); return; }

        Vector3D center = Vector3D.Zero;
        foreach (var g in grinders) center += g.GetPosition();
        center /= grinders.Count;

        double d = Vector3D.Distance(center, _grindTargetPos);
        if (d <= 18.0 && flight != null && flight.CollisionAvoidance)
        {
            flight.CollisionAvoidance = false;
            flight.PrecisionMode = true;
            flight.SpeedLimit = 3.5f;
        }
        foreach (var g in grinders) g.Enabled = (d <= 3.8);
    }
}

private void StopInternal()
{
    _autoMode = "NONE";
    Runtime.UpdateFrequency = UpdateFrequency.Update10;
    ReleaseManualOverridesAndTools();
    KeepLandingGearsUnlocked();
    var rc = GetPrimaryController();
    if (rc != null) rc.DampenersOverride = true;
}

private void HandleStop()
{
    StopInternal();
    ReplyDone("Nave detenida e inercia activada");
}

private void HandleLights(string[] p)
{
    if (p.Length < 2) { Reply("ERR", "LIGHTS sin parámetro"); return; }
    bool on = p[1].Equals("true", StringComparison.OrdinalIgnoreCase);
    var lights = new List<IMyLightingBlock>();
    GridTerminalSystem.GetBlocksOfType<IMyLightingBlock>(lights, b => Me.IsSameConstructAs(b));
    foreach (var l in lights) l.Enabled = on;
    Reply("OK", $"Luces {(on ? "encendidas" : "apagadas")} ({lights.Count})");
}

private void HandleThrust(string[] p)
{
    if (p.Length < 3) { Reply("ERR", "THRUST incompleto"); return; }
    string axis = p[1].ToLowerInvariant();
    float pct = MathHelper.Clamp(ParseF(p[2]), 0f, 1f);
    var rc = GetPrimaryController();
    if (rc == null) { Reply("ERR", "No hay cabina o control remoto"); return; }

    Vector3D targetDir;
    switch (axis)
    {
        case "forward":  targetDir = rc.WorldMatrix.Forward; break;
        case "backward": targetDir = rc.WorldMatrix.Backward; break;
        case "left":     targetDir = rc.WorldMatrix.Left; break;
        case "right":    targetDir = rc.WorldMatrix.Right; break;
        case "up":       targetDir = rc.WorldMatrix.Up; break;
        case "down":     targetDir = rc.WorldMatrix.Down; break;
        default: Reply("ERR", $"Eje inválido: '{axis}'"); return;
    }

    var thrusters = new List<IMyThrust>();
    GridTerminalSystem.GetBlocksOfType<IMyThrust>(thrusters, b => Me.IsSameConstructAs(b) && b.IsFunctional);
    int count = 0;
    foreach (var t in thrusters)
    {
        if (Vector3D.Dot(t.WorldMatrix.Backward, targetDir) > 0.7)
        {
            t.Enabled = true;
            t.ThrustOverridePercentage = pct;
            count++;
        }
    }
    Reply("OK", $"Propulsores {axis} al {pct * 100f:0}% ({count})");
}

private void HandleGyro(string[] p)
{
    if (p.Length < 4) { Reply("ERR", "GYRO incompleto"); return; }
    float pitch = ParseF(p[1]), yaw = ParseF(p[2]), roll = ParseF(p[3]);
    var gyros = new List<IMyGyro>();
    GridTerminalSystem.GetBlocksOfType<IMyGyro>(gyros, b => Me.IsSameConstructAs(b) && b.IsFunctional);
    foreach (var g in gyros)
    {
        g.Enabled = true;
        g.GyroOverride = (pitch != 0f || yaw != 0f || roll != 0f);
        g.Pitch = pitch; g.Yaw = yaw; g.Roll = roll;
    }
    Reply("OK", $"Giroscopios: P={pitch:0.##} Y={yaw:0.##} R={roll:0.##} ({gyros.Count})");
}

private IMyTerminalBlock FindBlock(string name)
{
    if (string.IsNullOrEmpty(name)) return null;

    var all = new List<IMyTerminalBlock>();
    GridTerminalSystem.GetBlocksOfType<IMyTerminalBlock>(all, b => Me.IsSameConstructAs(b));

    foreach (var b in all)
        if (!string.IsNullOrEmpty(b.CustomName) && b.CustomName.Equals(name, StringComparison.OrdinalIgnoreCase))
            return b;

    foreach (var b in all)
        if (b.BlockDefinition.SubtypeName.Equals(name, StringComparison.OrdinalIgnoreCase))
            return b;

    foreach (var b in all)
        if (!string.IsNullOrEmpty(b.CustomName) && b.CustomName.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
            return b;

    return null;
}

private IMyTerminalBlock FindBlockById(long entityId)
{
    if (entityId == 0) return null;
    var block = GridTerminalSystem.GetBlockWithId(entityId);
    if (block != null && Me.IsSameConstructAs(block))
        return block;
    return null;
}

private List<IMyTerminalBlock> FindBlocksOrGroup(string name)
{
    var result = new List<IMyTerminalBlock>();
    if (string.IsNullOrEmpty(name)) return result;

    var group = GridTerminalSystem.GetBlockGroupWithName(name);
    if (group != null)
    {
        var grpBlocks = new List<IMyTerminalBlock>();
        group.GetBlocks(grpBlocks, b => Me.IsSameConstructAs(b));
        if (grpBlocks.Count > 0) return grpBlocks;
    }

    var single = FindBlock(name);
    if (single != null) result.Add(single);
    return result;
}

private void HandleActivate(string[] p)
{
    if (p.Length < 2) { Reply("ERR", "ACTIVATE sin nombre"); return; }
    string blockName = p[1];

    var block = FindBlock(blockName);
    if (block == null) { Reply("ERR", $"Bloque '{blockName}' no encontrado"); return; }

    var timer = block as IMyTimerBlock;
    if (timer != null) { timer.Enabled = true; timer.StartCountdown(); Reply("OK", $"Temporizador '{blockName}' iniciado"); return; }

    var functional = block as IMyFunctionalBlock;
    if (functional != null) { functional.Enabled = true; Reply("OK", $"'{blockName}' activado"); return; }

    Reply("ERR", $"'{blockName}' no soporta activación");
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
        Reply("OK", $"Grupo '{targetName}': {method} ({okCount}/{targets.Count} bloques)");
}

private bool InvokeOnSingleBlock(IMyTerminalBlock block, string method, out string msg)
{
    string label = string.IsNullOrEmpty(block.CustomName) ? block.BlockDefinition.SubtypeName : block.CustomName;
    msg = "";

    var func = block as IMyFunctionalBlock;
    var timer = block as IMyTimerBlock;
    var door = block as IMyDoor;
    var piston = block as IMyPistonBase;
    var rotor = block as IMyMotorStator;
    var connector = block as IMyShipConnector;
    var gear = block as IMyLandingGear;
    var jump = block as IMyJumpDrive;
    var gun = block as IMyUserControllableGun;

    switch (method)
    {
        case "StartCountdown": if (timer != null) { timer.Enabled = true; timer.StartCountdown(); msg = $"{label}: cuenta atrás iniciada"; return true; } break;
        case "StopCountdown":  if (timer != null) { timer.StopCountdown(); msg = $"{label}: cuenta atrás detenida"; return true; } break;
        case "Trigger":        if (timer != null) { timer.Enabled = true; timer.Trigger(); msg = $"{label}: disparado"; return true; } break;

        case "OpenDoor":       if (door != null) { door.Enabled = true; door.OpenDoor(); msg = $"{label}: puerta abierta"; return true; } break;
        case "CloseDoor":      if (door != null) { door.Enabled = true; door.CloseDoor(); msg = $"{label}: puerta cerrada"; return true; } break;
        case "ToggleDoor":     if (door != null) { door.Enabled = true; door.ToggleDoor(); msg = $"{label}: puerta alternada"; return true; } break;

        case "Extend":         if (piston != null) { piston.Enabled = true; piston.Extend(); msg = $"{label}: extendiendo"; return true; } break;
        case "Retract":        if (piston != null) { piston.Enabled = true; piston.Retract(); msg = $"{label}: retrayendo"; return true; } break;
        case "Reverse":
            if (piston != null) { piston.Enabled = true; piston.Reverse(); msg = $"{label}: invertido"; return true; }
            if (rotor != null)  { rotor.Enabled = true; rotor.TargetVelocityRPM = -rotor.TargetVelocityRPM; msg = $"{label}: sentido invertido"; return true; }
            break;

        case "Attach":
            if (piston != null) { piston.Attach(); msg = $"{label}: cabezal acoplado"; return true; }
            if (rotor != null)  { rotor.Attach(); msg = $"{label}: cabezal acoplado"; return true; }
            break;
        case "Detach":
            if (piston != null) { piston.Detach(); msg = $"{label}: cabezal desacoplado"; return true; }
            if (rotor != null)  { rotor.Detach(); msg = $"{label}: cabezal desacoplado"; return true; }
            break;

        case "Connect":
            if (connector != null)
            {
                connector.Enabled = true;
                connector.Connect();
                msg = connector.Status == MyShipConnectorStatus.Connected
                    ? $"{label}: conectado"
                    : $"{label}: sin conector en rango para acoplar ({connector.Status})";
                return true;
            }
            break;
        case "Disconnect":     if (connector != null) { connector.Disconnect(); msg = $"{label}: desconectado"; return true; } break;
        case "ToggleConnect":  if (connector != null) { connector.Enabled = true; connector.ToggleConnect(); msg = $"{label}: conexión alternada"; return true; } break;

        case "Lock":
            if (gear != null)
            {
                gear.Enabled = true;
                gear.Lock();
                msg = gear.IsLocked
                    ? $"{label}: bloqueado"
                    : $"{label}: sin superficie en contacto para bloquear ({gear.LockMode})";
                return true;
            }
            break;
        case "Unlock":         if (gear != null) { gear.Unlock(); msg = $"{label}: tren desbloqueado"; return true; } break;
        case "SwitchLock":     if (gear != null) { gear.Enabled = true; gear.ApplyAction("SwitchLock"); msg = $"{label}: bloqueo alternado"; return true; } break;

        case "Jump":           if (jump != null) { jump.Enabled = true; jump.ApplyAction("Jump"); msg = $"{label}: salto iniciado"; return true; } break;
        case "ShootOnce":      if (gun != null) { gun.Enabled = true; gun.ShootOnce(); msg = $"{label}: disparo único"; return true; } break;
        case "Shoot":          if (gun != null) { gun.Enabled = true; gun.Shoot = true; msg = $"{label}: disparando"; return true; } break;
        case "StopShoot":      if (gun != null) { gun.Shoot = false; msg = $"{label}: fuego detenido"; return true; } break;

        case "TurnOn":         if (func != null) { func.Enabled = true; msg = $"{label}: encendido"; return true; } break;
        case "TurnOff":        if (func != null) { func.Enabled = false; msg = $"{label}: apagado"; return true; } break;
        case "Toggle":         if (func != null) { func.Enabled = !func.Enabled; msg = $"{label}: {(func.Enabled ? "encendido" : "apagado")}"; return true; } break;
        case "OnOff_On":       if (func != null) { func.Enabled = true; msg = $"{label}: encendido"; return true; } break;
        case "OnOff_Off":      if (func != null) { func.Enabled = false; msg = $"{label}: apagado"; return true; } break;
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
