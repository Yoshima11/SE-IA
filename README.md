# SE-IA — Space Engineers AI Controller

Plugin de cliente para **Space Engineers 1** (cargado con **Pulsar v2.4.3+**) que integra un **LLM local** (`Qwen3-8B-Q4_K_M.gguf`) como copiloto e ingeniero de a bordo para controlar naves, bases, producción, inventario y navegación mediante lenguaje natural en el chat del juego.

La inferencia corre **dentro del proceso del juego** usando **LLamaSharp 0.30.0** con aceleración **Vulkan** (AMD/Intel) o **CUDA 12** (NVIDIA), con modo `/no_think` para respuestas JSON inmediatas. El plugin se comunica con un **Bloque Programable (PB)** llamado `[AI_CTRL]` a través de su `CustomData`.

---

## ✨ Características

- **Control por chat**: escribe `ia <orden>` o `ai <orden>` en el chat del juego.
- **Agente MCP con bucle ReAct**:
  - Inspecciona dinámicamente propiedades de bloques desconocidos/moddeados (`INSPECT_BLOCK`) y contenidos de contenedores (`INSPECT_INVENTORY`) antes de ejecutar una acción.
  - Mantiene memoria conversacional por nave/base (`ia nueva charla` / `ia reset` para reiniciar).
- **Vuelo autónomo y navegación**:
  - **Vuelo planetario (`NAVIGATE`)**: seguimiento de relieve manteniendo altitud de crucero sobre el terreno (500 m por defecto, configurable), anticipación frontal de montañas con cámaras Raycast y parada limpia al llegar.
  - **Navegación a GPS, balizas y antenas**: lee tus marcadores GPS, balizas y señales activas en rango (hasta 50 km), con distancia de parada y velocidad configurables en vuelo (`SET_NAV`).
  - **Maniobras de precisión**: desplazamientos exactos en metros (`MOVE_REL`), nivelación al horizonte (`LEVEL`), aterrizaje controlado con anclaje automático (`LAND`) y acoplamiento automático a conectores en cualquiera de las 6 caras de la nave (`DOCK`).
  - **Física real y seguridad**: calcula el empuje necesario según la masa cargada actual (`PhysicalMass`) y la gravedad, activa escudo anticolisión (cámaras Raycast + sensores) y emite alertas de sobrepeso.
- **Secuencias dinámicas y macros aprendidas**:
  - Ejecuta procedimientos multi-paso con pausas (`WAIT`) y bucles (`repeat`) en tiempo real (`ia cancela secuencia` para abortar).
  - Guarda rutinas personalizadas en disco (`SAVE_SEQUENCE`: *"ia guarda esta secuencia como protocolo de salida"*).
- **Industria e inventario**:
  - Fabricación, desensamblado y limpieza de colas en ensambladores (`PRODUCE`, `DISASSEMBLE`, `CLEAR_QUEUE`).
  - Transferencia de ítems entre contenedores (`MOVE_ITEMS`), guardado automático del traje (`DEPOSIT_ALL`) y extracción al inventario del jugador (`TAKE_ITEMS`).
- **Asesor táctico conversacional (`CHAT`)**:
  - Responde consultas sobre autonomía de baterías, carga útil máxima restante en toneladas, recetas de fabricación, minerales y estado general.
- **Consultas rápidas sin LLM y alertas proactivas**:
  - Respuestas instantáneas sobre gases, inventario, energía y daños (`REPORT_STATUS`, `REPORT_DAMAGE`).
  - Alertas automáticas de batería baja, H₂ bajo, fugas de O₂ y contenedores llenos.
- **Portable**: funciona en Linux AMD (Vulkan), Linux NVIDIA (CUDA), Windows AMD (Vulkan) y Windows NVIDIA (CUDA).

---

## 📋 Requisitos

### Comunes

- **Space Engineers** (Steam, app 244850).
- **Pulsar** v2.4.3 o superior: https://github.com
- **.NET 10 SDK**: https://microsoft.com
- **Python 3.12+** (solo para `setup.py`).
- **Modelo GGUF**: `Qwen3-8B-Q4_K_M.gguf` (~5.0 GB VRAM, recomendado) o `qwen2.5-coder-7b-instruct-q4_k_m.gguf` (~4.7 GB). Ver [Descargar el modelo GGUF](#3-descargar-el-modelo-gguf).

### Linux (Arch)

- `vulkan-radeon` (AMD) o `nvidia-utils` (NVIDIA).
- `vulkan-tools` para verificar con `vulkaninfo --summary`.
- `libglvnd` (necesario para que Mesa Vulkan enumere dispositivos).
- Para NVIDIA con CUDA: `cuda` y `cudnn` (opcional si usas Vulkan en NVIDIA).

### Windows

- **.NET Framework 4.8.1 Developer Pack** (para el target `net48`).
- **.NET 10 SDK**.
- Drivers Vulkan (AMD/Intel) o CUDA 12 (NVIDIA).

---

## 🚀 Despliegue paso a paso

### 1. Clonar el repositorio

```bash
git clone <tu-repo> ~/Programas/SE-IA
cd ~/Programas/SE-IA
Usa el código con precaución.

2. Ejecutar setup.py (solo la primera vez)

bash
python setup.py
Usa el código con precaución.
• Introduce el nombre del plugin en formato CapitalizedWords (por ejemplo SeAiController).
• Deja que auto-detecte la instalación de Space Engineers o introduce la ruta manualmente.
• El script crea Directory.Build.props.user con las rutas Bin64 y Pulsar.
Si setup.py no detecta tu instalación, edita Directory.Build.props.user manualmente:
xml
<Project>
  <PropertyGroup>
    <Bin64>/ruta/a/SpaceEngineers/Bin64</Bin64>
    <Pulsar>/ruta/a/SpaceEngineers/Pulsar</Pulsar>
  </PropertyGroup>
</Project>
Usa el código con precaución.

3. Descargar el modelo GGUF

Crea la carpeta models/gguf/ y descarga Qwen3-8B-Q4_K_M.gguf desde Hugging Face (Qwen/Qwen3-8B-GGUF):
bash
mkdir -p models/gguf
curl -L -C - -o models/gguf/Qwen3-8B-Q4_K_M.gguf \
  "https://huggingface.co"
Usa el código con precaución.
(Si tu GPU tiene poca VRAM (<8 GB), puedes usar qwen2.5-3b-instruct-q4_k_m.gguf (~1.95 GB) o qwen2.5-1.5b-instruct-q4_k_m.gguf (~1 GB)).

4. Compilar el plugin

bash
dotnet build
Usa el código con precaución.
Esto:
1. Restaura los paquetes NuGet (LLamaSharp, LLamaSharp.Backend.Vulkan, LLamaSharp.Backend.Cuda12).
2. Compila el plugin para net10.0 (Linux) o net48;net10.0 (Windows).
3. Copia los binarios, librerías nativas (vulkan/cuda12) y el modelo .gguf a Pulsar/Legacy/Local/SeAiController/.

5. Configurar Steam para lanzar Pulsar

En Steam, clic derecho en Space Engineers → Propiedades → Opciones de lanzamiento:
• Linux (nativo, sin Proton):bash
/mnt/sdc2/SteamLibrary/steamapps/common/SpaceEngineers/Pulsar/Interim.bin %command%
Usa el código con precaución.
• Windows:text
C:\...\SpaceEngineers\Pulsar\Interim.exe %command%
Usa el código con precaución.
Importante: Desactiva Proton en la pestaña Compatibilidad de las propiedades del juego en Linux. Pulsar corre nativo y Proton corrompe el entorno de .NET.

6. Verificar que Pulsar carga el plugin y la GPU

Lanza Space Engineers y revisa Pulsar/Legacy/Local/SeAiController/seai_debug.log:
text
Init ejecutado
Cargando modelo GGUF (Context=8192, Batch=64, FlashAttn=true): .../Qwen3-8B-Q4_K_M.gguf
ggml_vulkan: Found 1 Vulkan devices:
ggml_vulkan: 0 = AMD Radeon RX 9060 XT (RADV GFX1200) ...
load_tensors: offloaded 37/37 layers to GPU
Usa el código con precaución.

7. Crear el Bloque Programable [AI_CTRL]

1. Coloca un Bloque Programable en la nave o base que quieras controlar.
2. Renómbralo exactamente a [AI_CTRL] (con corchetes, sin espacios extra).
3. Abre su editor y pega el contenido completo de ProgramableBlock/script.cs.
4. Pulsa Comprobar código → Aceptar.
Nota: El editor del PB de Space Engineers envuelve automáticamente el código en public class Program : MyGridProgram. Por eso script.cs no incluye using ni public class Program al principio.

🧪 Ejemplos de órdenes en partida


Categoría	Orden en chat	Acción ejecutada
Bloques y luces
	ia enciende el foco y ponlo en rojo	DO TurnOn + SET Color=1,0,0
Secuencias y bucles
	ia extiende el pistón, espera 4 segundos y retráelo, repite 5 veces	DynamicSequence con WAIT y repeat
Macros guardadas
	ia guarda esta secuencia como ciclo de prueba / ia ciclo de prueba	Guarda y ejecuta desde learned_sequences.json
Vuelo planetario
	ia llévame hasta Base Lunar a 80 m/s y 600 metros de altura	NAVIGATE con seguimiento de terreno
Ajuste en vuelo
	ia aumenta a velocidad máxima	SET_NAV speed=100
Maniobras locales
	ia sube 100 metros / ia alinea con el horizonte	MOVE_REL up 100 / LEVEL
Aterrizaje y acople
	ia aterriza aquí / ia aterriza en el conector de la base	LAND / DOCK (6 ejes + anticolisión)
Industria
	ia fabrica 50 placas de acero	PRODUCE SteelPlate 50
Inventario
	ia guarda todo en el contenedor / ia dame 20 placas de acero	DEPOSIT_ALL / TAKE_ITEMS
Asesor táctico
	ia ¿cuántas toneladas más de mineral puedo cargar?	CHAT con telemetría de sustentación
Control de sesión
	ia nueva charla / ia cancela secuencia	Limpia memoria / aborta secuencia activa


📡 Protocolo PB [AI_CTRL]

• Comandos enviados a Me.CustomData (separados por ;):
	• Bloques: INVOKE, INVOKE_ID, SET_PROP, SET_PROP_ID, GET_PROP, GET_PROP_ID, LIST_PROPS, LIST_PROPS_ID, ACTIVATE, ACTIVATE_ID, LIGHTS
	• Industria e inventario: PRODUCE, DISASSEMBLE, CLEAR_QUEUE, MOVE
	• Vuelo y navegación: NAVIGATE, SET_NAV, MOVE_REL, THRUST, GYRO, LEVEL, LAND, DOCK, STOP
• Respuestas devueltas por el PB: RES|OK|...;WARN|...;ERR|...;

🐛 Troubleshooting

• El modelo carga en CPU en lugar de GPU: verifica vulkaninfo --summary | grep -A5 "Devices" y confirma que runtimes/linux-x64/native/vulkan/ contiene libllama.so y libggml-vulkan.so.
• El PB no responde: comprueba que el Bloque Programable se llama exactamente [AI_CTRL], está compilado sin errores, en la misma malla o a menos de 200 m, y que la propiedad Propiedad/Ownership pertenece a ti o a tu facción.
• Para mejorar aún más la precisión en vuelo/secuencias: usa Qwen3-8B-Q4_K_M.gguf (~5 GB VRAM) o Qwen2.5-Coder-14B-Instruct-Q4_K_M.gguf (~9 GB VRAM).

📦 Portabilidad

El plugin es autocontenido: lleva sus librerías nativas Vulkan/CUDA y el modelo GGUF en su propia carpeta. Para llevarlo a otra PC con Linux o Windows, copia el repositorio, ajusta Directory.Build.props.user con las rutas locales y ejecuta dotnet build.

📄 Licencia

Ver LICENSE.
