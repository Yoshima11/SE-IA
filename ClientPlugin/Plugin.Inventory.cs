using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using Sandbox.ModAPI.Ingame;
using VRage.Game;
using VRage.Game.ModAPI.Ingame;

namespace ClientPlugin
{
    public partial class Plugin
    {
        private static readonly Dictionary<string, string[]> ItemSynonyms = new()
        {
            // ============================================================
            // HERRAMIENTAS DE MANO (Niveles 1 a 4)
            // ============================================================
            ["WelderItem"]  = new[] { "soldador", "soldadores", "welder" },
            ["Welder2Item"] = new[] { "soldador mejorado", "welder 2", "welder2" },
            ["Welder3Item"] = new[] { "soldador avanzado", "welder 3", "welder3" },
            ["Welder4Item"] = new[] { "soldador elite", "soldador élite", "welder 4", "welder4" },

            ["AngleGrinderItem"]  = new[] { "amoladora", "amoladoras", "radial", "esmeril", "grinder" },
            ["AngleGrinder2Item"] = new[] { "amoladora mejorada", "grinder 2", "grinder2" },
            ["AngleGrinder3Item"] = new[] { "amoladora avanzada", "grinder 3", "grinder3" },
            ["AngleGrinder4Item"] = new[] { "amoladora elite", "amoladora élite", "grinder 4", "grinder4" },

            ["HandDrillItem"]  = new[] { "taladro", "taladros", "taladro de mano", "perforadora", "drill" },
            ["HandDrill2Item"] = new[] { "taladro mejorado", "drill 2", "drill2" },
            ["HandDrill3Item"] = new[] { "taladro avanzado", "drill 3", "drill3" },
            ["HandDrill4Item"] = new[] { "taladro elite", "taladro élite", "drill 4", "drill4" },

            // ============================================================
            // ARMAS PERSONALES (Pistolas, Rifles, Lanzacohetes)
            // ============================================================
            ["SemiAutoPistolItem"]  = new[] { "pistola", "pistolas", "pistola semiautomatica", "pistol" },
            ["FullAutoPistolItem"]  = new[] { "pistola automatica", "pistola automática", "subfusil", "fullautopistol" },
            ["ElitePistolItem"]     = new[] { "pistola elite", "pistola élite", "elitepistol" },

            ["AutomaticRifleItem"]          = new[] { "rifle", "rifles", "fusil", "rifle automatico", "automaticrifle" },
            ["PreciseAutomaticRifleItem"]   = new[] { "rifle preciso", "fusil preciso", "preciserifle" },
            ["RapidFireAutomaticRifleItem"] = new[] { "rifle rapido", "rifle rápido", "fusil rapido", "rapidfire" },
            ["UltimateAutomaticRifleItem"]  = new[] { "rifle elite", "rifle élite", "francotirador", "sniper", "ultimaterifle" },

            ["BasicHandHeldLauncherItem"]    = new[] { "lanzacohetes", "bazuca", "rocketlauncher", "handheldlauncher" },
            ["AdvancedHandHeldLauncherItem"] = new[] { "lanzacohetes avanzado", "lanzacohetes elite", "lanzacohetes élite" },

            // ============================================================
            // CARGADORES DE ARMAS PERSONALES
            // ============================================================
            ["SemiAutoPistolMagazine"]        = new[] { "cargador pistola", "municion pistola", "balas pistola" },
            ["FullAutoPistolMagazine"]        = new[] { "cargador pistola automatica", "municion pistola automatica" },
            ["ElitePistolMagazine"]           = new[] { "cargador pistola elite", "municion pistola elite" },
            ["AutomaticRifleGun_Mag_20rd"]    = new[] { "cargador rifle", "municion rifle", "balas rifle" },
            ["PreciseAutomaticRifleGun_Mag_5rd"]   = new[] { "cargador rifle preciso", "municion rifle preciso" },
            ["RapidFireAutomaticRifleGun_Mag_50rd"] = new[] { "cargador rifle rapido", "municion rifle rapido" },
            ["UltimateAutomaticRifleGun_Mag_30rd"]  = new[] { "cargador rifle elite", "municion rifle elite" },

            // ============================================================
            // BOMBONAS Y CONSUMIBLES
            // ============================================================
            ["OxygenBottle"]   = new[] { "bombona de oxigeno", "bombona de oxígeno", "botella de oxigeno", "botella de oxígeno", "oxygenbottle" },
            ["HydrogenBottle"] = new[] { "bombona de hidrogeno", "bombona de hidrógeno", "botella de hidrogeno", "botella de hidrógeno", "hydrogenbottle" },
            ["Datapad"]        = new[] { "datapad", "tableta", "libreta" },
            // ============================================================
            // COMPONENTES
            // ============================================================
            ["SteelPlate"] = new[] { "placa", "placas", "acero", "steelplate", "placa de acero" },
            ["Construction"] = new[] { "componente", "componentes", "construccion", "construcción", "construction" },
            ["InteriorPlate"] = new[] { "placa", "placas", "interior", "placa interior" },
            ["MetalGrid"] = new[] { "rejilla", "rejillas", "metal", "grid", "rejilla metalica", "rejilla metálica" },
            ["LargeTube"] = new[] { "tubo", "tubos", "grande", "tubo grande", "tubo de acero grande", "tubos de acero grandes", "largetube" },
            ["SmallTube"] = new[] { "tubo", "tubos", "pequeño", "tubo pequeño", "tubo de acero", "tubo de acero pequeño", "smalltube" },
            ["Motor"] = new[] { "motor", "motores" },
            ["Display"] = new[] { "pantalla", "pantallas", "display", "monitor" },
            ["Computer"] = new[] { "computadora", "computadoras", "ordenador", "computer" },
            ["SolarCell"] = new[] { "celula", "célula", "celulas", "células", "solar", "panel solar" },
            ["PowerCell"] = new[] { "celula", "célula", "celulas", "células", "energia", "energía", "powercell" },
            ["RadioCommunicationComponent"] = new[] { "componente", "componentes", "radio", "comunicacion", "comunicación" },
            ["DetectorComponent"] = new[] { "componente", "componentes", "detector" },
            ["Explosives"] = new[] { "explosivo", "explosivos", "explosives" },
            ["MedicalComponent"] = new[] { "medico", "médico", "medicos", "médicos", "medical" },
            ["Reactor"] = new[] { "reactor", "reactores" },
            ["Thrust"] = new[] { "propulsor", "propulsores", "thrust" },
            ["GravityGeneratorComponent"] = new[] { "componente", "componentes", "gravedad", "gravity" },
            ["PrototechComponent"] = new[] { "componente", "componentes", "prototech" },
            ["Sabiroid"] = new[] { "sabiroid" },

            // ============================================================
            // MUNICIÓN
            // ============================================================
            ["GatlingAmmo"] = new[] { "municion", "munición", "municiones", "balas", "gatling", "ammo" },
            ["Missile200mm"] = new[] { "municion", "munición", "municiones", "misil", "misiles", "cohete", "cohetes", "missile" },
            ["Rocket200mm"] = new[] { "municion", "munición", "municiones", "cohete", "cohetes", "rocket" },
            ["AutocannonAmmo"] = new[] { "municion", "munición", "municiones", "autocannon", "cañon", "cañón" },
            ["ArtilleryAmmo"] = new[] { "municion", "munición", "municiones", "artilleria", "artillería", "artillery" },
            ["RailgunAmmo"] = new[] { "municion", "munición", "municiones", "railgun", "rieles" },
            ["LargeGatlingAmmo"] = new[] { "municion", "munición", "municiones", "gatling", "grande" },
            ["SmallGatlingAmmo"] = new[] { "municion", "munición", "municiones", "gatling", "pequeño" },

            // ============================================================
            // MINERALES
            // ============================================================
            ["IronOre"] = new[] { "hierro", "mineral", "minerales", "iron", "ironore" },
            ["CobaltOre"] = new[] { "cobalto", "mineral", "minerales", "cobalt", "cobaltore" },
            ["GoldOre"] = new[] { "oro", "mineral", "minerales", "gold", "goldore" },
            ["SilverOre"] = new[] { "plata", "mineral", "minerales", "silver", "silverore" },
            ["NickelOre"] = new[] { "niquel", "níquel", "mineral", "minerales", "nickel", "nickelore" },
            ["PlatinumOre"] = new[] { "platino", "mineral", "minerales", "platinum", "platinumore" },
            ["SiliconOre"] = new[] { "silicio", "mineral", "minerales", "silicon", "siliconore" },
            ["StoneOre"] = new[] { "piedra", "mineral", "minerales", "stone", "stoneore" },
            ["Ice"] = new[] { "hielo", "ice" },
            ["UraniumOre"] = new[] { "uranio", "mineral", "minerales", "uranium", "uraniumore" },

            // ============================================================
            // LINGOTES
            // ============================================================
            ["Iron"] = new[] { "hierro", "lingote", "lingotes", "iron", "ironingot" },
            ["Cobalt"] = new[] { "cobalto", "lingote", "lingotes", "cobalt", "cobaltingot" },
            ["Gold"] = new[] { "oro", "lingote", "lingotes", "gold", "goldingot" },
            ["Silver"] = new[] { "plata", "lingote", "lingotes", "silver", "silveringot" },
            ["Nickel"] = new[] { "niquel", "níquel", "lingote", "lingotes", "nickel", "nickelingot" },
            ["Platinum"] = new[] { "platino", "lingote", "lingotes", "platinum", "platinumingot" },
            ["Silicon"] = new[] { "silicio", "lingote", "lingotes", "silicon", "siliconingot" },
            ["Magnesium"] = new[] { "magnesio", "lingote", "lingotes", "magnesium", "magnesiumingot" },
            ["Uranium"] = new[] { "uranio", "lingote", "lingotes", "uranium", "uraniumingot" },

            // ============================================================
            // HERRAMIENTAS
            // ============================================================
            ["WelderItem"] = new[] { "soldador", "soldar", "herramienta", "welder" },
            ["Welder2Item"] = new[] { "soldador", "soldar", "herramienta", "welder" },
            ["Welder3Item"] = new[] { "soldador", "soldar", "herramienta", "welder" },
            ["Welder4Item"] = new[] { "soldador", "soldar", "herramienta", "welder" },
            ["AngleGrinderItem"] = new[] { "amoladora", "esmeril", "herramienta", "grinder" },
            ["AngleGrinder2Item"] = new[] { "amoladora", "esmeril", "herramienta", "grinder" },
            ["AngleGrinder3Item"] = new[] { "amoladora", "esmeril", "herramienta", "grinder" },
            ["AngleGrinder4Item"] = new[] { "amoladora", "esmeril", "herramienta", "grinder" },
            ["HandDrillItem"] = new[] { "taladro", "perforadora", "herramienta", "drill" },
            ["HandDrill2Item"] = new[] { "taladro", "perforadora", "herramienta", "drill" },
            ["HandDrill3Item"] = new[] { "taladro", "perforadora", "herramienta", "drill" },
            ["HandDrill4Item"] = new[] { "taladro", "perforadora", "herramienta", "drill" },
            ["CubePlacerItem"] = new[] { "bloque", "bloques", "constructor", "cube", "placer" },
            ["CutterItem"] = new[] { "cortador", "cortar", "cutter" },
            ["PackageItem"] = new[] { "paquete", "paquetes", "package" },

            // ============================================================
            // ARMAS
            // ============================================================
            ["AutomaticRifleItem"] = new[] { "rifle", "gatling", "arma", "fusil", "automatic" },
            ["PreciseAutomaticRifleItem"] = new[] { "rifle", "preciso", "arma", "fusil", "precise" },
            ["UltimateAutomaticRifleItem"] = new[] { "rifle", "francotirador", "sniper", "arma", "fusil", "ultimate" },
            ["RocketLauncherItem"] = new[] { "lanzacohetes", "cohetes", "arma", "rocket", "launcher" },
            ["BasicHandheldLauncherItem"] = new[] { "lanzagranadas", "granadas", "arma", "launcher", "grenade" },
            ["AdvancedHandheldLauncherItem"] = new[] { "lanzagranadas", "granadas", "arma", "launcher", "advanced" },
            ["EliteHandheldLauncherItem"] = new[] { "lanzagranadas", "granadas", "arma", "launcher", "elite" },

            // ============================================================
            // BOMBONAS
            // ============================================================
            ["HydrogenBottle"] = new[] { "bombona", "botella", "hidrogeno", "hidrógeno", "h2", "gas", "bottle" },
            ["OxygenBottle"] = new[] { "bombona", "botella", "oxigeno", "oxígeno", "o2", "gas", "bottle" },

            // ============================================================
            // HERRAMIENTAS DE MANO / OTROS
            // ============================================================
            ["AutomaticRifleGunItem"] = new[] { "rifle", "arma" },
            ["PreciseAutomaticRifleGunItem"] = new[] { "rifle", "arma" },
            ["UltimateAutomaticRifleGunItem"] = new[] { "rifle", "arma" },
            ["RocketLauncherGunItem"] = new[] { "lanzacohetes", "arma" },
            ["BasicHandheldLauncherGunItem"] = new[] { "lanzagranadas", "arma" },
            ["AdvancedHandheldLauncherGunItem"] = new[] { "lanzagranadas", "arma" },
            ["EliteHandheldLauncherGunItem"] = new[] { "lanzagranadas", "arma" },
            ["WelderGunItem"] = new[] { "soldador", "herramienta" },
            ["AngleGrinderGunItem"] = new[] { "amoladora", "herramienta" },
            ["HandDrillGunItem"] = new[] { "taladro", "herramienta" },
            ["CubePlacerGunItem"] = new[] { "constructor", "bloques" },

            // ============================================================
            // MATERIALES ESPECIALES
            // ============================================================
            ["Clang"] = new[] { "clang" },
            ["Prototech"] = new[] { "prototech" },
        };

        private readonly Dictionary<long, (DateTime ts, Dictionary<string, ItemAggregate> agg)> _inventoryCache = new();
        private static readonly TimeSpan InventoryCacheTtl = TimeSpan.FromSeconds(5);

        private class ItemAggregate
        {
            public string DisplayName;
            public string TypeId;
            public string SubtypeId;
            public double TotalAmount;
            public List<(string containerName, double amount)> PerContainer = new();
        }

        private string TryAnswerLocalQuery(string order, MyCubeGrid grid)
        {
            if (grid == null || string.IsNullOrWhiteSpace(order)) return null;

            var gas = TryAnswerGasQuery(order, grid);
            if (gas != null) return gas;

            var inv = TryAnswerInventoryQuery(order, grid);
            if (inv != null) return inv;

            return null;
        }

        private string TryAnswerGasQuery(string order, MyCubeGrid grid)
        {
            var lower = order.ToLowerInvariant();
            bool asksH2 = lower.Contains("hidrogeno") || lower.Contains("hidrógeno") || lower.Contains("h2");
            bool asksO2 = lower.Contains("oxigeno") || lower.Contains("oxígeno") || lower.Contains("o2");
            if (!asksH2 && !asksO2) return null;

            if (!IsQuestion(lower)) return null;

            bool mentionsItem = lower.Contains("bombona") || lower.Contains("botella") ||
                                lower.Contains("item") || lower.Contains("ítem");
            if (mentionsItem) return null;

            double cur = 0, cap = 0;
            var tanks = new List<string>();
            foreach (var b in GetConstructBlocks(grid))
            {
                if (b is IMyGasTank tank)
                {
                    string sub = "";
                    try { sub = b.BlockDefinition.Id.SubtypeName ?? ""; } catch { }
                    bool isH2 = sub.IndexOf("Hydrogen", StringComparison.OrdinalIgnoreCase) >= 0;
                    bool isO2 = sub.IndexOf("Oxygen", StringComparison.OrdinalIgnoreCase) >= 0;
                    if ((asksH2 && isH2) || (asksO2 && isO2))
                    {
                        cur += tank.Capacity * tank.FilledRatio;
                        cap += tank.Capacity;
                        var tb = b as IMyTerminalBlock;
                        string name = string.IsNullOrEmpty(tb?.CustomName) ? "Tanque" : tb.CustomName;
                        tanks.Add($"{name}: {(tank.FilledRatio * 100f):0}%");
                    }
                }
            }
            if (cap == 0) return null;
            double pct = (cur / cap) * 100.0;
            string gas = asksH2 ? "Hidrógeno" : "Oxígeno";
            string detail = tanks.Count > 0
                ? " (" + string.Join(", ", tanks.Take(3)) + (tanks.Count > 3 ? "..." : "") + ")"
                : "";
            return $"{gas}: {pct:0}% de capacidad total{detail}";
        }

        private static bool IsInventoryQuestion(string order)
        {
            var lower = RemoveAccents((order ?? "").ToLowerInvariant());

            // No interceptar órdenes de fabricación/construcción ni preguntas sobre reglas/recetas/catálogo del juego
            if (lower.Contains("fabri") || lower.Contains("constru") || lower.Contains("encola") ||
                lower.Contains("del juego") || lower.Contains("en el juego") ||
                lower.Contains("existen") || lower.Contains("receta") ||
                lower.Contains("materiales lleva") || lower.Contains("cuesta hacer") ||
                lower.Contains("necesito para") || lower.Contains("hace falta para"))
                return false;

            return IsQuestion(lower);
        }

        private string TryAnswerInventoryQuery(string order, MyCubeGrid grid)
        {
            if (!IsInventoryQuestion(order)) return null;

            var terms = ExtractInventorySearchTerms(order);
            if (terms.Count == 0) return null;

            var agg = GetInventoryAggregate(grid);
            var matches = new List<(ItemAggregate item, int score)>();

            foreach (var kv in agg)
            {
                int score = ScoreItemMatch(kv.Value, terms);
                if (score > 0) matches.Add((kv.Value, score));
            }

            if (matches.Count == 0)
            {
                // Si el usuario preguntó por un ítem reconocido del juego pero hay 0 en la nave, confirmarlo en lugar de dejar que el LLM alucine
                string matchedKnownItem = null;
                foreach (var kv in ItemSynonyms)
                {
                    var keyNorm = NormalizeForMatch(kv.Key);
                    foreach (var term in terms)
                    {
                        var t = NormalizeForMatch(term);
                        if (keyNorm == t || kv.Value.Any(syn => NormalizeForMatch(syn) == t))
                        {
                            matchedKnownItem = kv.Key;
                            break;
                        }
                    }
                    if (matchedKnownItem != null) break;
                }

                if (matchedKnownItem != null)
                    return $"No hay {matchedKnownItem} en los inventarios de la nave ni en tu traje (0).";

                return null;
            }

            matches.Sort((a, b) => b.score.CompareTo(a.score));
            var top = matches.Take(3).ToList();

            var sb = new StringBuilder();
            if (top.Count == 1)
            {
                var it = top[0].item;
                sb.Append($"{it.DisplayName}: {FormatAmount(it.TotalAmount)}");
                if (it.PerContainer.Count > 1)
                {
                    var topContainers = it.PerContainer.OrderByDescending(c => c.amount).Take(3);
                    sb.Append(" (");
                    sb.Append(string.Join(", ", topContainers.Select(c => $"{c.containerName}: {FormatAmount(c.amount)}")));
                    if (it.PerContainer.Count > 3) sb.Append($", +{it.PerContainer.Count - 3} más");
                    sb.Append(")");
                }
            }
            else
            {
                sb.Append("Encontré varios ítems: ");
                sb.Append(string.Join("; ", top.Select(t => $"{t.item.DisplayName}: {FormatAmount(t.item.TotalAmount)}")));
            }
            return sb.ToString();
        }

        private static bool IsQuestion(string lower)
        {
            return lower.Contains("cuanto") || lower.Contains("cuánto") ||
                   lower.Contains("cuanta") || lower.Contains("cuánta") ||
                   lower.Contains("cuantos") || lower.Contains("cuántos") ||
                   lower.Contains("cuantas") || lower.Contains("cuántas") ||
                   lower.Contains("hay") || lower.Contains("queda") || lower.Contains("quedan") ||
                   lower.Contains("tenemos") || lower.Contains("tiene") || lower.Contains("tienen") ||
                   lower.Contains("que ") || lower.Contains("qué ") ||
                   lower.Contains("cual") || lower.Contains("cuál");
        }

        private static List<string> ExtractInventorySearchTerms(string order)
        {
            var terms = new List<string>();
            var lower = RemoveAccents(order.ToLowerInvariant());
            var tokens = lower.Split(new[] { ' ', ',', '.', '?', '¿', '!', '¡', ':', ';', '"', '\'' }, StringSplitOptions.RemoveEmptyEntries);

            var stopWords = new HashSet<string>
            {
                "cuanto", "cuanta", "cuantos", "cuantas", "hay", "queda", "quedan",
                "tenemos", "tiene", "tienen", "que", "cual", "en", "el", "la", "los",
                "las", "un", "una", "de", "del", "y", "o", "a", "por", "para", "con",
                "sin", "mi", "mis", "tu", "tus", "su", "sus", "nuestra", "nuestro",
                "inventario", "contenedor", "cargo", "bodega", "almacen", "nave", "base",
            };

            foreach (var tok in tokens)
            {
                if (tok.Length < 3) continue;
                if (stopWords.Contains(tok)) continue;
                terms.Add(tok);
            }
            return terms;
        }

        private static string NormalizeForMatch(string s)
        {
            return RemoveAccents((s ?? "").ToLowerInvariant());
        }

        private static int ScoreItemMatch(ItemAggregate item, List<string> terms)
        {
            int score = 0;
            var displayLower = NormalizeForMatch(item.DisplayName);
            var subLower = NormalizeForMatch(item.SubtypeId);

            foreach (var term in terms)
            {
                var t = NormalizeForMatch(term);
                if (displayLower == t) score += 100;
                else if (displayLower.Contains(t)) score += 50;
                if (subLower == t) score += 80;
                else if (subLower.Contains(t)) score += 30;
            }

            foreach (var kv in ItemSynonyms)
            {
                if (!subLower.Contains(kv.Key.ToLowerInvariant())) continue;
                foreach (var syn in kv.Value)
                {
                    var s = NormalizeForMatch(syn);
                    foreach (var term in terms)
                    {
                        if (NormalizeForMatch(term) == s) score += 70;
                        else if (NormalizeForMatch(term).Contains(s)) score += 40;
                    }
                }
            }

            return score;
        }

        private static string FormatAmount(double amount)
        {
            if (amount >= 1000) return $"{amount:0}";
            if (amount >= 1) return $"{amount:0.##}";
            return $"{amount:0.###}";
        }

        private Dictionary<string, ItemAggregate> GetInventoryAggregate(MyCubeGrid grid)
        {
            var key = grid.EntityId;
            var now = DateTime.UtcNow;
            if (_inventoryCache.TryGetValue(key, out var cached) && (now - cached.ts) < InventoryCacheTtl)
                return cached.agg;

            var agg = BuildInventoryAggregate(grid);
            _inventoryCache[key] = (now, agg);
            return agg;
        }

        private void AddPlayerInventory(Dictionary<string, ItemAggregate> agg)
        {
            try
            {
                var player = MySession.Static?.LocalHumanPlayer;
                var character = player?.Character;
                if (character == null) return;

                var inventory = character.GetInventory();
                if (inventory == null) return;

                AddInventoryToAggregate(inventory, "Jugador", agg);
            }
            catch { }
        }

        private void AddInventoryToAggregate(IMyInventory inv, string containerName, Dictionary<string, ItemAggregate> agg)
        {
            if (inv == null) return;

            for (int i = 0; i < inv.ItemCount; i++)
            {
                var item = inv.GetItemAt(i);
                if (item == null) continue;

                var type = item.Value.Type;
                string typeId = type.TypeId.ToString();
                string subtypeId = type.SubtypeId.ToString();
                string display = subtypeId;

                string key = $"{typeId}/{subtypeId}";
                if (!agg.TryGetValue(key, out var entry))
                {
                    entry = new ItemAggregate
                    {
                        DisplayName = display,
                        TypeId = typeId,
                        SubtypeId = subtypeId,
                    };
                    agg[key] = entry;
                }

                double amt = (double)item.Value.Amount;
                entry.TotalAmount += amt;

                var existing = entry.PerContainer.FindIndex(c => c.containerName == containerName);
                if (existing >= 0)
                    entry.PerContainer[existing] = (containerName, entry.PerContainer[existing].amount + amt);
                else
                    entry.PerContainer.Add((containerName, amt));
            }
        }

        private Dictionary<string, ItemAggregate> BuildInventoryAggregate(MyCubeGrid grid)
        {
            var agg = new Dictionary<string, ItemAggregate>(StringComparer.OrdinalIgnoreCase);

            foreach (var b in GetConstructBlocks(grid))
            {
                if (!b.HasInventory) continue;

                var tb = b as IMyTerminalBlock;
                string containerName = !string.IsNullOrEmpty(tb?.CustomName)
                    ? tb.CustomName
                    : (b.BlockDefinition.Id.SubtypeName ?? "Bloque");

                for (int invIdx = 0; invIdx < b.InventoryCount; invIdx++)
                {
                    var inv = b.GetInventory(invIdx);
                    AddInventoryToAggregate(inv, containerName, agg);
                }
            }

            AddPlayerInventory(agg);
            return agg;
        }

        private static readonly Dictionary<string, string> BlueprintAliases = new(StringComparer.OrdinalIgnoreCase)
        {

            // Herramientas de mano
            ["Welder"]          = "Position0090_Welder",
            ["WelderItem"]      = "Position0090_Welder",
            ["Welder2Item"]     = "Position0100_Welder2",
            ["Welder3Item"]     = "Position0110_Welder3",
            ["Welder4Item"]     = "Position0120_Welder4",

            ["AngleGrinder"]      = "Position0050_AngleGrinder",
            ["AngleGrinderItem"]  = "Position0050_AngleGrinder",
            ["AngleGrinder2Item"] = "Position0060_AngleGrinder2",
            ["AngleGrinder3Item"] = "Position0070_AngleGrinder3",
            ["AngleGrinder4Item"] = "Position0080_AngleGrinder4",

            ["HandDrill"]      = "Position0010_HandDrill",
            ["HandDrillItem"]  = "Position0010_HandDrill",
            ["HandDrill2Item"] = "Position0020_HandDrill2",
            ["HandDrill3Item"] = "Position0030_HandDrill3",
            ["HandDrill4Item"] = "Position0040_HandDrill4",

            // Armas personales
            ["Pistol"]             = "Position0010_SemiAutoPistol",
            ["SemiAutoPistol"]     = "Position0010_SemiAutoPistol",
            ["SemiAutoPistolItem"] = "Position0010_SemiAutoPistol",
            ["FullAutoPistol"]     = "Position0020_FullAutoPistol",
            ["FullAutoPistolItem"] = "Position0020_FullAutoPistol",
            ["ElitePistol"]        = "Position0030_ElitePistol",
            ["ElitePistolItem"]    = "Position0030_ElitePistol",

            ["Rifle"]                        = "Position0040_AutomaticRifle",
            ["AutomaticRifle"]               = "Position0040_AutomaticRifle",
            ["AutomaticRifleItem"]           = "Position0040_AutomaticRifle",
            ["PreciseAutomaticRifle"]        = "Position0050_PreciseAutomaticRifle",
            ["PreciseAutomaticRifleItem"]    = "Position0050_PreciseAutomaticRifle",
            ["RapidFireAutomaticRifle"]      = "Position0060_RapidFireAutomaticRifle",
            ["RapidFireAutomaticRifleItem"]  = "Position0060_RapidFireAutomaticRifle",
            ["UltimateAutomaticRifle"]       = "Position0070_UltimateAutomaticRifle",
            ["UltimateAutomaticRifleItem"]   = "Position0070_UltimateAutomaticRifle",

            ["RocketLauncher"]               = "Position0080_RocketLauncher",
            ["BasicHandHeldLauncherItem"]    = "Position0080_RocketLauncher",
            ["AdvancedHandHeldLauncherItem"] = "Position0090_AdvancedHandHeldLauncher",

            // Cargadores de armas personales
            ["SemiAutoPistolMagazine"]              = "Position0010_SemiAutoPistolMagazine",
            ["FullAutoPistolMagazine"]              = "Position0020_FullAutoPistolMagazine",
            ["ElitePistolMagazine"]                 = "Position0030_ElitePistolMagazine",
            ["AutomaticRifleGun_Mag_20rd"]          = "Position0040_AutomaticRifleGun_Mag_20rd",
            ["PreciseAutomaticRifleGun_Mag_5rd"]    = "Position0050_PreciseAutomaticRifleGun_Mag_5rd",
            ["RapidFireAutomaticRifleGun_Mag_50rd"] = "Position0060_RapidFireAutomaticRifleGun_Mag_50rd",
            ["UltimateAutomaticRifleGun_Mag_30rd"]  = "Position0070_UltimateAutomaticRifleGun_Mag_30rd",

            // Bombonas y consumibles
            ["OxygenBottle"]   = "Position0010_OxygenBottle",
            ["HydrogenBottle"] = "Position0020_HydrogenBottle",
            ["Datapad"]        = "Position0040_Datapad",
            // Componentes
            ["SteelPlate"] = "SteelPlate",
            ["Construction"] = "ConstructionComponent",
            ["ConstructionComponent"] = "ConstructionComponent",
            ["InteriorPlate"] = "InteriorPlate",
            ["MetalGrid"] = "MetalGrid",
            ["LargeTube"] = "LargeTube",
            ["SteelPipeLarge"] = "LargeTube",
            ["LargeSteelPipe"] = "LargeTube",
            ["SmallTube"] = "SmallTube",
            ["SteelPipe"] = "SmallTube",
            ["SteelTube"] = "SmallTube",
            ["Motor"] = "MotorComponent",
            ["MotorComponent"] = "MotorComponent",
            ["Display"] = "Display",
            ["Computer"] = "ComputerComponent",
            ["ComputerComponent"] = "ComputerComponent",
            ["SolarCell"] = "SolarCell",
            ["PowerCell"] = "PowerCell",
            ["RadioCommunicationComponent"] = "RadioCommunication",
            ["RadioCommunication"] = "RadioCommunication",
            ["DetectorComponent"] = "Detector",
            ["Detector"] = "Detector",
            ["Explosives"] = "ExplosivesComponent",
            ["ExplosivesComponent"] = "ExplosivesComponent",
            ["MedicalComponent"] = "MedicalComponent",
            ["Reactor"] = "ReactorComponent",
            ["ReactorComponent"] = "ReactorComponent",
            ["Thrust"] = "ThrustComponent",
            ["ThrustComponent"] = "ThrustComponent",
            ["GravityGeneratorComponent"] = "GravityGenerator",
            ["GravityGenerator"] = "GravityGenerator",

            // Munición
            ["GatlingAmmo"] = "NATO_25x184mmMagazine",
            ["Missile200mm"] = "Missile200mm",
            ["AutocannonAmmo"] = "AutocannonClip",
            ["ArtilleryAmmo"] = "LargeCalibreAmmo",
            ["RailgunAmmo"] = "LargeRailgunAmmo",

            // Bombonas (Blueprints oficiales con prefijo Position)
            ["OxygenBottle"] = "Position0010_OxygenBottle",
            ["HydrogenBottle"] = "Position0020_HydrogenBottle",

            // Armas personales
            ["Pistol"] = "Position0010_SemiAutoPistol",
            ["SemiAutoPistol"] = "Position0010_SemiAutoPistol",
            ["FullAutoPistol"] = "Position0020_FullAutoPistol",
            ["ElitePistol"] = "Position0030_ElitePistol",
            ["AutomaticRifle"] = "Position0040_AutomaticRifle",
            ["AutomaticRifleItem"] = "Position0040_AutomaticRifle",
            ["PreciseAutomaticRifle"] = "Position0050_PreciseAutomaticRifle",
            ["PreciseAutomaticRifleItem"] = "Position0050_PreciseAutomaticRifle",
            ["RapidFireAutomaticRifle"] = "Position0060_RapidFireAutomaticRifle",
            ["UltimateAutomaticRifle"] = "Position0070_UltimateAutomaticRifle",
            ["UltimateAutomaticRifleItem"] = "Position0070_UltimateAutomaticRifle",
            ["RocketLauncher"] = "Position0080_RocketLauncher",
            ["RocketLauncherItem"] = "Position0080_RocketLauncher",

            // Herramientas de mano
            ["Welder"] = "Position0090_Welder",
            ["WelderItem"] = "Position0090_Welder",
            ["Welder2Item"] = "Position0100_Welder2",
            ["Welder3Item"] = "Position0110_Welder3",
            ["Welder4Item"] = "Position0120_Welder4",
            ["AngleGrinder"] = "Position0050_AngleGrinder",
            ["AngleGrinderItem"] = "Position0050_AngleGrinder",
            ["AngleGrinder2Item"] = "Position0060_AngleGrinder2",
            ["AngleGrinder3Item"] = "Position0070_AngleGrinder3",
            ["AngleGrinder4Item"] = "Position0080_AngleGrinder4",
            ["HandDrill"] = "Position0010_HandDrill",
            ["HandDrillItem"] = "Position0010_HandDrill",
            ["HandDrill2Item"] = "Position0020_HandDrill2",
            ["HandDrill3Item"] = "Position0030_HandDrill3",
            ["HandDrill4Item"] = "Position0040_HandDrill4",
        };

        private static string ResolveItemSubtype(string rawItem)
        {
            if (string.IsNullOrWhiteSpace(rawItem)) return "ALL";
            string clean = RemoveAccents(rawItem.Trim().ToLowerInvariant());
            if (clean == "todo" || clean == "todos" || clean == "all") return "ALL";

            foreach (var kv in ItemSynonyms)
            {
                if (kv.Key.Equals(rawItem.Trim(), StringComparison.OrdinalIgnoreCase))
                    return kv.Key;
                foreach (var syn in kv.Value)
                {
                    if (RemoveAccents(syn.ToLowerInvariant()) == clean)
                        return kv.Key;
                }
            }
            return rawItem.Trim();
        }

        private static string ResolveBlueprintSubtype(string rawItem)
        {
            string sub = ResolveItemSubtype(rawItem);
            return BlueprintAliases.TryGetValue(sub, out var bp) ? bp : sub;
        }

        private static readonly string LearnedBlueprintsPath =
            System.IO.Path.Combine(PluginDir, "learned_blueprints.json");

        private static Dictionary<string, string> _learnedBlueprints;
        private static List<(string subtypeId, string displayName, string searchText)> _allGameBlueprints;

        private static Dictionary<string, string> GetLearnedBlueprints()
        {
            if (_learnedBlueprints != null) return _learnedBlueprints;
            _learnedBlueprints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (System.IO.File.Exists(LearnedBlueprintsPath))
                {
                    foreach (var line in System.IO.File.ReadAllLines(LearnedBlueprintsPath))
                    {
                        var sep = line.IndexOf('=');
                        if (sep > 0)
                        {
                            var k = line.Substring(0, sep).Trim();
                            var v = line.Substring(sep + 1).Trim();
                            if (!string.IsNullOrEmpty(k) && !string.IsNullOrEmpty(v))
                                _learnedBlueprints[k] = v;
                        }
                    }
                }
            }
            catch { }
            return _learnedBlueprints;
        }

        private static void LearnBlueprintMapping(string userPhrase, string blueprintSubtype)
        {
            if (string.IsNullOrWhiteSpace(userPhrase) || string.IsNullOrWhiteSpace(blueprintSubtype)) return;
            string key = NormalizeForMatch(userPhrase);
            if (key.Length < 3) return;

            var learned = GetLearnedBlueprints();
            if (learned.TryGetValue(key, out var existing) && existing == blueprintSubtype) return;

            learned[key] = blueprintSubtype;
            try
            {
                var lines = learned.Select(kv => $"{kv.Key}={kv.Value}");
                System.IO.File.WriteAllLines(LearnedBlueprintsPath, lines);
                Dbg($"[learn] Aprendido blueprint: '{key}' -> '{blueprintSubtype}'");
            }
            catch { }
        }

        private static List<(string subtypeId, string displayName, string searchText)> GetAllAssemblerBlueprints()
        {
            if (_allGameBlueprints != null && _allGameBlueprints.Count > 0)
                return _allGameBlueprints;

            _allGameBlueprints = new List<(string, string, string)>();
            try
            {
                var defs = Sandbox.Definitions.MyDefinitionManager.Static?.GetBlueprintDefinitions();
                if (defs != null)
                {
                    foreach (var bp in defs)
                    {
                        if (bp == null || !bp.Public) continue;
                        string sub = bp.Id.SubtypeName ?? "";
                        if (string.IsNullOrEmpty(sub)) continue;
                        // Filtrar solo blueprints fabricables por ensambladores (componentes, herramientas, armas, munición, botellas)
                        if (bp.Results == null || bp.Results.Length == 0) continue;
                        string resType = bp.Results[0].Id.TypeId.ToString();
                        if (resType.Contains("Ingot") || resType.Contains("Ore")) continue;

                        string disp = bp.DisplayNameText ?? sub;
                        string search = NormalizeForMatch($"{sub} {disp}");
                        _allGameBlueprints.Add((sub, disp, search));
                    }
                }
            }
            catch (Exception ex) { Dbg("ERROR GetAllAssemblerBlueprints: " + ex.Message); }
            return _allGameBlueprints;
        }

        private static (string exactBlueprint, List<(string subtypeId, string displayName)> suggestions) FindBestBlueprintCandidates(string rawQuery)
        {
            string cleanQuery = NormalizeForMatch(rawQuery);
            if (string.IsNullOrWhiteSpace(cleanQuery))
                return (null, new List<(string, string)>());

            // 1. Revisar memoria aprendida primero
            var learned = GetLearnedBlueprints();
            if (learned.TryGetValue(cleanQuery, out var learnedBp))
                return (learnedBp, new List<(string, string)>());

            // 2. Revisar alias conocidos
            string sub = ResolveItemSubtype(rawQuery);
            if (BlueprintAliases.TryGetValue(sub, out var knownBp))
                return (knownBp, new List<(string, string)>());

            // 3. Buscar dinámicamente entre todos los blueprints cargados en Space Engineers (vanilla + mods)
            var allBps = GetAllAssemblerBlueprints();
            var tokens = cleanQuery.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                                   .Where(t => t.Length >= 3)
                                   .ToList();

            var scored = new List<(int score, string subtypeId, string displayName)>();
            foreach (var (subtypeId, displayName, searchText) in allBps)
            {
                if (subtypeId.Equals(rawQuery.Trim(), StringComparison.OrdinalIgnoreCase))
                    return (subtypeId, new List<(string, string)>());

                int score = 0;
                if (searchText.Contains(cleanQuery)) score += 80;
                foreach (var tok in tokens)
                {
                    if (searchText.Contains(tok)) score += 35;
                    else if (Levenshtein(tok, NormalizeForMatch(displayName)) <= 2) score += 25;
                }
                if (score > 0)
                    scored.Add((score, subtypeId, displayName));
            }

            scored.Sort((a, b) => b.score.CompareTo(a.score));

            // Si el mejor candidato tiene ventaja clara, usarlo y aprenderlo
            if (scored.Count == 1 && scored[0].score >= 70)
                return (scored[0].subtypeId, new List<(string, string)>());

            if (scored.Count > 1 && scored[0].score >= 80 && scored[0].score - scored[1].score >= 35)
                return (scored[0].subtypeId, new List<(string, string)>());

            // Si hay varios candidatos parecidos, devolver el top 4 para ofrecerlos al capitán
            var topSuggestions = scored.Take(4).Select(s => (s.subtypeId, s.displayName)).ToList();
            return (null, topSuggestions);
        }

        private static string BuildGameCatalogSummary(string query)
        {
            try
            {
                var defMgr = Sandbox.Definitions.MyDefinitionManager.Static;
                if (defMgr == null) return "";

                string q = NormalizeForMatch(query ?? "");

                // 1. Consulta de receta / ingredientes de fabricación
                bool asksRecipe = q.Contains("receta") || q.Contains("materiales lleva") ||
                                  q.Contains("cuesta hacer") || q.Contains("necesito para") ||
                                  q.Contains("hace falta para") || q.Contains("ingredientes");

                if (asksRecipe)
                {
                    var bpDefs = defMgr.GetBlueprintDefinitions();
                    var tokens = ExtractInventorySearchTerms(query);
                    var recipeMatches = new List<string>();

                    foreach (var bp in bpDefs)
                    {
                        if (bp == null || !bp.Public || bp.Prerequisites == null || bp.Prerequisites.Length == 0) continue;
                        string sub = bp.Id.SubtypeName ?? "";
                        string disp = bp.DisplayNameText ?? sub;
                        string norm = NormalizeForMatch($"{sub} {disp}");

                        bool hit = tokens.Any(t => norm.Contains(NormalizeForMatch(t))) ||
                                   ItemSynonyms.Any(kv => norm.Contains(NormalizeForMatch(kv.Key)) &&
                                                          kv.Value.Any(syn => tokens.Contains(NormalizeForMatch(syn))));
                        if (!hit) continue;

                        var reqs = bp.Prerequisites.Select(r => $"{(double)r.Amount:0.##}x {r.Id.SubtypeName}({r.Id.TypeId.ToString().Replace("MyObjectBuilder_", "")})");
                        recipeMatches.Add($"{disp} ({sub}) requiere: {string.Join(", ", reqs)}");
                        if (recipeMatches.Count >= 5) break;
                    }

                    if (recipeMatches.Count > 0)
                        return "Recetas reales del juego: " + string.Join(" | ", recipeMatches);
                }

                // 2. Consulta de catálogo por categoría (minerales, lingotes, componentes, munición, herramientas)
                bool filterOres   = q.Contains("mineral") || q.Contains("mena") || q.Contains("ore");
                bool filterIngots = q.Contains("lingote") || q.Contains("ingot");
                bool filterComps  = q.Contains("componente") || q.Contains("component");
                bool filterAmmo   = q.Contains("municion") || q.Contains("bala") || q.Contains("ammo");
                bool filterTools  = q.Contains("herramienta") || q.Contains("arma") || q.Contains("tool") || q.Contains("weapon");

                if (!filterOres && !filterIngots && !filterComps && !filterAmmo && !filterTools)
                    return "";

                var defs = defMgr.GetPhysicalItemDefinitions();
                var items = new List<string>();
                foreach (var d in defs)
                {
                    if (d == null || !d.Public) continue;
                    string typeId = d.Id.TypeId.ToString();
                    string subId  = d.Id.SubtypeName ?? "";
                    string disp   = d.DisplayNameText ?? subId;

                    bool match =
                        (filterOres   && typeId.EndsWith("Ore")) ||
                        (filterIngots && typeId.EndsWith("Ingot")) ||
                        (filterComps  && typeId.EndsWith("Component")) ||
                        (filterAmmo   && typeId.EndsWith("AmmoMagazine")) ||
                        (filterTools  && (typeId.EndsWith("PhysicalGunObject") || typeId.EndsWith("OxygenContainerObject") || typeId.EndsWith("GasContainerObject")));

                    if (match)
                        items.Add($"{disp} ({subId})");
                }

                if (items.Count == 0) return "";
                return "Catálogo real del juego (definiciones activas): " + string.Join(", ", items.Distinct().Take(40));
            }
            catch { return ""; }
        }
    }
}
