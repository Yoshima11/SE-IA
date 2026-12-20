# SE-IA — Space Engineers AI Controller

Plugin de cliente para **Space Engineers 1** que integra un **LLM local** (`qwen2.5-3b-instruct-q4_k_m.gguf`) para controlar naves, bases y bloques mediante órdenes en lenguaje natural escritas en el chat del juego.

La inferencia corre **dentro del proceso del juego** usando **LLamaSharp 0.30.0** con aceleración **Vulkan** (AMD/Intel) o **CUDA 12** (NVIDIA). El plugin se comunica con un **Bloque Programable (PB)** llamado `[AI_CTRL]` a través de su `CustomData`.

## ✨ Características

- **Control por chat**: escribe `ai <orden>` o `ia <orden>` en el chat del juego.
- **Pipeline Router → Planner → Executor → PB**:
  - **Router** determinista para preguntas de gas e inventario (sin LLM).
  - **Planner** con LLM que devuelve un array JSON de acciones.
  - **Executor** que valida contra la API del juego y envía comandos al PB.
  - **PB** que ejecuta las acciones sobre los bloques de la malla.
- **Soporte multi-bloque**: luces, thrusters, giros, pistones, rotores, puertas, conectores, trenes de aterrizaje, baterías, reactores, paneles solares, tanques de gas, temporizadores, torretas, taladros, soldadores, amoladoras.
- **Órdenes compuestas**: "enciende las luces y pon los propulsores al máximo".
- **Preguntas deterministas**: "¿cuánta batería queda?", "¿cuánto hidrógeno hay?", "¿cuántas placas de acero tengo?".
- **Alertas proactivas**: batería baja, H2 bajo, fuga de O2, contenedor lleno.
- **Reportes**: "estado de la nave", "bloques dañados o incompletos".
- **Portable**: funciona en Linux AMD (Vulkan), Linux NVIDIA (CUDA), Windows AMD (Vulkan) y Windows NVIDIA (CUDA).

## 📋 Requisitos

### Comunes

- **Space Engineers** (Steam, app 244850).
- **Pulsar** v2.4.3 o superior: https://github.com/SpaceGT/Pulsar
- **.NET 10 SDK**: https://dotnet.microsoft.com/en-us/download/dotnet/10.0
- **Python 3.12+** (solo para `setup.py`).
- **Modelo GGUF**: `qwen2.5-3b-instruct-q4_k_m.gguf` (~1.95 GB). Ver [Descarga del modelo](#descarga-del-modelo).

### Linux (Arch)

- `vulkan-radeon` (AMD) o `nvidia-utils` (NVIDIA).
- `vulkan-tools` para verificar con `vulkaninfo --summary`.
- `libglvnd` (necesario para que Mesa Vulkan enumere dispositivos).
- Para NVIDIA con CUDA: `cuda` y `cudnn` (opcional si usas Vulkan en NVIDIA).

### Windows

- **.NET Framework 4.8.1 Developer Pack** (para el target `net48`).
- **.NET 10 SDK**.
- Drivers Vulkan (AMD/Intel) o CUDA 12 (NVIDIA).

## 🚀 Despliegue paso a paso

### 1. Clonar el repositorio

```bash
git clone <tu-repo> ~/Programas/SE-IA
cd ~/Programas/SE-IA
2. Ejecutar setup.py (solo la primera vez)
bash
python setup.py
```

Introduce el nombre del plugin en formato CapitalizedWords (por ejemplo SeAiController).

Deja que auto-detecte la instalación de Space Engineers o introduce la ruta manualmente.

El script crea Directory.Build.props.user con las rutas Bin64 y Pulsar.

Si setup.py no detecta tu instalación, edita Directory.Build.props.user manualmente:

xml
<Project>
  <PropertyGroup>
    <Bin64>/ruta/a/SpaceEngineers/Bin64</Bin64>
    <Pulsar>/ruta/a/SpaceEngineers/Pulsar</Pulsar>
  </PropertyGroup>
</Project>
3. Descargar el modelo GGUF
Crea la carpeta models/gguf/ y descarga el modelo:

bash
mkdir -p models/gguf
cd models/gguf
Descarga qwen2.5-3b-instruct-q4_k_m.gguf desde Hugging Face (repo Qwen/Qwen2.5-3B-Instruct-GGUF):

bash
# Opción A: con huggingface_hub (recomendado)
python -m venv .venv-hf
source .venv-hf/bin/activate
pip install -U "huggingface_hub[cli]"
hf download Qwen/Qwen2.5-3B-Instruct-GGUF qwen2.5-3b-instruct-q4_k_m.gguf --local-dir .
deactivate
cd ../..
bash
# Opción B: con curl
curl -L -C - -o models/gguf/qwen2.5-3b-instruct-q4_k_m.gguf \
  https://huggingface.co/Qwen/Qwen2.5-3B-Instruct-GGUF/resolve/main/qwen2.5-3b-instruct-q4_k_m.gguf
El modelo ocupa ~1.95 GB. Si tu GPU tiene poca VRAM (<8 GB), considera qwen2.5-1.5b-instruct-q4_k_m.gguf (~1 GB) o qwen2.5-0.5b-instruct-q4_k_m.gguf (~400 MB).

Nota: el download_models.sh del repo descarga el modelo ONNX de Qwen2.5-1.5B (legacy, no usado por la versión actual con LLamaSharp). Para el GGUF, usa los comandos de arriba o actualiza el script.

4. Compilar el plugin
bash
dotnet build
Esto:

Restaura los paquetes NuGet (LLamaSharp, LLamaSharp.Backend.Vulkan, LLamaSharp.Backend.Cuda12).

Compila el plugin para net10.0 (Linux) o net48;net10.0 (Windows).

Ejecuta el target DeployPlugin que copia al Pulsar/Legacy/Local/SeAiController/:

plugin.dll, plugin.pdb, plugin.xml

LLamaSharp*.dll

runtimes/linux-x64/native/vulkan/*.so

runtimes/linux-x64/native/cuda12/*.so

runtimes/win-x64/native/vulkan/*.dll

runtimes/win-x64/native/cuda12/*.dll

models/gguf/*.gguf

5. Configurar Steam para lanzar Pulsar
En Steam, clic derecho en Space Engineers → Propiedades → Opciones de lanzamiento:

Linux (nativo, sin Proton):

bash
/mnt/sdc2/SteamLibrary/steamapps/common/SpaceEngineers/Pulsar/Interim.bin %command%
Ajusta la ruta a tu instalación. En Windows sería C:\...\SpaceEngineers\Pulsar\Interim.exe %command%.

Importante: desactiva Proton en la pestaña Compatibilidad de las propiedades del juego. Pulsar en Linux corre nativo y Proton corrompe el entorno de .NET.

Nota: el launch_pulsar.sh del repo incluía LD_LIBRARY_PATH=/usr/local/lib/llama-vulkan como workaround de la época ONNX. Con la portabilización actual (librerías en runtimes/linux-x64/native/vulkan/ del plugin), ese workaround ya no es necesario. Puedes lanzar Pulsar directamente con la opción de lanzamiento de arriba o simplificar el script.

6. Verificar que Pulsar carga el plugin
Lanza Space Engineers. Revisa el log de Pulsar:

bash
tail -n 30 /mnt/sdc2/.../SpaceEngineers/Pulsar/Legacy/info.log
Busca:

text
Enabled Plugins: SeAiController
Initializing 3 plugins
Y revisa el log del plugin:

bash
cat /mnt/sdc2/.../SpaceEngineers/Pulsar/Legacy/Local/SeAiController/seai_debug.log
Busca:

text
Init ejecutado
Cargando modelo GGUF con LLamaSharp (Vulkan/CUDA)...
ggml_vulkan: Found 1 Vulkan devices:
ggml_vulkan: 0 = AMD Radeon RX 9060 XT (RADV GFX1200) ...
llama_model_load_from_file_impl: using device Vulkan0 ...
load_tensors: offloaded 37/37 layers to GPU
Modelo GGUF y contexto cargados.
Si ves Device[0]: Intel CPU en lugar de tu GPU, revisa la sección Troubleshooting.

7. Crear el Bloque Programable [AI_CTRL]
En el juego:

Coloca un Bloque Programable en la nave o base que quieras controlar.

Renómbralo exactamente a [AI_CTRL] (con corchetes, sin espacios extra).

Abre su editor y pega el script de ProgramableBlock/script.cs.

Pulsa Recompilar. No debe haber errores.

Cierra el editor.

El PB debe estar en la misma malla que los bloques que quieres controlar. El script filtra por block.CubeGrid == Me.CubeGrid.

Importante: el editor del PB de Space Engineers envuelve automáticamente el código en public class Program : MyGridProgram. Por eso el script no debe incluir using ni public class Program al principio. Empieza directamente con private string _last = "";.

8. Probar el pipeline
En el chat del juego, escribe:

text
ai enciende el foco
ai apaga todas las luces
ai pon el foco en rojo
ai cuánta batería queda?
ai estado de la nave
Revisa seai_debug.log para ver:

text
Orden: "enciende el foco" @(auto)
[planner] [{"action":"INVOKE","block":"Foco Principal","method":"TurnOn"}]
Enviado (1) a 'Base': INVOKE|Foco Principal|TurnOn
RES recibido: RES|OK|Foco Principal: encendido;
Y en el chat del juego deberías ver:

text
SeAI: Afirmativo, capitán. Foco Principal: encendido. Sistemas en línea.
🔧 Script del PB [AI_CTRL]
El script completo está en ProgramableBlock/script.cs. Los puntos clave:

Comandos soportados: STOP, LIGHTS, THRUST, GYRO, ACTIVATE, INVOKE, SET_PROP, GET_PROP, LIST_PROPS.

InvokeOnSingleBlock: switch para métodos específicos (StartCountdown, Connect, OpenDoor, Extend, Attach, Lock, TurnOn, etc.) + fallback block.GetActionWithName(method) + block.ApplyAction(method).

SetPropertyOnSingleBlock: TrySetInterfaceProperty (interfaces específicas: luces, thrusters, pistones, rotores, puertas, conectores, trenes, tanques, baterías) + fallback genérico block.GetProperty(propId).

HandleGetProperty: TryGetInterfaceProperty + fallback GetProperty.

Rotor: Angle se aplica con rotor.RotateToAngle(dir, Math.Abs(a), 5f) (firma MyRotationDirection, float, float). Torque y BrakingTorque se asignan directamente.

Puerta: GET_PROP de Open usa DoorStatus.Open || DoorStatus.Opening en lugar de door.Open (obsoleto).

🧪 Pruebas
Pruebas con el juego
Usa los prompts de la sección Probar el pipeline y revisa seai_debug.log.

Pruebas de propiedades y métodos
Orden	Comando esperado	Respuesta esperada
ai enciende el foco	INVOKE|Foco Principal|TurnOn	OK|Foco Principal: encendido
ai pon el foco en rojo	SET_PROP|Foco Principal|Color|color|1,0,0	OK|Foco Principal.Color = 1,0,0
ai sube la intensidad del foco a 6	SET_PROP|Foco Principal|Intensity|float|6	OK|Foco Principal.Intensity = 6
ai pon la velocidad de los pistones en 5	SET_PROP|Pistón|Velocity|float|5	OK|Pistón.Velocity = 5
ai extiende los pistones	INVOKE|Pistón|Extend	OK|Pistón: extendiendo
ai bloquea el rotor	SET_PROP|Rotor|RotorLock|bool|true	OK|Rotor.RotorLock = True
ai gira el rotor a 90 grados	SET_PROP|Rotor|Angle|float|90	OK|Rotor.RotateToAngle = 90
ai abre la puerta	INVOKE|Puerta|OpenDoor	OK|Puerta: puerta abierta
ai conecta el conector	INVOKE|Conector|Connect	OK|Conector: conectado
ai bloquea el tren de aterrizaje	INVOKE|Tren|Lock	OK|Tren: tren bloqueado
ai pon la batería en recarga	SET_PROP|Battery|ChargeMode|enum|Recharge	OK|Battery.ChargeMode = Recharge
ai cuánta batería queda?	(determinista)	Battery: 87.3/100.0 MWh (87%)
ai cuánto hidrógeno hay?	(determinista)	Hidrógeno: 62% de capacidad total
ai cuántas placas de acero tengo?	(determinista)	SteelPlate: 1500 (Contenedor A: 1000, Contenedor B: 500)
ai estado de la nave	REPORT_STATUS	Baterías: 87% ... Potencia: 0.50/1.00 MW ...
🐛 Troubleshooting
El modelo carga en CPU en lugar de GPU
Verifica Vulkan en el sistema:

bash
vulkaninfo --summary | grep -A5 "Devices"
Debes ver tu GPU (AMD Radeon, NVIDIA, etc.). Si no aparece, instala libglvnd, vulkan-radeon (AMD) o nvidia-utils (NVIDIA), y vulkan-tools.

Verifica que las librerías de NuGet se copiaron al plugin:

bash
ls /mnt/sdc2/.../Pulsar/Legacy/Local/SeAiController/runtimes/linux-x64/native/vulkan/
Debes ver libllama.so, libggml-vulkan.so, libggml-base.so, libggml-cpu.so, libggml.so.

Verifica que libllama.so tiene Vulkan compilado:

bash
strings .../vulkan/libllama.so | grep -i vulkan | head
Si no aparece nada, estás usando una libllama.so sin Vulkan (por ejemplo, la de /usr/local/lib/llama-vulkan/ si la copiaste de una versión antigua).

Activa el log callback en Plugin.Inference.cs:

csharp
NativeLibraryConfig.All
    .WithSearchDirectory(libDir)
    .WithLibrary(libName, llamaPath)
    .WithLogCallback((level, message) =>
    {
        if (level >= LLamaLogLevel.Info)
            Dbg($"[llama {level}] {message.TrimEnd('\n')}");
    });
Busca ggml_vulkan: Found 1 Vulkan devices en el log.

El plugin no carga en Pulsar
Revisa Pulsar/Legacy/info.log buscando Enabled Plugins: SeAiController y errores de compilación.

Si ves CS0234: 'ML' does not exist, falta <NuGetReferences> en SeAiController.xml.

Si ves InvalidOperationException: There is an error in XML document, el XML tiene un esquema incorrecto. Debe empezar con <PluginData xmlns:xsd=... xmlns:xsi=... xsi:type="GitHubPlugin">.

Si ves errores de versión de LLamaSharp, verifica que SeAiController.xml pide 0.30.0 (no 0.21.0).

El PB no responde
Verifica que el PB se llama exactamente [AI_CTRL] (con corchetes).

Verifica que el PB está en la misma malla que estás pilotando o a menos de 200 m.

Revisa el Echo del PB en su terminal. Debe mostrar OK: ... o ERR: ....

Revisa seai_debug.log buscando Enviado (N) a '...': ... y RES recibido: ....

El LLM genera JSON inválido
Baja el modelo a uno más pequeño (qwen2.5-1.5b-instruct-q4_k_m.gguf o qwen2.5-0.5b-instruct-q4_k_m.gguf).

Revisa [planner] en seai_debug.log para ver el JSON generado.

Ajusta el prompt del Planner en Plugin.Planner.cs con más ejemplos few-shot.

📦 Portabilidad
El plugin es autocontenido: lleva sus librerías nativas Vulkan/CUDA y el modelo GGUF en su propia carpeta. Para portarlo a otra PC:

Copia el repo (o solo ClientPlugin/, ProgramableBlock/script.cs, models/gguf/*.gguf, SeAiController.xml, Directory.Build.props.user con las rutas de la nueva PC).

dotnet build en la nueva PC. El target DeployPlugin copia todo al Pulsar/Legacy/Local/SeAiController/ de la nueva PC.

Lanza el juego. El plugin encontrará el modelo y las librerías en su propia carpeta, sin necesidad de /usr/local/lib/llama-vulkan/ ni sudo.

Windows
El mismo dotnet build (con TargetFrameworks que incluye net48 y net10.0) despliega plugin.dll, las .dll de Vulkan/CUDA y el modelo. El plugin usa win-x64 en lugar de linux-x64 automáticamente. Requiere .NET Framework 4.8.1 Developer Pack y .NET 10 SDK.

NVIDIA
El paquete LLamaSharp.Backend.Cuda12 añade ~200 MB al deploy (los .dll de CUDA). LLamaSharp elige CUDA sobre Vulkan si detecta una GPU NVIDIA con CUDA disponible. Si solo quieres Vulkan (AMD/Intel), puedes quitar ese paquete del .csproj y el bloque Cuda* del target DeployPlugin.

🗺️ Roadmap
□ Producción: PRODUCE (ensamblador/refinería) con MyDefinitionId.
□ Inventario: MOVE_ITEMS con IMyInventory.TransferItemTo.
□ Narrator integrado en el flujo para respuestas más variadas.
□ Auto-detección de GPU para elegir CUDA o Vulkan explícitamente.
□ Configuración de modelo/ruta desde el diálogo de configuración del plugin (usar Config.cs).
□ Pruebas en Windows y NVIDIA.
□ Limpiar restos ONNX (native/, native_rocm/, models/qwen2.5-1.5b/, models/qwen2.5-3b/).
□ Actualizar download_models.sh para el GGUF o eliminarlo.
□ Alinear SeAiController.xml a LLamaSharp 0.30.0 + Cuda12.
□ Corregir namespace de SettingsGenerator.cs a ClientPlugin.
📄 Licencia
Ver LICENSE.

🐛 Reportar bugs
Abre un issue en GitHub con:

Versión de Space Engineers y Pulsar.

SO y GPU (vulkaninfo --summary o nvidia-smi).

Contenido de seai_debug.log (últimas 100 líneas).

Contenido de Pulsar/Legacy/info.log (últimas 50 líneas).

Orden exacta que escribiste en el chat.

text

### 📌 Resumen de cambios en la documentación

| Sección | Cambio |
|---|---|
| Objetivo | Actualizado a LLamaSharp + GGUF + Vulkan/CUDA |
| Arquitectura | Pipeline Router → Planner → Executor → PB con `TryAnswerLocalQuery`, `BuildBlocksList`, `SendBatchToPb` |
| Componentes | Añadidos `Plugin.Inventory.cs`, `Plugin.Alerts.cs`, `Plugin.Narrator.cs`; descrito `Plugin.Inference.cs` con LLamaSharp |
| Entorno | Añadida GPU AMD RX 9060 XT, Vulkan, modelo GGUF 3B |
| Estructura | Incluye `ProgramableBlock/script.cs`, `models/gguf/`, `download_models.sh`, `launch_pulsar.sh` |
| Archivos modificados | Tabla actualizada con todos los archivos del `tree` |
| Script del PB | Descripción del enfoque híbrido (interfaces + fallback) y correcciones de rotor/puerta |
| Estado actual | GPU funcionando, PB respondiendo; pendientes listados |
| README | Paso a paso completo: clonar, `setup.py`, descargar GGUF, `dotnet build`, opciones de Steam, verificar Pulsar, crear PB, probar |
| Troubleshooting | Añadido caso de `SeAiController.xml` con versión incorrecta de LLamaSharp |
| Portabilidad | Sección con Linux/Windows/NVIDIA |
| Roadmap | Añadidos pendientes de limpieza ONNX, `download_models.sh`, `SeAiController.xml`, `SettingsGenerator.cs` |

### 🔧 Correcciones que debes hacer en el repo

1. **`SeAiController.xml`**: cambiar `LLamaSharp` y `LLamaSharp.Backend.Vulkan` a `0.30.0`, y añadir `LLamaSharp.Backend.Cuda12` 0.30.0.
2. **`SettingsGenerator.cs`**: cambiar `namespace SeAiController` a `namespace ClientPlugin` o borrar el archivo.
3. **Borrar** `ClientPlugin/native/`, `ClientPlugin/native_rocm/`, `models/qwen2.5-1.5b/`, `models/qwen2.5-3b/` (restos ONNX).
4. **Actualizar o eliminar `download_models.sh`**: descarga el ONNX 1.5B, no el GGUF. O lo actualizas para el GGUF o lo eliminas y documentas la descarga manual en el README.
5. **Simplificar `launch_pulsar.sh`**: quitar `LD_LIBRARY_PATH=/usr/local/lib/llama-vulkan` (ya no es necesario).
6. **Añadir `info.log` a `.gitignore`** (es un log de Pulsar, no debería versionarse).
