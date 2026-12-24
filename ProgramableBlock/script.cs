private readonly StringBuilder _batchOut = new StringBuilder();
private readonly System.Globalization.CultureInfo _inv = System.Globalization.CultureInfo.InvariantCulture;

private string _autoMode = "NONE"; // "NONE", "LAND", "DOCK", "MOVE_REL", "LEVEL", "NAVIGATE", "NAVIGATE_PLANET"
private Vector3D _moveTargetPos;
private Vector3D _dockTargetPos;
private Vector3D _dockTargetForward;
private Vector3D _dockTargetUp;
private Vector3D _landSurfacePoint;
private Vector3D _landApproachDir;
private Vector3D _fixedForward;
private Vector3D _navTargetPos;
private double _navStopRadius = 15.0;
private double _navCruiseAltitude = 500.0;
private double _navMaxSpeed = 100.0;
private bool _hasZeroGLandTarget = false;
private string _dockTargetName = "";
private int _dockPhase = 0; // 0 = alineando a 14m, 1 = acercamiento final
private long _dockTargetGridId = 0;
private int _autoTicks = 0;

// Signos confirmados empíricamente en IMyGyro
private const double PitchSign = -1.0;
private const double YawSign   = -1.0;
private const double RollSign  = 1.0;

public Program()
{
    Runtime.UpdateFrequency = UpdateFrequency.Update10;
}

public void Main(string argument, UpdateType updateSource)
{
    _batchOut.Clear();
    UpdatePrecisionAutopilot();
    Runtime.UpdateFrequency = (_autoMode != "NONE") ? UpdateFrequency.Update1 : UpdateFrequency.Update10;

    string data = Me.CustomData;
    if (!string.IsNullOrEmpty(data) && !data.StartsWith("RES|") && !data.StartsWith("STATE|"))
    {
        Me.CustomData = "";
        var commands = data.Split(';');
        foreach (var cmd in commands)
        {
            string trimmed = cmd.Trim();
            if (string.IsNullOrEmpty(trimmed)) continue;
            ProcessCommand(trimmed);
        }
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
        case "STOP":          HandleStop(); break;
        case "LIGHTS":        HandleLights(p); break;
        case "THRUST":        HandleThrust(p); break;
        case "GYRO":          HandleGyro(p); break;
        case "ACTIVATE":      HandleActivate(p); break;
        case "INVOKE":        HandleInvoke(p); break;
        case "INVOKE_ID":     HandleInvokeById(p); break;
        case "SET_PROP":      HandleSetProperty(p); break;
        case "SET_PROP_ID":   HandleSetPropertyById(p); break;
        case "GET_PROP":      HandleGetProperty(p); break;
        case "LIST_PROPS":    HandleListProps(p); break;
        case "PRODUCE":       HandleProduce(p, false); break;
        case "DISASSEMBLE":   HandleProduce(p, true); break;
        case "CLEAR_QUEUE":   HandleClearQueue(p); break;
        case "MOVE":          HandleMoveItems(p); break;
        case "ACTIVATE_ID":   HandleActivateById(p); break;
        case "GET_PROP_ID":   HandleGetPropertyById(p); break;
        case "LIST_PROPS_ID": HandleListPropsById(p); break;
        case "NAVIGATE":      HandleNavigate(p); break;
        case "SET_NAV":       HandleSetNav(p); break;
        case "MOVE_REL":      HandleMoveRelative(p); break;
        case "LAND":          HandleLand(); break;
        case "DOCK":          HandleDock(p); break;
        case "LEVEL":         HandleLevel(); break;
        default:              Reply("ERR", $"Acción desconocida: {p[0]}"); break;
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

    foreach (var b in all)
        if (!string.IsNullOrEmpty(b.CustomName) && b.CustomName.Equals(name, StringComparison.OrdinalIgnoreCase))
            matches.Add(b);
    if (matches.Count > 0) return matches;

    foreach (var b in all)
        if (!string.IsNullOrEmpty(b.BlockDefinition.SubtypeName) && b.BlockDefinition.SubtypeName.Equals(name, StringComparison.OrdinalIgnoreCase))
            matches.Add(b);
    if (matches.Count > 0) return matches;

    foreach (var b in all)
        if (!string.IsNullOrEmpty(b.CustomName) && b.CustomName.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
            matches.Add(b);
    if (matches.Count > 0) return matches;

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

private double ParseD(string s, double fallback = 0.0)
{
    double v;
    return double.TryParse(s, System.Globalization.NumberStyles.Float, _inv, out v) ? v : fallback;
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
    return list.Count > 0 ? list[0] : null;
}

private void HandleNavigate(string[] p)
{
    ReleaseDockingAndGear();
    if (p.Length < 5) { Reply("ERR", "NAVIGATE incompleto"); return; }
    string destName = p[1];
    double x, y, z;
    if (!double.TryParse(p[2], System.Globalization.NumberStyles.Float, _inv, out x) ||
        !double.TryParse(p[3], System.Globalization.NumberStyles.Float, _inv, out y) ||
        !double.TryParse(p[4], System.Globalization.NumberStyles.Float, _inv, out z))
    {
        Reply("ERR", "Coordenadas GPS inválidas");
        return;
    }

    float speedLimit = p.Length >= 6 ? ParseF(p[5], 100f) : 100f;
    if (speedLimit <= 1f) speedLimit = 100f;
    _navMaxSpeed = speedLimit;
    float standoffNote = p.Length >= 7 ? ParseF(p[6], 0f) : 0f;
    _navCruiseAltitude = p.Length >= 8 ? Math.Max(40.0, (double)ParseF(p[7], 500f)) : 500.0;

    var remotes = new List<IMyRemoteControl>();
    GridTerminalSystem.GetBlocksOfType<IMyRemoteControl>(remotes, b => Me.IsSameConstructAs(b) && b.IsFunctional);
    if (remotes.Count == 0)
    {
        Reply("ERR", "La nave no tiene un bloque de Control Remoto operativo");
        return;
    }

    IMyRemoteControl rc = remotes[0];
    foreach (var r in remotes)
        if (r.IsMainCockpit) { rc = r; break; }

    _autoMode = "NONE";
    _autoTicks = 0;
    foreach (var t in Thrusters()) { t.Enabled = true; t.ThrustOverridePercentage = 0f; }
    foreach (var g in Gyros()) { g.Enabled = true; g.GyroOverride = false; }

    Vector3D destPos = new Vector3D(x, y, z);
    double dist = Vector3D.Distance(rc.GetPosition(), destPos);

    _navTargetPos = destPos;
    _navStopRadius = standoffNote > 0f ? 18.0 : 8.0;
    _fixedForward = rc.WorldMatrix.Forward;

    Vector3D grav = rc.GetNaturalGravity();
    if (grav.LengthSquared() > 0.01)
    {
        rc.DampenersOverride = true;
        rc.SetAutoPilotEnabled(false);
        EnableCollisionSensors();
        _autoMode = "NAVIGATE_PLANET";
        string marginText = standoffNote > 0f ? $", parada a {standoffNote:0} m" : "";
        Reply("OK", $"Navegación planetaria iniciada hacia '{destName}' ({dist:0} m, altitud crucero {_navCruiseAltitude:0} m, máx {_navMaxSpeed:0} m/s{marginText})");
    }
    else
    {
        rc.DampenersOverride = true;
        rc.SetAutoPilotEnabled(false);
        rc.ClearWaypoints();
        rc.FlightMode = FlightMode.OneWay;
        rc.SetCollisionAvoidance(true);
        rc.SpeedLimit = speedLimit;
        rc.AddWaypoint(destPos, destName);
        rc.SetAutoPilotEnabled(true);

        _autoMode = "NAVIGATE";
        string marginText = standoffNote > 0f ? $", parada a {standoffNote:0} m" : "";
        Reply("OK", $"Piloto espacial activado hacia '{destName}' ({dist:0} m{marginText}, evasión ON)");
    }
}

private void HandleSetNav(string[] p)
{
    float newSpeed = p.Length >= 2 ? ParseF(p[1], -1f) : -1f;
    float newAlt   = p.Length >= 3 ? ParseF(p[2], -1f) : -1f;

    if (_autoMode != "NAVIGATE_PLANET" && _autoMode != "NAVIGATE")
    {
        Reply("ERR", "No hay ninguna ruta de navegación activa");
        return;
    }

    var changes = new List<string>();
    if (newSpeed > 1f)
    {
        _navMaxSpeed = newSpeed;
        var rc = GetPrimaryController() as IMyRemoteControl;
        if (rc != null) rc.SpeedLimit = newSpeed;
        changes.Add($"velocidad máxima {newSpeed:0} m/s");
    }
    if (newAlt >= 20f)
    {
        _navCruiseAltitude = newAlt;
        changes.Add($"altitud crucero {newAlt:0} m");
    }

    if (changes.Count == 0)
        Reply("ERR", "Especifica una velocidad o altitud válida");
    else
        Reply("OK", $"Navegación actualizada: {string.Join(", ", changes)}");
}

private void HandleMoveRelative(string[] p)
{
    ReleaseDockingAndGear();
    if (p.Length < 3) { Reply("ERR", "MOVE_REL incompleto"); return; }
    string axis = p[1].ToLowerInvariant();
    double meters = Math.Abs((double)ParseF(p[2], 0f));
    if (meters < 0.5) { Reply("ERR", "Distancia demasiado corta"); return; }

    var rc = GetPrimaryController();
    if (rc == null) { Reply("ERR", "No hay cabina o control remoto operativo"); return; }

    var refM = rc.WorldMatrix;
    Vector3D dir;
    switch (axis)
    {
        case "forward":  dir = refM.Forward;  break;
        case "backward": dir = refM.Backward; break;
        case "left":     dir = refM.Left;     break;
        case "right":    dir = refM.Right;    break;
        case "up":       dir = refM.Up;       break;
        case "down":     dir = refM.Down;     break;
        default:
            Reply("ERR", $"Dirección desconocida: {axis}");
            return;
    }

    foreach (var t in Thrusters()) { t.Enabled = true; t.ThrustOverridePercentage = 0f; }
    foreach (var g in Gyros()) { g.Enabled = true; g.GyroOverride = false; }

    EnableCollisionSensors();
    rc.DampenersOverride = true;
    var remote = rc as IMyRemoteControl;
    if (remote != null) remote.SetAutoPilotEnabled(false);

    _moveTargetPos = rc.GetPosition() + (dir * meters);
    _autoTicks = 0;
    _autoMode = "MOVE_REL";
    Reply("OK", $"Desplazando {meters:0} m ({axis}) con compensación de masa y anticolisión");
}

private void HandleLand()
{
    var rc = GetPrimaryController();
    if (rc == null) { Reply("ERR", "No hay cabina o control remoto operativo"); return; }

    var gears = new List<IMyLandingGear>();
    GridTerminalSystem.GetBlocksOfType<IMyLandingGear>(gears, b => Me.IsSameConstructAs(b));
    if (gears.Count == 0)
    {
        Reply("ERR", "Esta nave no tiene trenes de aterrizaje ni placas magnéticas");
        return;
    }
    foreach (var g in gears) { g.Enabled = true; g.AutoLock = true; }

    foreach (var t in Thrusters()) { t.Enabled = true; t.ThrustOverridePercentage = 0f; }
    foreach (var g in Gyros()) { g.Enabled = true; }

    EnableCollisionSensors();
    rc.DampenersOverride = true;
    var remote = rc as IMyRemoteControl;
    if (remote != null) remote.SetAutoPilotEnabled(false);

    _hasZeroGLandTarget = false;
    Vector3D grav = rc.GetNaturalGravity();

    if (grav.LengthSquared() < 0.01)
    {
        Vector3D gearDir = GetLandingGearDownDirection(rc);
        Vector3D hitPt;
        double d = MeasureDistanceToSurface(gearDir, 150.0, out hitPt);
        if (d < 150.0)
        {
            _landSurfacePoint = hitPt;
            _landApproachDir = Vector3D.Normalize(hitPt - rc.GetPosition());
            _hasZeroGLandTarget = true;
        }
        else
        {
            d = MeasureDistanceToSurface(rc.WorldMatrix.Forward, 150.0, out hitPt);
            if (d < 150.0)
            {
                _landSurfacePoint = hitPt;
                _landApproachDir = Vector3D.Normalize(hitPt - rc.GetPosition());
                _hasZeroGLandTarget = true;
            }
            else
            {
                Reply("ERR", "En gravedad cero, orienta los trenes o una cámara hacia el asteroide/plataforma (<150 m) para aterrizar");
                return;
            }
        }
    }

    _fixedForward = rc.WorldMatrix.Forward;
    _autoTicks = 0;
    _autoMode = "LAND";
    Reply("OK", "Iniciando aterrizaje de precisión (descenso horizontal y anclaje automático)");
}

private void HandleDock(string[] p)
{
    if (p.Length < 11) { Reply("ERR", "DOCK incompleto"); return; }
    long.TryParse(p.Length >= 12 ? p[11] : "0", out _dockTargetGridId);
    _dockTargetName = p[1];
    _dockTargetPos = new Vector3D(ParseD(p[2]), ParseD(p[3]), ParseD(p[4]));
    _dockTargetForward = Vector3D.Normalize(new Vector3D(ParseD(p[5]), ParseD(p[6]), ParseD(p[7])));
    _dockTargetUp = Vector3D.Normalize(new Vector3D(ParseD(p[8]), ParseD(p[9]), ParseD(p[10])));

    var myConn = GetPrimaryConnector();
    if (myConn == null) { Reply("ERR", "Esta nave no tiene un conector operativo"); return; }

    myConn.Enabled = true;
    foreach (var t in Thrusters()) { t.Enabled = true; t.ThrustOverridePercentage = 0f; }
    foreach (var g in Gyros()) { g.Enabled = true; }

    EnableCollisionSensors();
    var rc = GetPrimaryController();
    if (rc != null) rc.DampenersOverride = true;
    var remote = rc as IMyRemoteControl;
    if (remote != null) remote.SetAutoPilotEnabled(false);

    _dockPhase = 0;
    _autoTicks = 0;
    _autoMode = "DOCK";
    Reply("OK", $"Iniciando acoplamiento con '{_dockTargetName}' (velocidad segura y anticolisión)");
}

private void HandleLevel()
{
    var rc = GetPrimaryController();
    if (rc == null) { Reply("ERR", "No hay cabina o control remoto operativo"); return; }

    Vector3D grav = rc.GetNaturalGravity();
    if (grav.LengthSquared() < 0.01)
    {
        Reply("ERR", "No hay gravedad planetaria detectada para alinear");
        return;
    }

    ReleaseDockingAndGear();
    foreach (var g in Gyros()) { g.Enabled = true; }
    _fixedForward = rc.WorldMatrix.Forward;
    _autoTicks = 0;
    _autoMode = "LEVEL";
    Reply("OK", "Nivelando la nave respecto al horizonte");
}

private Vector3D GetLandingGearDownDirection(IMyShipController rc)
{
    var gears = new List<IMyLandingGear>();
    GridTerminalSystem.GetBlocksOfType<IMyLandingGear>(gears, b => Me.IsSameConstructAs(b) && b.IsFunctional);
    if (gears.Count > 0)
    {
        Vector3D sum = Vector3D.Zero;
        foreach (var g in gears)
            sum += g.WorldMatrix.Down;
        if (sum.LengthSquared() > 0.001)
            return Vector3D.Normalize(sum);
    }
    return rc != null ? rc.WorldMatrix.Down : Me.WorldMatrix.Down;
}

private double MeasureDistanceToSurface(Vector3D scanDir, double maxScan, out Vector3D hitPoint)
{
    double dist;
    MeasureSurfaceNormal(scanDir, maxScan, out dist, out hitPoint);
    return dist;
}

private Vector3D MeasureSurfaceNormal(Vector3D scanDir, double maxScan, out double hitDistance, out Vector3D hitPoint)
{
    hitDistance = double.MaxValue;
    hitPoint = Vector3D.Zero;
    scanDir = Vector3D.Normalize(scanDir);

    var cams = new List<IMyCameraBlock>();
    GridTerminalSystem.GetBlocksOfType<IMyCameraBlock>(cams, b => Me.IsSameConstructAs(b) && b.IsFunctional);

    foreach (var cam in cams)
    {
        if (!cam.EnableRaycast) cam.EnableRaycast = true;
        if (Vector3D.Dot(cam.WorldMatrix.Forward, scanDir) < 0.55) continue;
        if (!cam.CanScan(maxScan)) continue;

        MyDetectedEntityInfo hCenter = cam.Raycast(maxScan, 0f, 0f);
        if (!hCenter.IsEmpty() && hCenter.EntityId != Me.CubeGrid.EntityId && hCenter.HitPosition.HasValue)
        {
            double d = Vector3D.Distance(cam.GetPosition(), hCenter.HitPosition.Value);
            if (d < hitDistance)
            {
                hitDistance = d;
                hitPoint = hCenter.HitPosition.Value;

                if (cam.CanScan(maxScan) && cam.CanScan(maxScan))
                {
                    var h1 = cam.Raycast(maxScan, 8f, 0f);
                    var h2 = cam.Raycast(maxScan, 0f, 8f);
                    if (!h1.IsEmpty() && !h2.IsEmpty() && h1.HitPosition.HasValue && h2.HitPosition.HasValue)
                    {
                        Vector3D v1 = h1.HitPosition.Value - hCenter.HitPosition.Value;
                        Vector3D v2 = h2.HitPosition.Value - hCenter.HitPosition.Value;
                        Vector3D n = Vector3D.Cross(v1, v2);
                        if (n.LengthSquared() > 0.0001)
                        {
                            n = Vector3D.Normalize(n);
                            if (Vector3D.Dot(n, -scanDir) < 0) n = -n;
                            return n;
                        }
                    }
                }
            }
        }
    }
    return Vector3D.Zero;
}

private void AlignShipToVectors(IMyShipController rc, Vector3D desiredForward, Vector3D desiredUp)
{
    AlignMatrixToVectors(rc, rc.WorldMatrix, desiredForward, desiredUp);
}

private void AlignGearToSurface(IMyShipController rc, Vector3D currentGearDir, Vector3D targetSurfaceDir)
{
    Vector3D desiredUp = -Vector3D.Normalize(targetSurfaceDir);
    Vector3D refFwd = _fixedForward.LengthSquared() > 0.01 ? _fixedForward : rc.WorldMatrix.Forward;

    Vector3D desiredFwd = refFwd - Vector3D.Dot(refFwd, desiredUp) * desiredUp;
    if (desiredFwd.LengthSquared() < 0.01)
    {
        Vector3D refRight = rc.WorldMatrix.Right;
        desiredFwd = Vector3D.Cross(desiredUp, refRight);
        if (desiredFwd.LengthSquared() < 0.01)
            desiredFwd = Vector3D.Cross(desiredUp, rc.WorldMatrix.Forward);
    }
    desiredFwd = Vector3D.Normalize(desiredFwd);
    AlignMatrixToVectors(rc, rc.WorldMatrix, desiredFwd, desiredUp);
}

private void AlignMatrixToVectors(IMyShipController rc, MatrixD current, Vector3D desiredForward, Vector3D desiredUp)
{
    Vector3D f = Vector3D.Normalize(desiredForward);
    Vector3D u = Vector3D.Normalize(desiredUp - Vector3D.Dot(desiredUp, f) * f);
    if (u.LengthSquared() < 0.01) u = current.Up;

    Vector3D rotError = Vector3D.Cross(current.Forward, f) + Vector3D.Cross(current.Up, u);

    if (Vector3D.Dot(current.Forward, f) < -0.9)
        rotError += current.Up * 1.0;
    if (Vector3D.Dot(current.Up, u) < -0.9)
        rotError += current.Forward * 1.0;

    Vector3D angVel = rc != null ? rc.GetShipVelocities().AngularVelocity : Vector3D.Zero;

    double errSq = rotError.LengthSquared();
    double avSq  = angVel.LengthSquared();

    if (errSq < 3e-6 && avSq < 3e-6 && _autoMode == "LEVEL")
    {
        foreach (var g in Gyros()) g.GyroOverride = false;
        return;
    }

    double errLen = Math.Sqrt(errSq);
    double kp, kd;
    if (errLen > 0.30)      { kp = 1.2; kd = 1.6; }
    else if (errLen > 0.05) { kp = 1.5; kd = 1.8; }
    else                    { kp = 2.0; kd = 2.2; }

    Vector3D raw = (rotError * kp) - (angVel * kd);

    const double limit = 0.5;
    double rawLen = raw.Length();
    Vector3D desiredWorldAngVel;
    if (rawLen > 1e-6)
    {
        double softLen = limit * rawLen / Math.Sqrt(limit * limit + rawLen * rawLen);
        desiredWorldAngVel = raw * (softLen / rawLen);
    }
    else
    {
        desiredWorldAngVel = Vector3D.Zero;
    }

    foreach (var g in Gyros())
    {
        g.Enabled = true;
        g.GyroOverride = true;

        double pitch = Vector3D.Dot(desiredWorldAngVel, g.WorldMatrix.Right)   * PitchSign;
        double yaw   = Vector3D.Dot(desiredWorldAngVel, g.WorldMatrix.Up)      * YawSign;
        double roll  = Vector3D.Dot(desiredWorldAngVel, g.WorldMatrix.Forward) * RollSign;

        g.Pitch = (float)MathHelper.Clamp(pitch, -1f, 1f);
        g.Yaw   = (float)MathHelper.Clamp(yaw,   -1f, 1f);
        g.Roll  = (float)MathHelper.Clamp(roll,  -1f, 1f);
    }
}

private void EnableCollisionSensors()
{
    var rc = GetPrimaryController();
    bool inPlanetGravity = rc != null && rc.GetNaturalGravity().LengthSquared() > 0.01;

    var cams = new List<IMyCameraBlock>();
    GridTerminalSystem.GetBlocksOfType<IMyCameraBlock>(cams, b => Me.IsSameConstructAs(b) && b.IsFunctional);
    foreach (var c in cams) c.EnableRaycast = true;

    var sensors = new List<IMySensorBlock>();
    GridTerminalSystem.GetBlocksOfType<IMySensorBlock>(sensors, b => Me.IsSameConstructAs(b) && b.IsFunctional);
    foreach (var s in sensors)
    {
        s.Enabled = true;
        s.DetectLargeShips = true;
        s.DetectSmallShips = true;
        s.DetectStations = true;
        s.DetectAsteroids = !inPlanetGravity;
        s.DetectSubgrids = false;
    }
}

private bool CheckObstacleInDirection(IMyShipController rc, Vector3D moveDir, double scanRangeMeters, out string obstacleName, out bool hasCameraCoverage, bool ignorePlanet = false)
{
    obstacleName = "";
    hasCameraCoverage = false;
    if (moveDir.LengthSquared() < 0.01) return false;
    moveDir = Vector3D.Normalize(moveDir);

    var sensors = new List<IMySensorBlock>();
    GridTerminalSystem.GetBlocksOfType<IMySensorBlock>(sensors, b => Me.IsSameConstructAs(b) && b.IsWorking);
    foreach (var s in sensors)
    {
        hasCameraCoverage = true;
        if (s.IsActive && !s.LastDetectedEntity.IsEmpty())
        {
            var ent = s.LastDetectedEntity;
            if (ent.EntityId == Me.CubeGrid.EntityId) continue;
            if (ignorePlanet && ent.Type == MyDetectedEntityType.Planet) continue;
            if (_autoMode == "DOCK" && _dockTargetGridId != 0 && ent.EntityId == _dockTargetGridId) continue;

            Vector3D toEnt = ent.Position - rc.GetPosition();
            if (toEnt.LengthSquared() > 0.1 && Vector3D.Dot(Vector3D.Normalize(toEnt), moveDir) < 0.35)
                continue;

            obstacleName = string.IsNullOrEmpty(ent.Name) ? ent.Type.ToString() : ent.Name;
            return true;
        }
    }

    var cams = new List<IMyCameraBlock>();
    GridTerminalSystem.GetBlocksOfType<IMyCameraBlock>(cams, b => Me.IsSameConstructAs(b) && b.IsFunctional);
    float[] pitchAngles = { 0f, 15f, -15f, 0f, 0f };
    float[] yawAngles   = { 0f, 0f, 0f, 15f, -15f };

    foreach (var cam in cams)
    {
        if (!cam.EnableRaycast) cam.EnableRaycast = true;
        if (Vector3D.Dot(cam.WorldMatrix.Forward, moveDir) < 0.5) continue;
        hasCameraCoverage = true;

        for (int r = 0; r < 5; r++)
        {
            if (!cam.CanScan(scanRangeMeters)) break;
            MyDetectedEntityInfo hit = cam.Raycast(scanRangeMeters, pitchAngles[r], yawAngles[r]);
            if (!hit.IsEmpty() && hit.EntityId != Me.CubeGrid.EntityId && hit.HitPosition.HasValue)
            {
                if (ignorePlanet && hit.Type == MyDetectedEntityType.Planet) continue;
                if (_autoMode == "DOCK" && _dockTargetGridId != 0 && hit.EntityId == _dockTargetGridId) continue;

                obstacleName = string.IsNullOrEmpty(hit.Name) ? hit.Type.ToString() : hit.Name;
                return true;
            }
        }
    }

    return false;
}

private void UpdatePrecisionAutopilot()
{
    if (_autoMode == "NONE") return;

    var rc = GetPrimaryController();
    if (rc == null) { _autoMode = "NONE"; return; }

    _autoTicks++;
    Vector3D grav = rc.GetNaturalGravity();

    if (_autoMode == "MOVE_REL")
    {
        if (grav.LengthSquared() > 0.01)
            AlignShipToVectors(rc, rc.WorldMatrix.Forward, -Vector3D.Normalize(grav));

        Vector3D toGoal = _moveTargetPos - rc.GetPosition();
        double dist = toGoal.Length();

        if (dist <= 0.75)
        {
            HandleStop();
            Reply("OK", "Desplazamiento completado. Nave estabilizada en posición.");
            return;
        }

        Vector3D moveDir = toGoal / dist;
        string obs;
        bool hasCoverage;
        double scanDist = Math.Min(50.0, dist + 15.0);
        if (CheckObstacleInDirection(rc, moveDir, scanDist, out obs, out hasCoverage))
        {
            HandleStop();
            Reply("ERR", $"Desplazamiento detenido por seguridad: obstáculo '{obs}' detectado");
            return;
        }

        double maxCruise = hasCoverage ? 15.0 : 5.0;
        double targetSpeed = dist > 30 ? maxCruise : Math.Max(1.5, dist * 0.4);
        ApplyPhysicsForceControl(rc, moveDir * targetSpeed, grav);
    }
    else if (_autoMode == "LEVEL")
    {
        if (grav.LengthSquared() < 0.01) { HandleStop(); return; }
        Vector3D gravDir = Vector3D.Normalize(grav);
        AlignGearToSurface(rc, GetLandingGearDownDirection(rc), gravDir);

        double angleOff = Vector3D.Dot(rc.WorldMatrix.Up, -gravDir);
        double angSpeed = rc.GetShipVelocities().AngularVelocity.Length();

        if (angleOff > 0.9999 && angSpeed < 0.01)
        {
            HandleStop();
            Reply("OK", "Nave nivelada respecto a la gravedad y giroscopios liberados.");
        }
        else if (_autoTicks > 600)
        {
            double errDeg = Math.Acos(Math.Max(-1.0, Math.Min(1.0, angleOff))) * 180.0 / Math.PI;
            HandleStop();
            Reply("OK", $"Nivelación finalizada (error {errDeg:0.0}°).");
        }
    }
    else if (_autoMode == "NAVIGATE_PLANET")
    {
        if (grav.LengthSquared() < 0.01)
        {
            HandleStop();
            return;
        }

        Vector3D upDir = -Vector3D.Normalize(grav);
        Vector3D toDest = _navTargetPos - rc.GetPosition();

        Vector3D horizToDest = toDest - Vector3D.Dot(toDest, upDir) * upDir;
        double horizDist = horizToDest.Length();

        double arrivalRadius = Math.Max(_navStopRadius, 22.0);
        if (horizDist <= arrivalRadius)
        {
            HandleStop();
            Reply("OK", "Destino planetario alcanzado. Nave estabilizada.");
            return;
        }

        Vector3D horizDir = horizToDest / horizDist;
        AlignMatrixToVectors(rc, rc.WorldMatrix, horizDir, upDir);

        double surfaceAlt = 500.0;
        rc.TryGetPlanetElevation(MyPlanetElevation.Surface, out surfaceAlt);

        double targetAlt = horizDist > 250.0 ? _navCruiseAltitude : Math.Max(40.0, (horizDist / 250.0) * _navCruiseAltitude);
        double altError = targetAlt - surfaceAlt;
        double verticalSpeed = MathHelper.Clamp(altError * 0.6, -25.0, 35.0);

        string obs;
        bool hasCoverage;
        bool mountainAhead = CheckObstacleInDirection(rc, horizDir, 250.0, out obs, out hasCoverage, ignorePlanet: false);
        double safeCap = hasCoverage ? _navMaxSpeed : Math.Min(_navMaxSpeed, 45.0);
        double cruiseSpeed = horizDist > 300.0 ? safeCap : Math.Max(8.0, Math.Min(safeCap, horizDist * 0.25));

        if (mountainAhead)
        {
            verticalSpeed = Math.Max(verticalSpeed, 30.0);
            cruiseSpeed = Math.Min(cruiseSpeed, 15.0);
        }

        if (surfaceAlt < 150.0 && horizDist > 250.0)
            cruiseSpeed = Math.Min(cruiseSpeed, 15.0);

        Vector3D desiredVel = (horizDir * cruiseSpeed) + (upDir * verticalSpeed);
        ApplyPhysicsForceControl(rc, desiredVel, grav);
    }
    else if (_autoMode == "NAVIGATE")
    {
        var remote = rc as IMyRemoteControl;
        double distToDest = Vector3D.Distance(rc.GetPosition(), _navTargetPos);

        if (distToDest <= _navStopRadius || (remote != null && !remote.IsAutoPilotEnabled))
        {
            HandleStop();
            Reply("OK", "Destino alcanzado. Piloto automático desactivado y nave estabilizada.");
            return;
        }
    }
    else if (_autoMode == "LAND")
    {
        var gears = new List<IMyLandingGear>();
        GridTerminalSystem.GetBlocksOfType<IMyLandingGear>(gears, b => Me.IsSameConstructAs(b));
        foreach (var g in gears)
        {
            if (g.LockMode == LandingGearMode.ReadyToLock)
                g.Lock();

            if (g.IsLocked)
            {
                HandleStop();
                Reply("OK", "Aterrizaje completado. Trenes de aterrizaje anclados.");
                return;
            }
        }

        Vector3D gearDir = GetLandingGearDownDirection(rc);
        Vector3D landDir;
        Vector3D alignTargetDir;
        double distToSurface = 40.0;

        if (grav.LengthSquared() >= 0.01)
        {
            // En planeta: mantener la cabina siempre horizontal respecto a la gravedad para conservar toda la sustentación
            landDir = Vector3D.Normalize(grav);
            alignTargetDir = landDir;

            double planetAlt = 100.0;
            rc.TryGetPlanetElevation(MyPlanetElevation.Surface, out planetAlt);

            Vector3D hitPt;
            double rayDist;
            MeasureSurfaceNormal(landDir, 80.0, out rayDist, out hitPt);
            double blockDist = rayDist < 80.0 ? Math.Max(0.5, rayDist - 2.0) : double.MaxValue;
            distToSurface = Math.Min(planetAlt, blockDist);

            AlignGearToSurface(rc, gearDir, alignTargetDir);
        }
        else
        {
            if (!_hasZeroGLandTarget) { HandleStop(); return; }
            Vector3D toSurface = _landSurfacePoint - rc.GetPosition();
            double rawDist = toSurface.Length();
            landDir = rawDist > 0.1 ? (toSurface / rawDist) : _landApproachDir;
            alignTargetDir = landDir;

            Vector3D hitPt;
            double rayDist;
            Vector3D surfNormal = MeasureSurfaceNormal(gearDir, 150.0, out rayDist, out hitPt);
            if (rayDist < 150.0)
            {
                _landSurfacePoint = hitPt;
                distToSurface = Math.Max(0.5, rayDist - 2.0);
                if (surfNormal.LengthSquared() > 0.5)
                    alignTargetDir = -surfNormal;
            }
            else
            {
                distToSurface = Math.Max(0.5, rawDist - 2.5);
            }

            AlignGearToSurface(rc, gearDir, alignTargetDir);
        }

        double alignment = Vector3D.Dot(gearDir, alignTargetDir);
        double targetSpeed = alignment < 0.96
            ? 0.0
            : (distToSurface > 40 ? 6.0 : (distToSurface > 15 ? 2.5 : (distToSurface > 5 ? 1.2 : 0.6)));

        ApplyPhysicsForceControl(rc, landDir * targetSpeed, grav);
    }
    else if (_autoMode == "DOCK")
    {
        var myConn = GetPrimaryConnector();
        if (myConn == null) { HandleStop(); return; }

        if (myConn.Status == MyShipConnectorStatus.Connected)
        {
            HandleStop();
            Reply("OK", $"Acoplamiento completado con '{_dockTargetName}'.");
            return;
        }
        if (myConn.Status == MyShipConnectorStatus.Connectable)
        {
            myConn.Connect();
            if (myConn.Status == MyShipConnectorStatus.Connected)
            {
                HandleStop();
                Reply("OK", $"Acoplamiento completado con '{_dockTargetName}'.");
                return;
            }
        }

        Vector3D desiredConnForward = -_dockTargetForward;
        Vector3D desiredConnUp = _dockTargetUp;

        if (grav.LengthSquared() > 0.01)
        {
            Vector3D planetUp = -Vector3D.Normalize(grav);
            Vector3D localConnFwd = Vector3D.TransformNormal(myConn.WorldMatrix.Forward, MatrixD.Transpose(rc.WorldMatrix));

            double fComp = -localConnFwd.Z;
            double rComp =  localConnFwd.X;
            double horizMag = Math.Sqrt(fComp * fComp + rComp * rComp);

            Vector3D desiredShipFwd;
            if (horizMag < 0.35)
            {
                desiredShipFwd = _dockTargetUp - Vector3D.Dot(_dockTargetUp, planetUp) * planetUp;
                if (desiredShipFwd.LengthSquared() < 0.01) desiredShipFwd = rc.WorldMatrix.Forward;
            }
            else
            {
                Vector3D horizTargetDir = desiredConnForward - Vector3D.Dot(desiredConnForward, planetUp) * planetUp;
                if (horizTargetDir.LengthSquared() < 0.001) horizTargetDir = rc.WorldMatrix.Forward;
                horizTargetDir = Vector3D.Normalize(horizTargetDir);

                desiredShipFwd = (horizTargetDir * fComp) - (Vector3D.Cross(horizTargetDir, planetUp) * rComp);
            }

            AlignShipToVectors(rc, desiredShipFwd, planetUp);
        }
        else
        {
            MatrixD connOrientation = myConn.WorldMatrix.GetOrientation();
            MatrixD shipOrientation = rc.WorldMatrix.GetOrientation();
            MatrixD relConnToShip = connOrientation * MatrixD.Transpose(shipOrientation);

            Vector3D f = Vector3D.Normalize(desiredConnForward);
            Vector3D u = Vector3D.Normalize(desiredConnUp - Vector3D.Dot(desiredConnUp, f) * f);
            if (u.LengthSquared() < 0.01) u = myConn.WorldMatrix.Up;
            MatrixD targetConnWorld = MatrixD.CreateWorld(Vector3D.Zero, f, u);

            MatrixD desiredShipWorld = MatrixD.Transpose(relConnToShip) * targetConnWorld;
            AlignShipToVectors(rc, desiredShipWorld.Forward, desiredShipWorld.Up);
        }

        double offset = _dockPhase == 0 ? 14.0 : 0.35;
        Vector3D goalPos = _dockTargetPos + (_dockTargetForward * offset);
        Vector3D toGoal = goalPos - myConn.GetPosition();
        double dist = toGoal.Length();

        if (_dockPhase == 0 && dist < 1.5)
            _dockPhase = 1;

        Vector3D moveDir = dist > 0.01 ? (toGoal / dist) : desiredConnForward;
        string obs;
        bool hasCoverage;
        double checkDist = _dockPhase == 0 ? 45.0 : 8.0;
        if (CheckObstacleInDirection(rc, moveDir, checkDist, out obs, out hasCoverage))
        {
            HandleStop();
            Reply("ERR", $"Acoplamiento abortado por seguridad: obstáculo detectado ('{obs}')");
            return;
        }

        double maxSpeed = _dockPhase == 0 ? Math.Min(hasCoverage ? 8.0 : 4.0, dist * 0.45) : Math.Min(1.5, Math.Max(0.5, dist * 0.7));
        Vector3D desiredVel = dist > 0.05 ? moveDir * maxSpeed : Vector3D.Zero;
        ApplyPhysicsForceControl(rc, desiredVel, grav);
    }
}

private void ApplyPhysicsForceControl(IMyShipController rc, Vector3D desiredVel, Vector3D grav)
{
    double mass = rc.CalculateShipMass().PhysicalMass;
    if (mass <= 1.0) mass = 1000.0;

    Vector3D currentVel = rc.GetShipVelocities().LinearVelocity;
    Vector3D velError = desiredVel - currentVel;

    Vector3D desiredAccel = (velError * 2.2) - grav;
    Vector3D requiredForce = desiredAccel * mass;

    var allThrusters = Thrusters();
    foreach (var t in allThrusters)
    {
        Vector3D pushDir = t.WorldMatrix.Backward;
        double fProj = Vector3D.Dot(requiredForce, pushDir);
        if (fProj <= 10.0)
        {
            t.ThrustOverridePercentage = 0f;
            continue;
        }

        double totalDirThrust = 0.0;
        foreach (var other in allThrusters)
        {
            if (Vector3D.Dot(other.WorldMatrix.Backward, pushDir) > 0.9)
                totalDirThrust += other.MaxEffectiveThrust;
        }

        if (totalDirThrust > 1.0)
            t.ThrustOverridePercentage = (float)MathHelper.Clamp(fProj / totalDirThrust, 0.01, 1.0);
        else
            t.ThrustOverridePercentage = 0f;
    }

    if (grav.LengthSquared() > 0.01)
    {
        Vector3D upDir = -Vector3D.Normalize(grav);
        double reqUpForce = Vector3D.Dot(requiredForce, upDir);
        double maxUpThrust = 0.0;
        foreach (var t in allThrusters)
        {
            if (t.IsWorking)
            {
                double dot = Vector3D.Dot(t.WorldMatrix.Backward, upDir);
                if (dot > 0.1) maxUpThrust += t.MaxEffectiveThrust * dot;
            }
        }
        if (maxUpThrust > 1.0 && reqUpForce > maxUpThrust * 0.98 && (_autoTicks % 120 == 1))
        {
            Reply("WARN", $"Empuje vertical al límite ({(reqUpForce / maxUpThrust * 100):0}% de capacidad para {mass / 1000:0.1} t). Reduce carga o altitud.");
        }
    }
}

private void ReleaseDockingAndGear()
{
    var connectors = new List<IMyShipConnector>();
    GridTerminalSystem.GetBlocksOfType<IMyShipConnector>(connectors, b => Me.IsSameConstructAs(b));
    foreach (var c in connectors)
    {
        if (c.Status == MyShipConnectorStatus.Connected)
            c.Disconnect();
    }

    var gears = new List<IMyLandingGear>();
    GridTerminalSystem.GetBlocksOfType<IMyLandingGear>(gears, b => Me.IsSameConstructAs(b));
    foreach (var g in gears)
    {
        g.AutoLock = false;
        if (g.IsLocked)
            g.Unlock();
    }

    var tanks = new List<IMyGasTank>();
    GridTerminalSystem.GetBlocksOfType<IMyGasTank>(tanks, b => Me.IsSameConstructAs(b));
    foreach (var t in tanks)
    {
        if (t.Stockpile)
            t.Stockpile = false;
    }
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

    _autoMode = "NONE";
    _autoTicks = 0;

    var ships = new List<IMyShipController>();
    GridTerminalSystem.GetBlocksOfType<IMyShipController>(ships, b => Me.IsSameConstructAs(b));
    foreach (var s in ships) s.DampenersOverride = true;

    var remotes = new List<IMyRemoteControl>();
    GridTerminalSystem.GetBlocksOfType<IMyRemoteControl>(remotes, b => Me.IsSameConstructAs(b));
    foreach (var r in remotes) r.SetAutoPilotEnabled(false);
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

private void HandleThrust(string[] p)
{
    if (p.Length < 3) { Reply("ERR", "THRUST incompleto"); return; }
    string axis = p[1].ToLowerInvariant();
    float value = Math.Abs(ParseF(p[2]));
    if (value > 1f) value = 1f;

    if ((_autoMode == "NAVIGATE_PLANET" || _autoMode == "NAVIGATE") && axis == "forward")
    {
        float spd = Math.Max(10f, value * 100f);
        _navMaxSpeed = spd;
        var rem = GetPrimaryController() as IMyRemoteControl;
        if (rem != null) rem.SpeedLimit = spd;
        Reply("OK", $"Velocidad de crucero ajustada a {spd:0} m/s");
        return;
    }

    ReleaseDockingAndGear();

    var rc = GetPrimaryController();
    var refMatrix = rc != null ? rc.WorldMatrix : Me.WorldMatrix;
    Vector3D moveDir;
    switch (axis)
    {
        case "forward":  moveDir = refMatrix.Forward;  break;
        case "backward": moveDir = refMatrix.Backward; break;
        case "left":     moveDir = refMatrix.Left;     break;
        case "right":    moveDir = refMatrix.Right;    break;
        case "up":       moveDir = refMatrix.Up;       break;
        case "down":     moveDir = refMatrix.Down;     break;
        default:
            Reply("ERR", $"Eje de empuje desconocido: {axis}");
            return;
    }

    double mass = rc != null ? rc.CalculateShipMass().PhysicalMass : 1000.0;
    Vector3D grav = rc != null ? rc.GetNaturalGravity() : Vector3D.Zero;
    Vector3D hoverForce = -grav * mass;

    var allThrusters = Thrusters();
    int applied = 0;
    foreach (var t in allThrusters)
    {
        if (!t.Enabled) t.Enabled = true;
        Vector3D pushDir = t.WorldMatrix.Backward;

        double totalDirThrust = 0.0;
        foreach (var other in allThrusters)
        {
            if (Vector3D.Dot(other.WorldMatrix.Backward, pushDir) > 0.9)
                totalDirThrust += other.MaxEffectiveThrust;
        }

        double hoverRatio = (totalDirThrust > 1.0) ? Math.Max(0.0, Vector3D.Dot(hoverForce, pushDir) / totalDirThrust) : 0.0;
        bool isCommandAxis = Vector3D.Dot(pushDir, moveDir) > 0.9;

        if (isCommandAxis)
        {
            t.ThrustOverridePercentage = (float)MathHelper.Clamp(hoverRatio + value, 0.01, 1.0);
            applied++;
        }
        else if (hoverRatio > 0.01)
        {
            t.ThrustOverridePercentage = (float)MathHelper.Clamp(hoverRatio, 0.01, 1.0);
        }
        else
        {
            t.ThrustOverridePercentage = 0f;
        }
    }

    if (applied == 0)
        Reply("ERR", $"No hay propulsores en dirección {axis}");
    else
        Reply("OK", $"Empuje {axis} al {(value * 100f):0}% neto ({applied} propulsores, compensación de peso activa)");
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
        g.Enabled = true;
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
            var cLock = block as IMyShipConnector;
            if (cLock != null)
            {
                cLock.Enabled = true;
                cLock.Connect();
                msg = cLock.Status == MyShipConnectorStatus.Connected
                    ? $"{label}: acoplado"
                    : $"{label}: sin conector en rango ({cLock.Status})";
                return true;
            }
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
