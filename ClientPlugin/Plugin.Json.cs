using System;
using System.Collections.Generic;

namespace ClientPlugin
{
    public partial class Plugin
    {
        private static List<string> ParseMultipleJsons(string response)
        {
            var results = new List<string>();
            if (string.IsNullOrEmpty(response)) return results;

            int depth = 0, start = -1;
            bool inString = false, escapeNext = false;
            for (int i = 0; i < response.Length; i++)
            {
                char c = response[i];
                if (escapeNext) { escapeNext = false; continue; }
                if (c == '\\' && inString) { escapeNext = true; continue; }
                if (c == '"') { inString = !inString; continue; }
                if (inString) continue;

                if (c == '{') { if (depth == 0) start = i; depth++; }
                else if (c == '}') { depth--; if (depth == 0 && start >= 0) { results.Add(response.Substring(start, i - start + 1)); start = -1; } }
            }
            return results;
        }

        private static string GetBatchKey(string simple)
        {
            var parts = simple.Split('|');
            if (parts.Length < 2) return simple;
            switch (parts[0])
            {
                case "INVOKE": return parts.Length >= 3 ? $"INVOKE|{parts[2]}" : "INVOKE";
                case "SET_PROP": return parts.Length >= 2 ? $"SET_PROP|{parts[1]}" : "SET_PROP";
                case "THRUST": return parts.Length >= 3 ? $"THRUST|{parts[1]}|{parts[2]}" : "THRUST";
                case "GYRO": return parts.Length >= 4 ? $"GYRO|{parts[1]}|{parts[2]}|{parts[3]}" : "GYRO";
                case "LIGHTS": return parts.Length >= 2 ? $"LIGHTS|{parts[1]}" : "LIGHTS";
                case "STOP":
                case "ACTIVATE":
                case "GET_PROP":
                case "LIST_PROPS":
                    return parts[0];
                default: return parts[0];
            }
        }

        private static string GetAction(string json)
        {
            var idx = json.IndexOf("\"action\"", StringComparison.Ordinal);
            if (idx < 0) return null;
            var colon = json.IndexOf(':', idx);
            if (colon < 0) return null;
            int start = colon + 1;
            while (start < json.Length && json[start] == ' ') start++;
            if (start >= json.Length || json[start] != '"') return null;
            start++;
            int end = json.IndexOf('"', start);
            return end > start ? json.Substring(start, end - start) : null;
        }

        private static string NormalizePropertyName(string prop)
        {
            var p = (prop ?? "").ToLowerInvariant().Trim();

            if (p == "name" || p == "nombre" || p == "rename" || p == "renombrar" ||
                p == "customname" || p == "cambiarnombre" || p == "cambiar nombre")
                return "Name";

            // ============================================================
            // Propiedades compartidas de IMyTerminalBlock (TODOS los bloques)
            // ============================================================
            if (p == "showonhud" || p == "showhud" || p == "hud" || p == "show" ||
                p == "mostrarhud" || p == "mostrar en hud" || p == "visible" ||
                p == "mostrar hud" || p == "en hud" || p == "show_on_hud")
                return "ShowOnHUD";

            if (p == "showinterminal" || p == "showterminal" || p == "terminal" ||
                p == "mostrar terminal" || p == "mostrar en terminal" ||
                p == "show_in_terminal")
                return "ShowInTerminal";

            if (p == "showininventory" || p == "showinventory" || p == "inventory" ||
                p == "mostrar inventario" || p == "mostrar en inventario" ||
                p == "show_in_inventory")
                return "ShowInInventory";

            if (p == "showintoolbarconfig" || p == "showtoolbarconfig" || p == "toolbar" ||
                p == "mostrar barra" || p == "mostrar en barra" ||
                p == "show_in_toolbar_config")
                return "ShowInToolbarConfig";

            // ============================================================
            // Propiedades compartidas de IMyFunctionalBlock (casi todos)
            // ============================================================
            if (p == "on" || p == "off" || p == "enabled" || p == "power" || p == "active" ||
                p == "state" || p == "is on" || p == "is enabled" || p == "onoff" ||
                p == "encendido" || p == "apagado" || p == "encender" || p == "apagar")
                return "OnOff";

            // ============================================================
            // Luces (IMyLightingBlock / IMyReflectorLight)
            // ============================================================
            if (p == "intensity" || p == "brightness" || p == "luminosity" ||
                p == "lightintensity" || p == "brillo" || p == "intensidad")
                return "Intensity";

            if (p == "color" || p == "colour" || p == "lightcolor" || p == "colour" ||
                p == "colorluz" || p == "colorluz")
                return "Color";

            if (p == "falloff" || p == "lightfalloff" || p == "caida" || p == "caída")
                return "Falloff";

            // Radio / distancia de alumbrado
            if (p == "radius" || p == "range" || p == "volume" || p == "distance" ||
                p == "lightradius" || p == "lightrange" || p == "reach" ||
                p == "alcance" || p == "distancia" || p == "alumbrado" ||
                p == "luzalcance" || p == "radio" || p == "radio de luz")
                return "Radius";

            // Parpadeo: intervalo (incluye nombres con espacios y typo del juego)
            if (p == "delay" || p == "blink" || p == "blinkinterval" || p == "blinkintervalseconds" ||
                p == "flash" || p == "flashinterval" || p == "parpadeo" || p == "intermitente" ||
                p == "blinkdelay" || p == "interval" || p == "intervalo" ||
                p == "blink interval" || p == "blinkintervalseconds" ||
                p == "intervalo de parpadeo" || p == "frecuencia")
                return "BlinkIntervalSeconds";

            // Parpadeo: longitud (fracción del intervalo encendida, incluye typo "Lenght")
            if (p == "blinklength" || p == "blink_length" || p == "blinkduration" ||
                p == "flashlength" || p == "flashduration" || p == "onfraction" ||
                p == "dutcycle" || p == "dutycycle" ||
                p == "blink lenght" || p == "blink length" || p == "blinklenght" ||
                p == "duracion" || p == "duración")
                return "BlinkLength";

            // Parpadeo: desfase
            if (p == "blinkoffset" || p == "blink_offset" || p == "flashoffset" ||
                p == "phase" || p == "desfase" || p == "blink offset" ||
                p == "offset" || p == "fase")
                return "BlinkOffset";

            // ============================================================
            // fontsize
            // ============================================================

            if (p == "fontsize" || p == "tamañofuente" || p == "tamaño de fuente" ||
                p == "tamaño fuente" || p == "font size")
                return "FontSize";

            if (p == "fontcolor" || p == "colorfuente" || p == "color de fuente" ||
                p == "color texto" || p == "font color")
                return "FontColor";

            if (p == "font" || p == "fuente" || p == "tipofuente" || p == "tipo de fuente")
                return "Font";

            if (p == "textpaddingslider" || p == "padding" || p == "relleno" ||
                p == "margen" || p == "text padding")
                return "TextPaddingSlider";

            if (p == "scriptforegroundcolor" || p == "colorprimerplano" ||
                p == "color de primer plano" || p == "foreground")
                return "ScriptForegroundColor";

            if (p == "scriptbackgroundcolor" || p == "colorfondo" ||
                p == "color de fondo" || p == "background")
                return "ScriptBackgroundColor";

            if (p == "content" || p == "contenido" || p == "tipo de contenido")
                return "Content";

            if (p == "changeintervalslider" || p == "intervalo de cambio" ||
                p == "intervalo de imagen" || p == "change interval")
                return "ChangeIntervalSlider";

            // ============================================================
            // Batería (IMyBatteryBlock)
            // ============================================================
            if (p == "charge" || p == "storedpower" || p == "currentstoredpower" ||
                p == "battery" || p == "energy" || p == "energia" || p == "energía" ||
                p == "powerstored" || p == "carga" || p == "almacenada")
                return "CurrentStoredPower";

            if (p == "chargemode" || p == "mode" || p == "batterymode" ||
                p == "modo" || p == "modo de carga" || p == "charge mode")
                return "ChargeMode";

            if (p == "maxstoredpower" || p == "maxpower" || p == "capacidad")
                return "MaxStoredPower";

            if (p == "chargeinput" || p == "input" || p == "entrada")
                return "CurrentInput";

            if (p == "chargeoutput" || p == "output" || p == "salida")
                return "CurrentOutput";

            // ============================================================
            // Propulsor (IMyThrust)
            // ============================================================
            if (p == "thrust" || p == "thrustoverride" || p == "thrustoverridepercentage" ||
                p == "override" || p == "thrustpower" || p == "empuje" ||
                p == "potencia" || p == "potencia de empuje")
                return "ThrustOverridePercentage";

            // ============================================================
            // Giroscopio (IMyGyro)
            // ============================================================
            if (p == "pitch" || p == "cabeceo") return "Pitch";
            if (p == "yaw" || p == "guiñada" || p == "guinada") return "Yaw";
            if (p == "roll" || p == "alabeo") return "Roll";
            if (p == "gyrooverride" || p == "overridegyro" || p == "gyro override")
                return "GyroOverride";

            // ============================================================
            // Otras propiedades comunes
            // ============================================================
            if (p == "name" || p == "nombre") return "Name";
            if (p == "fontsize" || p == "tamañofuente" || p == "tamaño de fuente")
                return "FontSize";
            if (p == "fontcolor" || p == "colorfuente") return "FontColor";
            if (p == "backgroundcolor" || p == "colorfondo") return "BackgroundColor";

            // Si no coincide con nada, devolver el original
            return prop;
        }

        private static string NormalizeColorValue(string value)
        {
            if (string.IsNullOrEmpty(value)) return value;
            var v = value.Trim().ToLowerInvariant();
            if (ColorMap.TryGetValue(v, out var mapped)) return mapped;
            return value;
        }

        private static string JsonToSimple(string json)
        {
            json = json.Trim();
            var action = GetAction(json);
            if (action == null) return null;

            switch (action)
            {
                case "NONE":            return "NONE";
                case "STOP":            return "STOP";
                case "THRUST":
                {
                    var axis = Extract(json, "axis");
                    if (axis != "forward" && axis != "backward" && axis != "left" &&
                        axis != "right" && axis != "up" && axis != "down")
                    {
                        Dbg($"THRUST eje inválido: {axis}");
                        return null;
                    }
                    return $"THRUST|{axis}|{Extract(json, "value")}";
                }
                case "GYRO":            return $"GYRO|{Extract(json, "pitch")}|{Extract(json, "yaw")}|{Extract(json, "roll")}";
                case "LIGHTS":          return "LIGHTS|" + (json.Contains("true") ? "true" : "false");
                case "ACTIVATE":        return $"ACTIVATE|{Extract(json, "block")}";
                case "INVOKE":          return $"INVOKE|{Extract(json, "block")}|{Extract(json, "method")}";
                case "SET_PROPERTY":
                {
                    var prop = NormalizePropertyName(Extract(json, "property"));
                    var type = Extract(json, "type");
                    var value = Extract(json, "value");
                    if (type == "color" || prop == "Color") value = NormalizeColorValue(value);
                    else if (type == "float") value = ClampPropertyValue(prop, value);
                    return $"SET_PROP|{Extract(json, "block")}|{prop}|{type}|{value}";
                }
                case "GET_PROPERTY":
                {
                    var prop = NormalizePropertyName(Extract(json, "property"));
                    return $"GET_PROP|{Extract(json, "block")}|{prop}";
                }
                case "LIST_PROPERTIES": return $"LIST_PROPS|{Extract(json, "block")}";
                case "LIST_BLOCKS":     return "LIST_BLOCKS";
                default:                return null;
            }
        }

        private static string Extract(string json, string key)
        {
            var idx = json.IndexOf($"\"{key}\"", StringComparison.Ordinal);
            if (idx < 0) return "0";
            var colon = json.IndexOf(':', idx);
            if (colon < 0) return "0";

            int start = colon + 1;
            while (start < json.Length && json[start] == ' ') start++;
            if (start >= json.Length) return "0";

            if (json[start] == '"')
            {
                start++;
                int end = json.IndexOf('"', start);
                return end > start ? json.Substring(start, end - start) : "";
            }

            int numEnd = start;
            while (numEnd < json.Length &&
                   (char.IsDigit(json[numEnd]) || json[numEnd] == '.' || json[numEnd] == '-' ||
                    json[numEnd] == 'e' || json[numEnd] == 'E' || json[numEnd] == '+'))
                numEnd++;
            return numEnd > start ? json.Substring(start, numEnd - start) : "0";
        }

        private static string ClampPropertyValue(string prop, string value)
        {
            if (!float.TryParse(value, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var v))
                return value;

            float min = 0f, max = float.MaxValue;
            switch (prop)
            {
                case "Radius":                   max = 160f; break;
                case "Intensity":                max = 10f;  break;
                case "Falloff":                  max = 1f;   break;
                case "BlinkIntervalSeconds":     max = 30f;  break;
                case "BlinkLength":              max = 1f;   break;
                case "BlinkOffset":              max = 1f;   break;
                case "ThrustOverridePercentage": max = 1f;   break;
            }

            if (v < min) v = min;
            if (v > max) v = max;
            return v.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
