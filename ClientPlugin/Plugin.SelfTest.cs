using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ClientPlugin
{
    public partial class Plugin
    {
        private static readonly StringBuilder _testLog = new();

        private static void TestLog(string msg)
        {
            _testLog.AppendLine(msg);
            try { File.AppendAllText(DebugLog, "[TEST] " + msg + "\n"); } catch { }
        }

        private static void Assert(string name, bool condition, string detail = "")
        {
            TestLog((condition ? "PASS" : "FAIL") + " | " + name + (string.IsNullOrEmpty(detail) ? "" : " | " + detail));
        }

        private void RunSelfTests()
        {
            TestLog("=== SELF TEST START ===");

            // --- Router ---
            Assert("Router Action", Classify("enciende el foco") == OrderKind.Action);
            Assert("Router Question", Classify("¿cuánta batería queda?") == OrderKind.Question);
            Assert("Router Mixed", Classify("enciende el foco y dime la batería") == OrderKind.Mixed);
            Assert("Router Chat", Classify("hola") == OrderKind.Chat);

            // --- JSON parsing ---
            var jsons = ParseMultipleJsons("[{\"action\":\"INVOKE\",\"block\":\"Foco\",\"method\":\"TurnOn\"},{\"action\":\"STOP\"}]");
            Assert("ParseMultipleJsons count", jsons.Count == 2, $"count={jsons.Count}");
            Assert("GetAction INVOKE", GetAction(jsons[0]) == "INVOKE");
            Assert("GetAction STOP", GetAction(jsons[1]) == "STOP");
            Assert("Extract block", Extract(jsons[0], "block") == "Foco");
            Assert("Extract method", Extract(jsons[0], "method") == "TurnOn");

            // --- Property normalization ---
            Assert("Normalize color->Color", NormalizePropertyName("color") == "Color");
            Assert("Normalize brillo->Intensity", NormalizePropertyName("brillo") == "Intensity");
            Assert("Normalize radio->Radius", NormalizePropertyName("radio") == "Radius");
            Assert("Normalize empuje->ThrustOverridePercentage", NormalizePropertyName("empuje") == "ThrustOverridePercentage");
            Assert("Normalize mode->ChargeMode", NormalizePropertyName("mode") == "ChargeMode");

            // --- Color normalization ---
            Assert("Color rojo", NormalizeColorValue("rojo") == "1,0,0");
            Assert("Color azul", NormalizeColorValue("azul") == "0,0,1");
            Assert("Color raw", NormalizeColorValue("0.5,0.5,0.5") == "0.5,0.5,0.5");

            // --- Clamping ---
            Assert("Clamp Radius 500->160", ClampPropertyValue("Radius", "500") == "160");
            Assert("Clamp Intensity 100->10", ClampPropertyValue("Intensity", "100") == "10");
            Assert("Clamp Thrust 2->1", ClampPropertyValue("ThrustOverridePercentage", "2") == "1");
            Assert("Clamp Falloff -1->0", ClampPropertyValue("Falloff", "-1") == "0");

            // --- JsonToSimple ---
            Assert("JsonToSimple INVOKE", JsonToSimple("{\"action\":\"INVOKE\",\"block\":\"Foco\",\"method\":\"TurnOn\"}") == "INVOKE|Foco|TurnOn");
            Assert("JsonToSimple STOP", JsonToSimple("{\"action\":\"STOP\"}") == "STOP");
            Assert("JsonToSimple THRUST", JsonToSimple("{\"action\":\"THRUST\",\"axis\":\"forward\",\"value\":0.5}") == "THRUST|forward|0.5");
            Assert("JsonToSimple GYRO", JsonToSimple("{\"action\":\"GYRO\",\"pitch\":0,\"yaw\":-1,\"roll\":0}") == "GYRO|0|-1|0");
            Assert("JsonToSimple LIGHTS", JsonToSimple("{\"action\":\"LIGHTS\",\"on\":true}") == "LIGHTS|true");
            Assert("JsonToSimple SET_PROPERTY", JsonToSimple("{\"action\":\"SET_PROPERTY\",\"block\":\"Foco\",\"property\":\"Color\",\"type\":\"color\",\"value\":\"rojo\"}") == "SET_PROP|Foco|Color|color|1,0,0");
            Assert("JsonToSimple GET_PROPERTY", JsonToSimple("{\"action\":\"GET_PROPERTY\",\"block\":\"Foco\",\"property\":\"OnOff\"}") == "GET_PROP|Foco|OnOff");

            // --- GetBatchKey ---
            Assert("BatchKey INVOKE TurnOn", GetBatchKey("INVOKE|Foco|TurnOn") == "INVOKE|TurnOn");
            Assert("BatchKey SET_PROP", GetBatchKey("SET_PROP|Foco|Color|color|1,0,0") == "SET_PROP|Foco");
            Assert("BatchKey THRUST", GetBatchKey("THRUST|forward|0.5") == "THRUST|forward|0.5");

            // --- InferPropertyType ---
            Assert("InferType Color", InferPropertyType("Color", "rojo") == "color");
            Assert("InferType Name", InferPropertyType("Name", "Foco") == "string");
            Assert("InferType ChargeMode", InferPropertyType("ChargeMode", "Recharge") == "enum");
            Assert("InferType bool", InferPropertyType("OnOff", "true") == "bool");
            Assert("InferType float", InferPropertyType("Intensity", "5") == "float");

            // --- Search terms ---
            var terms = ExtractSearchTerms("apaga el foco principal");
            Assert("Search terms foco", terms.Contains("foco"), $"terms={string.Join(",", terms)}");
            Assert("Search terms principal", terms.Contains("principal"));
            Assert("Search terms stopword", !terms.Contains("el"));

            // --- RemoveAccents ---
            Assert("RemoveAccents", RemoveAccents("hidrógeno") == "hidrogeno");

            // --- IsJsonComplete ---
            Assert("JsonComplete array", IsJsonComplete("[{\"a\":1}]"));
            Assert("JsonComplete object", IsJsonComplete("{\"a\":1}"));
            Assert("JsonIncomplete", !IsJsonComplete("[{\"a\":1"));

            // --- BuildChatMl ---
            var chatml = BuildChatMl("sys", "user");
            Assert("ChatMl contains im_start", chatml.Contains("<|im_start|>system"));
            Assert("ChatMl contains assistant", chatml.Contains("<|im_start|>assistant"));

            TestLog("=== SELF TEST END ===");
            TestLog($"Total: {_testLog.ToString().Split('\n').Length} lines");

            try { File.WriteAllText("/home/eduardo/Programas/SE-IA/seai_selftest.txt", _testLog.ToString()); } catch { }
        }
    }
}
