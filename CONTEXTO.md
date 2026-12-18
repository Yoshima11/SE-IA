🎯 Objetivo
Plugin de cliente para Space Engineers 1 (cargado con Pulsar v2.4.3 en Linux/Arch) que integra un LLM local (Qwen2.5-0.5B-Instruct en formato ONNX) para controlar una nave mediante órdenes en lenguaje natural. La inferencia corre dentro del proceso del juego vía Microsoft.ML.OnnxRuntimeGenAI 0.20.0. El plugin se comunica con un Bloque Programable (PB) llamado AI_CTRL a través de su CustomData; el script del PB ejecuta las acciones sobre thrusters, gyros y luces.

🏗️ Arquitectura
text
Chat/tecla F9 → Plugin (ONNX inference, JSON) → PB.CustomData ("THRUST|forward|0.5")
    → Script PB (C# in-game) → IMyThrust / IMyGyro / IMyLightingBlock
Plugin.cs: escucha F9, ejecuta inferencia en Task.Run, traduce JSON a formato ACCION|param1|param2, escribe en CustomData del PB.

Script del PB (AI_CTRL): lee CustomData, ejecuta la acción y limpia el campo.

Modelo: ~/Programas/SE-IA/models/qwen2.5-0.5b/ con model.onnx (q4, 786 MB), genai_config.json (con past_present_share_buffer: false), tokenizer, configs.

⚙️ Entorno
SO: Arch Linux, .NET SDK 10.0.116, runtime 10.0.16 en /usr/share/dotnet.

Juego: /mnt/sdc2/SteamLibrary/steamapps/common/SpaceEngineers/

Pulsar: /mnt/sdc2/.../SpaceEngineers/Pulsar/, lanzado nativo (sin Proton) con:

text
/mnt/sdc2/.../Pulsar/Interim.bin %command%
Deploy del plugin: Pulsar/Legacy/Local/SeAiController/ (el flavor Interim cae a Legacy porque no existe carpeta Interim).

Logs:

Pulsar: Pulsar/Legacy/info.log

Juego: ~/.config/SpaceEngineers/SpaceEngineers_*.log

Plugin: ~/Programas/SE-IA/seai_debug.log (vía File.AppendAllText)

Entorno Python: ~/Programas/SE-IA/.venv-hf con huggingface_hub[cli] para descargar modelos.

📁 Estructura relevante del repo ~/Programas/SE-IA/
text
├── ClientPlugin/
│   ├── Plugin.cs                    ← lógica principal (modificado)
│   ├── ClientPlugin.csproj          ← RID, packages, targets (modificado)
│   ├── Config.cs                    ← template sin tocar
│   ├── Settings/ConfigStorage.cs    ← necesita Plugin.Name (namespace ClientPlugin)
│   ├── Settings/SettingsGenerator.cs ← neutralizado (vacío)
│   └── ...
├── models/qwen2.5-0.5b/             ← modelo ONNX + tokenizer + genai_config.json
├── Directory.Build.props            ← template (NO tocar)
├── Directory.Build.props.user       ← rutas locales (modificado)
├── SeAiController.xml               ← descriptor del plugin (modificado)
├── seai_debug.log                   ← log propio del plugin
└── ...
📝 Archivos modificados
Archivo	Cambios
ClientPlugin/Plugin.cs	Reescrito completamente. Clase Plugin : IPlugin en namespace ClientPlugin. Init carga modelo + tokenizer. Update con guards (MyAPIGateway.Session/Input/Player != null), disparo por MyKeys.F9, cola de entrada/salida, inferencia en Task.Run, SendToPb escribe CustomData. FindPb() busca por nombre en la malla controlada (pendiente: cambiar a MyEntities.GetEntities para funcionar sin estar sentado). Logging dual vía Dbg (archivo + MyLog).
ClientPlugin/ClientPlugin.csproj	Añadido <RuntimeIdentifier>linux-x64</RuntimeIdentifier>. Añadidos PackageReference: Microsoft.ML.OnnxRuntimeGenAI 0.20.0 y Microsoft.ML.OnnxRuntime 1.32.0. Añadido <ItemGroup> con <None Include="$(NuGetPackageRoot).../*.so"> para copiar .so al output. Añadido target DeployNativeLibs (después de DeployPlugin) que copia $(TargetDir)*.so a $(PluginDirectory).
Directory.Build.props.user	Rellenado: <Bin64>/mnt/sdc2/.../SpaceEngineers/Bin64</Bin64> y <Pulsar>/mnt/sdc2/.../SpaceEngineers/Pulsar</Pulsar>. Sin esto, DeployPlugin no copiaba nada.
SeAiController.xml	Reescrito con esquema correcto: raíz <PluginData xmlns:xsd=... xmlns:xsi=... xsi:type="GitHubPlugin"> (antes era <Plugin>, que causaba InvalidOperationException). Incluye <FriendlyName>SeAiController</FriendlyName>, <Id> (GUID), <RepoId>, <SourceDirectories><Directory>ClientPlugin</Directory></SourceDirectories>, <NuGetReferences> con los dos paquetes. Importante: sin <NuGetReferences>, Pulsar (al compilar desde sources) fallaba con CS0234: 'ML' does not exist.
ClientPlugin/Settings/SettingsGenerator.cs	Neutralizado (contenido vacío con comentario) para evitar clase SeAiController duplicada.
models/qwen2.5-0.5b/genai_config.json	Cambiado "past_present_share_buffer": true → false. Sin esto, la inferencia fallaba con INVALID_ARGUMENT: output shape {1,2,64,64} vs computed {1,2,73,64} (buffer KV preasignado más pequeño que el prompt).
models/qwen2.5-0.5b/*	Descargados vía hf download: model_q4.onnx (renombrado a model.onnx), tokenizer.json, tokenizer_config.json, config.json, generation_config.json, vocab.json, merges.txt, special_tokens_map.json, added_tokens.json, genai_config.json.
🔧 Script del PB (no es archivo del repo, va en el editor in-game)
Bloque Programable renombrado a AI_CTRL. Script en C# que:

Lee Me.CustomData, si cambió desde la última vez lo procesa y lo limpia.

Parsea formato ACCION|param1|param2|...:

STOP: thrusters override 0, gyros override off, dampeners on.

LIGHTS|true|false: enciende/apaga IMyLightingBlock.

THRUST|axis|value: aplica ThrustOverridePercentage a thrusters alineados con la dirección (dot > 0.9).

GYRO|pitch|yaw|roll: aplica overrides a IMyGyro.

Filtra bloques por block.CubeGrid == Me.CubeGrid.

Echo() muestra la acción ejecutada en el terminal del PB.

🧠 Contrato JSON del LLM
System prompt (en Plugin.cs) instruye al modelo a responder solo con un objeto JSON:

json
{"action":"THRUST","axis":"forward","value":0.5}
{"action":"GYRO","pitch":0.0,"yaw":-1.0,"roll":0.0}
{"action":"STOP"}
{"action":"LIGHTS","on":true}
Con few-shot examples (3). Inferencia: ChatML (<|im_start|>system...<|im_end|>...), do_sample: false (greedy), max_length = promptLen + 48, decodifica solo tokens generados (full[promptLen..]).

✅ Estado actual
✅ Pulsar carga el plugin (Enabled Plugins: SeAiController).

✅ Modelo ONNX carga y tokenizer funciona.

✅ Inferencia produce JSON válido ({"action":"THRUST","axis":"forward","value":0.5}).

✅ Juego no crashea tras añadir guards en Update().

⚠️ Pendiente: PB no encontrado: AI_CTRL. FindPb() usa MySession.Static.LocalHumanPlayer.Controller.ControlledEntity (solo funciona sentado en cabina). Hay que cambiarlo a MyEntities.GetEntities() para buscar en todas las mallas, o verificar que el PB se llame exactamente AI_CTRL y esté en la malla pilotada.

🚀 Próximos pasos
Corregir FindPb() (usar MyEntities.GetEntities()).

Verificar que el PB AI_CTRL existe con ese nombre exacto en el mundo.

Probar flujo completo: F9 → JSON → CustomData → script PB → movimiento de nave.

Opcional: recuperar captura de chat (firma de MessageEnteredDel a determinar: probar (string, string, Color) sin ref, o (string, string) con 2 args).

Opcional: mover inferencia a hilo de baja prioridad o temporizador para no bloquear el juego ~3s.

Opcional: subir a Qwen2.5-1.5B-Instruct ONNX si la tasa de JSON válido baja del 90%.
