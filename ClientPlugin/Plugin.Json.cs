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
                case "SET_PROP": return parts.Length >= 5 ? $"SET_PROP|{parts[2]}|{parts[4]}" : "SET_PROP";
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
            if (p == "on" || p == "off" || p == "enabled" || p == "power" || p == "active" ||
                p == "state" || p == "is on" || p == "is enabled")
                return "OnOff";
            if (p == "intensity" || p == "brightness") return "Intensity";
            if (p == "color" || p == "colour") return "Color";
            if (p == "falloff") return "Falloff";
            if (p == "charge" || p == "storedpower" || p == "currentstoredpower" || p == "battery")
                return "CurrentStoredPower";
            if (p == "chargemode") return "ChargeMode";
            if (p == "thrust" || p == "thrustoverride" || p == "thrustoverridepercentage" || p == "override")
                return "ThrustOverridePercentage";
            if (p == "radius" || p == "range" || p == "volume") return "Radius";
            if (p == "delay" || p == "blink" || p == "blinkinterval" || p == "blinkintervalseconds")
                return "BlinkIntervalSeconds";
            if (p == "blinklength" || p == "blink_length") return "BlinkLength";
            if (p == "blinkoffset" || p == "blink_offset") return "BlinkOffset";
            if (p == "charge" || p == "storedpower" || p == "currentstoredpower" || p == "battery" ||
                p == "energy" || p == "energia" || p == "energía")
                return "CurrentStoredPower";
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
    }
}
