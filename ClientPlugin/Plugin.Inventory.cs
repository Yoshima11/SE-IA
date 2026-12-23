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
            // COMPONENTES
            // ============================================================
            ["SteelPlate"] = new[] { "placa", "placas", "acero", "steelplate", "placa de acero" },
            ["Construction"] = new[] { "componente", "componentes", "construccion", "construcción", "construction" },
            ["InteriorPlate"] = new[] { "placa", "placas", "interior", "placa interior" },
            ["MetalGrid"] = new[] { "rejilla", "rejillas", "metal", "grid", "rejilla metalica", "rejilla metálica" },
            ["LargeTube"] = new[] { "tubo", "tubos", "grande", "tubo grande" },
            ["SmallTube"] = new[] { "tubo", "tubos", "pequeño", "tubo pequeño" },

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

        private string TryAnswerInventoryQuery(string order, MyCubeGrid grid)
        {
            if (!IsInventoryQuestion(order)) return null;

            var terms = ExtractInventorySearchTerms(order);
            if (terms.Count == 0) return null;

            var agg = GetInventoryAggregate(grid);
            if (agg.Count == 0) return null;

            var matches = new List<(ItemAggregate item, int score)>();
            foreach (var kv in agg)
            {
                int score = ScoreItemMatch(kv.Value, terms);
                if (score > 0) matches.Add((kv.Value, score));
            }
            if (matches.Count == 0) return null;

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

        private static bool IsInventoryQuestion(string order)
        {
            return IsQuestion(order.ToLowerInvariant());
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
            ["GatlingAmmo"] = "NATO_25x184mmMagazine",
            ["Missile200mm"] = "Missile200mm",
            ["AutocannonAmmo"] = "AutocannonClip",
            ["ArtilleryAmmo"] = "LargeCalibreAmmo",
            ["RailgunAmmo"] = "LargeRailgunAmmo",
            ["HydrogenBottle"] = "HydrogenBottle",
            ["OxygenBottle"] = "OxygenBottle",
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
    }
}
