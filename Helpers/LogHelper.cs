using System;
using System.Globalization;
using System.IO;
using System.Collections.Generic;
using System.Text;

namespace ReceiverHL7Api.Helpers
{
    public enum LogLevel
    {
        Debug,
        Info,
        Warning,
        Error,
        Success
    }

    public static class LogHelper
    {
        private static readonly string LogFolderName = "receiverhl7api-log";
        private static int _indentLevel = 0;

        private static string GetLogDirectory()
        {
            string appDataPath = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string logDirPath = Path.Combine(appDataPath, LogFolderName);

            if (!Directory.Exists(logDirPath))
            {
                Directory.CreateDirectory(logDirPath);
            }

            return logDirPath;
        }

        private static string GetIndent() => new string(' ', _indentLevel * 2);

        private static string GetLevelIcon(LogLevel level) => level switch
        {
            LogLevel.Info => "ℹ️",
            LogLevel.Warning => "⚠️",
            LogLevel.Error => "❌",
            LogLevel.Success => "✅",
            LogLevel.Debug => "🔧",
            _ => "•"
        };

        private static void WriteLog(string message, LogLevel level)
        {
            try
            {
                string logDir = GetLogDirectory();

                var now = DateTime.Now;
                string dateStamp = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                string timeStamp = now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
                string levelStamp = level.ToString().ToUpper().PadRight(7);
                string icon = GetLevelIcon(level);
                string indent = GetIndent();

                string logMessage = $"[{timeStamp}] {icon} [{levelStamp}] {indent}{message}";
                string fileName = $"{dateStamp}.log";
                string filePath = Path.Combine(logDir, fileName);

                File.AppendAllText(filePath, logMessage + Environment.NewLine);
                
                
                Console.WriteLine(logMessage);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("Failed to write log file: " + ex.Message);
                System.Diagnostics.Debug.WriteLine(message);
            }
        }

        
        public static void Info(string message) => WriteLog(message, LogLevel.Info);
        public static void Warning(string message) => WriteLog(message, LogLevel.Warning);
        public static void Success(string message) => WriteLog(message, LogLevel.Success);
        public static void Debug(string message) => WriteLog(message, LogLevel.Debug);
        public static void Log(string message) => Info(message);

        public static void Error(string message, Exception? ex = null)
        {
            string fullMessage = message;
            if (ex != null)
            {
                fullMessage += $" | Exception: {ex.Message}";
                WriteLog(fullMessage, LogLevel.Error);
                WriteLog($"  Stack: {ex.StackTrace}", LogLevel.Error);
            }
            else
            {
                WriteLog(fullMessage, LogLevel.Error);
            }
        }

        // ===== Section Headers =====
        public static void Section(string title)
        {
            WriteLog(new string('=', 60), LogLevel.Info);
            WriteLog($"  {title.ToUpper()}", LogLevel.Info);
            WriteLog(new string('=', 60), LogLevel.Info);
        }

        public static void Separator()
        {
            WriteLog(new string('-', 60), LogLevel.Info);
        }

        // ===== Indented Logging =====
        public static void PushIndent() => _indentLevel++;
        public static void PopIndent() => _indentLevel = Math.Max(0, _indentLevel - 1);

        public static IDisposable BeginIndent()
        {
            PushIndent();
            return new IndentDisposer();
        }

        // ===== Structured Data =====
        public static void Object(string title, object? obj, LogLevel level = LogLevel.Info)
        {
            WriteLog($"{title}:", level);
            
            if (obj == null)
            {
                WriteLog("  (null)", level);
                return;
            }

            PushIndent();
            var properties = obj.GetType().GetProperties();
            foreach (var prop in properties)
            {
                try
                {
                    var value = prop.GetValue(obj);
                    WriteLog($"├─ {prop.Name}: {value ?? "(null)"}", level);
                }
                catch
                {
                    WriteLog($"├─ {prop.Name}: (error reading value)", LogLevel.Warning);
                }
            }
            PopIndent();
        }

        public static void Dictionary(string title, IDictionary<string, object?>? dict, LogLevel level = LogLevel.Info)
        {
            WriteLog($"{title}:", level);
            
            if (dict == null || dict.Count == 0)
            {
                WriteLog("  (empty)", level);
                return;
            }

            PushIndent();
            var items = dict.Keys;
            int count = 0;
            foreach (var key in items)
            {
                count++;
                bool isLast = count == items.Count;
                string prefix = isLast ? "└─" : "├─";
                WriteLog($"{prefix} {key}: {dict[key] ?? "(null)"}", level);
            }
            PopIndent();
        }

        public static void Array(string title, string[]? items, LogLevel level = LogLevel.Info)
        {
            WriteLog($"{title} (count: {items?.Length ?? 0}):", level);
            
            if (items == null || items.Length == 0)
            {
                WriteLog("  (empty)", level);
                return;
            }

            PushIndent();
            for (int i = 0; i < items.Length; i++)
            {
                bool isLast = i == items.Length - 1;
                string prefix = isLast ? "└─" : "├─";
                WriteLog($"{prefix} [{i}] {items[i]}", level);
            }
            PopIndent();
        }

        // ===== Device Connection Status =====
        public static void ConnectionAccepted(string clientIp, string deviceId, int totalConnections, int maxConnections)
        {
            WriteLog($"✅ Connection accepted: {clientIp} (Device: {deviceId}, Total: {totalConnections}/{maxConnections})", LogLevel.Success);
        }

        public static void ConnectionClosed(string clientIp, string reason = "")
        {
            WriteLog($"⏹️ Connection closed: {clientIp} {(string.IsNullOrEmpty(reason) ? "" : $"({reason})")}", LogLevel.Info);
        }

        // ===== HL7 Message Status =====
        public static void MessageReceived(string patientId, string patientName, int observationCount)
        {
            WriteLog($"📨 HL7 Message received | Patient: {patientId} ({patientName}) | Observations: {observationCount}", LogLevel.Info);
        }

        public static void MessageSaved(string filePath)
        {
            WriteLog($"💾 Message saved: {filePath}", LogLevel.Success);
        }

        public static void MessageForwarded(string hospitalUrl, int httpStatusCode)
        {
            string status = httpStatusCode == 200 ? "✅" : "⚠️";
            WriteLog($"{status} Message forwarded to hospital | URL: {hospitalUrl} | Status: {httpStatusCode}", 
                httpStatusCode == 200 ? LogLevel.Success : LogLevel.Warning);
        }

        // ===== Helper for indentation context =====
        private class IndentDisposer : IDisposable
        {
            public void Dispose() => PopIndent();
        }
    }
} 