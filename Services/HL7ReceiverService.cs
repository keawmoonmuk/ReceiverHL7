using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using Models;
using ReceiverHL7Api.Helpers;

namespace Services
{
    // Service หลักสำหรับรับข้อมูล HL7 จาก InforwareG ผ่าน TCP/IP
    // บันทึกไฟล์ HL7 และส่งต่อไปยังโรงพยาบาล พร้อมจัดการไฟล์ success/error
    public class HL7ReceiverService
    {
        private readonly ILogger<HL7ReceiverService> _logger;
        private readonly HL7ForwarderService _forwarder;
        private readonly IConfiguration _config;
        private TcpListener? _tcpListener;
        private readonly int _port;
        private readonly string _incomingFolder;
        private readonly string _successFolder;
        private readonly string _errorFolder;
        private readonly string _deviceFolder;
        private readonly int _maxConcurrentConnections;
        private readonly int _connectionTimeout;
        private readonly int _bufferSize;
        private readonly SemaphoreSlim _connectionSemaphore;
        private long _receivedMessageCount = 0;

        // สร้าง service และอ่านค่าจาก config
        public HL7ReceiverService(ILogger<HL7ReceiverService> logger, HL7ForwarderService forwarder, IConfiguration config)
        {
            _logger = logger;
            _forwarder = forwarder;
            _config = config;
            _port = config.GetValue<int>("HL7Listener:Port");
            _incomingFolder = config.GetValue("HL7Listener:IncomingFolder", "incommingHL7");
            _successFolder = config.GetValue("HL7Listener:SuccessFolder", "datasuccess");
            _errorFolder = config.GetValue("HL7Listener:ErrorFolder", "errorHL7");
            _deviceFolder = config.GetValue("HL7Listener:DeviceFolder", "deviceData");
            _maxConcurrentConnections = config.GetValue("HL7Listener:MaxConcurrentConnections", 10);
            _connectionTimeout = config.GetValue("HL7Listener:ConnectionTimeout", 30000);
            _bufferSize = config.GetValue("HL7Listener:BufferSize", 4096);
            _connectionSemaphore = new SemaphoreSlim(_maxConcurrentConnections, _maxConcurrentConnections);
            
            LogHelper.Section("HL7ReceiverService Initialization");
            using (LogHelper.BeginIndent())
            {
                LogHelper.Info($"Port: {_port}");
                LogHelper.Info($"Max Connections: {_maxConcurrentConnections}");
                LogHelper.Info($"Incoming Folder: {_incomingFolder}");
                LogHelper.Info($"Success Folder: {_successFolder}");
                LogHelper.Info($"Error Folder: {_errorFolder}");
                LogHelper.Info($"Device Folder: {_deviceFolder}");
                LogHelper.Info($"Connection Timeout: {_connectionTimeout} ms");
                LogHelper.Info($"Buffer Size: {_bufferSize} bytes");
            }

            // สร้างโฟลเดอร์ทันทีที่เริ่มต้น
            Directory.CreateDirectory(_incomingFolder);
            Directory.CreateDirectory(_successFolder);
            Directory.CreateDirectory(_errorFolder);
            Directory.CreateDirectory(_deviceFolder);
            
            LogHelper.Success("Initialization complete");
        }

        // เริ่มต้น TCP Listener เพื่อรอรับข้อมูล HL7 จาก InforwareG
        public async Task StartListening()
        {
            LogHelper.Section("HL7 TCP Listener Starting");
            try
            {
                // เริ่มต้น cleanup task ทันที (รันครั้งแรก) แล้ว ทุก 2 ชั่วโมง
                _ = Task.Run(async () => await AutoCleanupTask());
                
                _tcpListener = new TcpListener(IPAddress.Any, _port);
                _tcpListener.Start();
                LogHelper.Success($"TCP Listener started on port {_port}");
                _logger.LogInformation($"HL7 TCP Listener started on port {_port}");

                while (true)
                {
                    var tcpClient = await _tcpListener.AcceptTcpClientAsync();
                    var clientIp = tcpClient.Client.RemoteEndPoint?.ToString() ?? "unknown";
                    int activeCount = _maxConcurrentConnections - _connectionSemaphore.CurrentCount;
                    
                    LogHelper.ConnectionAccepted(clientIp, "Device", activeCount, _maxConcurrentConnections);
                    _logger.LogInformation($"Connection accepted from {clientIp}");
                    
                    // ใช้ Semaphore เพื่อจำกัดจำนวนการเชื่อมต่อพร้อมกัน
                    _ = Task.Run(async () => 
                    {
                        await _connectionSemaphore.WaitAsync();
                        try
                        {
                            await HandleClient(tcpClient);
                        }
                        finally
                        {
                            _connectionSemaphore.Release();
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                if (ex is SocketException socketEx && socketEx.SocketErrorCode == SocketError.AddressAlreadyInUse)
                {
                    LogHelper.Error($"TCP port {_port} is already in use. Stop the existing ReceiverHL7Api process or change HL7Listener:Port.", ex);
                }
                LogHelper.Error("Error in HL7 TCP Listener", ex);
                _logger.LogError(ex, "Error in HL7 TCP Listener");
            }
        }

        // รับข้อมูลจาก client (InforwareG) ทีละ chunk และตรวจจับ end marker
        private async Task HandleClient(TcpClient client)
        {
            var remoteEndPoint = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
            try
            {
                using (client)
                using (var stream = client.GetStream())
                using (LogHelper.BeginIndent())
                {
                    // ตั้งค่า timeout สำหรับการเชื่อมต่อ
                    client.ReceiveTimeout = _connectionTimeout;
                    client.SendTimeout = _connectionTimeout;
                    
                    var buffer = new byte[_bufferSize];
                    var messageBuilder = new StringBuilder();
                    int chunkCount = 0;
                    long totalBytesRead = 0;

                    LogHelper.Info($"Handler started for {remoteEndPoint}");
                    LogHelper.Info($"Socket settings: receiveTimeout={client.ReceiveTimeout} ms, sendTimeout={client.SendTimeout} ms, bufferSize={_bufferSize}");

                    while (client.Connected)
                    {
                        int bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length);
                        if (bytesRead == 0) break;

                        chunkCount++;
                        totalBytesRead += bytesRead;
                        string data = Encoding.ASCII.GetString(buffer, 0, bytesRead);
                        messageBuilder.Append(data);
                        LogHelper.Debug($"TCP chunk received from {remoteEndPoint}: chunk={chunkCount}, bytes={bytesRead}, bufferedChars={messageBuilder.Length}, totalBytes={totalBytesRead}, preview={PreviewText(data)}");

                        // ตรวจสอบว่ามี end marker หรือยัง
                        string message = messageBuilder.ToString();
                        int fsIndex;
                        while ((fsIndex = message.IndexOf('\x1C')) >= 0)
                        {
                            // include FS and any following CR/LF in the extracted message
                            int endIndex = fsIndex + 1;
                            if (endIndex < message.Length && (message[endIndex] == '\r' || message[endIndex] == '\n')) endIndex++;

                            var fullMessage = message.Substring(0, endIndex);
                            long messageNumber = Interlocked.Increment(ref _receivedMessageCount);
                            string messageControlId = ExtractMessageControlId(fullMessage);

                            LogHelper.Info($"HL7 message framed from TCP stream: number={messageNumber}, bytes={fullMessage.Length}, controlId={messageControlId}, remainingBufferedChars={message.Length - endIndex}");
                            LogHelper.Debug($"HL7 framed preview: {PreviewText(fullMessage, 500)}");

                            // ดึง device ID จาก MSH segment หรือใช้ IP address
                            string deviceId = ExtractDeviceId(fullMessage) ?? remoteEndPoint;
                            LogHelper.Info($"Resolved device id: {deviceId}");
                            await ProcessHL7Message(fullMessage, deviceId);

                            // ส่ง ACK กลับไปยัง InforwareG
                            string ack = GenerateHL7Ack();
                            byte[] ackBytes = Encoding.ASCII.GetBytes(ack);
                            await stream.WriteAsync(ackBytes, 0, ackBytes.Length);
                            LogHelper.Success($"ACK sent back to {remoteEndPoint}");

                            // ลบส่วนที่ประมวลผลแล้ว
                            messageBuilder.Remove(0, endIndex);
                            message = messageBuilder.ToString();
                        }
                    }

                    LogHelper.Info($"Handler summary for {remoteEndPoint}: chunks={chunkCount}, totalBytes={totalBytesRead}, leftoverBufferedChars={messageBuilder.Length}");
                    LogHelper.ConnectionClosed(remoteEndPoint, "Normal disconnect");
                }
            }
            catch (Exception ex)
            {
                if (ex is IOException || ex is SocketException)
                {
                    LogHelper.ConnectionClosed(remoteEndPoint, $"Connection error: {ex.Message}");
                }
                else
                {
                    LogHelper.Error($"Error handling client {remoteEndPoint}", ex);
                }
            }
        }

        // ประมวลผล HL7 ที่รับมา: แปลง, บันทึกไฟล์, ส่งต่อ, copy ไฟล์ success/error
        private async Task ProcessHL7Message(string rawMessage, string? deviceId = null)
        {
            string? filePath = null;
            try
            {
                using (LogHelper.BeginIndent())
                {
                    LogHelper.Section("Processing HL7 Message");
                    
                    // Step 1: Parse HL7
                    var hl7Message = ParseHL7Message(rawMessage);
                    string patientId = hl7Message.PatientId ?? "";
                    string displayPatientId = string.IsNullOrEmpty(patientId) ? "(no HN)" : patientId;
                    string controlId = ExtractMessageControlId(rawMessage);
                    
                    LogHelper.MessageReceived(displayPatientId, hl7Message.PatientName ?? "-", hl7Message.Observations.Count);
                    LogHelper.Info($"Parsed HL7 summary: controlId={controlId}, type={hl7Message.MessageType}, bed={hl7Message.BedNumber}, location={hl7Message.Location}, observationTime={FormatDateTime(hl7Message.ObservationTime)}, deviceId={deviceId ?? "(none)"}");
                    LogPatientAndBedDiagnostics(hl7Message);
                    LogIfMessageLooksIncomplete(rawMessage, hl7Message);

                    // Step 2: บันทึกไฟล์ HL7 ลง incoming แยกตามเตียง
                    string timestampForFile = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                    string incommingFileName;
                    
                    // ถ้า PatientId ว่าง ใช้ "HL7_timestamp" (ลบ underscore ที่ซ้ำ)
                    // ถ้ามี PatientId ใช้ "HL7_patientId_timestamp"
                    if (string.IsNullOrEmpty(patientId))
                    {
                        incommingFileName = $"HL7_{timestampForFile}.hl7";  // ← ลบ underscore ที่สอง
                    }
                    else
                    {
                        incommingFileName = $"HL7_{patientId}_{timestampForFile}.hl7";
                    }
                    
                    // สร้าง folder path ตามเตียง ใน incommingHL7
                    string incomingBedFolder = _incomingFolder;
                    if (hl7Message.BedNumber > 0)
                    {
                        incomingBedFolder = Path.Combine(_incomingFolder, $"Bed {hl7Message.BedNumber}");
                        Directory.CreateDirectory(incomingBedFolder);
                    }
                    
                    filePath = await SaveHL7ToFile(rawMessage, hl7Message, incomingBedFolder, incommingFileName);
                    
                    // Step 2.1: บันทึกไฟล์แยกตามเตียง (Bed) ที่ส่งข้อมูลมา
                    if (hl7Message.BedNumber > 0)
                    {
                        // ใช้เลข bed เป็นชื่อ folder เพื่อทราบว่ามีการเชื่อมต่อกับเตียงไหนบ้าง
                        var bedFolderName = $"Bed {hl7Message.BedNumber}";
                        var deviceFolder = Path.Combine(_deviceFolder, bedFolderName);
                        Directory.CreateDirectory(deviceFolder);
                        var deviceFileName = $"Bed{hl7Message.BedNumber}_{patientId}_{timestampForFile}.hl7";
                        await SaveHL7ToFile(rawMessage, hl7Message, deviceFolder, deviceFileName);
                        LogHelper.Info($"Also saved to device folder: {bedFolderName}");
                    }
                    else if (!string.IsNullOrEmpty(deviceId))
                    {
                        // fallback: ใช้ deviceId (IP:port) ถ้าไม่มีเลข bed
                        var deviceFolder = Path.Combine(_deviceFolder, deviceId.Replace(":", "_").Replace(".", "_"));
                        Directory.CreateDirectory(deviceFolder);
                        var deviceFileName = $"{deviceId}_{patientId}_{timestampForFile}.hl7";
                        await SaveHL7ToFile(rawMessage, hl7Message, deviceFolder, deviceFileName);
                        LogHelper.Info($"Also saved to device folder: {deviceId}");
                    }

                    // Step 3: ดึงค่าต่างๆ
                    LogHelper.Info("Extracting vital signs...");
                    using (LogHelper.BeginIndent())
                    {
                        string GetObsByLabel(params string[] labels)
                        {
                            foreach (var label in labels)
                            {
                                var obs = hl7Message.Observations.FirstOrDefault(o => 
                                    string.Equals(o.Label?.Trim(), label, StringComparison.OrdinalIgnoreCase));
                                if (obs != null && !string.IsNullOrEmpty(obs.Value)) 
                                    return obs.Value;
                            }
                            return "";
                        }
                        
                        string sys = GetObsByLabel("NBP-S", "NBP-SYS", "NBP-S ");
                        string dias = GetObsByLabel("NBP-D", "NBP-DIA", "NBP-D ");
                        string mean = GetObsByLabel("NBP-M", "NBP-MEAN");
                        string hr = GetObsByLabel("HR", "NBP-R");
                        string spo2 = GetObsByLabel("SPO2-%", "SPO2", "SpO2");
                        string pulseRate = GetObsByLabel("SPO2-R", "HR");
                        string respRate = GetObsByLabel("RR");
                        string venMean = "";
                        string timestamp = hl7Message.ObservationTime != DateTime.MinValue ? 
                            hl7Message.ObservationTime.ToString("yyyyMMddHHmmss.0000+0700") : "";

                        // Step 3.5: ถ้ามี PatientId ให้ค้นหาและรวมข้อมูลจากไฟล์ที่เกี่ยวข้อง
                        if (!string.IsNullOrEmpty(patientId))
                        {
                            LogHelper.Info("Aggregating vital signs from related files...");
                            (sys, dias, mean, hr, spo2, pulseRate, respRate) = AggregateVitalSignsFromRelatedFiles(
                                patientId, sys, dias, mean, hr, spo2, pulseRate, respRate);
                        }

                        LogHelper.Info($"SYS: {(string.IsNullOrEmpty(sys) ? "(empty)" : sys)}");
                        LogHelper.Info($"DIAS: {(string.IsNullOrEmpty(dias) ? "(empty)" : dias)}");
                        LogHelper.Info($"MEAN: {(string.IsNullOrEmpty(mean) ? "(empty)" : mean)}");
                        LogHelper.Info($"HR: {(string.IsNullOrEmpty(hr) ? "(empty)" : hr)}");
                        LogHelper.Info($"SPO2: {(string.IsNullOrEmpty(spo2) ? "(empty)" : spo2)}");
                        LogHelper.Info($"RR: {(string.IsNullOrEmpty(respRate) ? "(empty)" : respRate)}");
                        LogHelper.Info($"Forwarding context: hn={(string.IsNullOrEmpty(patientId) ? "(empty)" : patientId)}, patientName={(string.IsNullOrEmpty(hl7Message.PatientName) ? "(empty)" : hl7Message.PatientName)}, bed={hl7Message.BedNumber}, timestamp={(string.IsNullOrEmpty(timestamp) ? "(empty)" : timestamp)}");
                        LogVitalDiagnostics(sys, dias, mean, hr, spo2, pulseRate, respRate);

                        // Step 4: ส่งต่อไปยังโรงพยาบาล
                        LogHelper.Separator();
                        LogHelper.Info("Forwarding to hospital...");
                        
                        var (success, processedData) = await _forwarder.ForwardToHospital(
                            rawMessage, "", hl7Message.PatientId, sys, dias, hr, spo2, 
                            hl7Message.PatientName, mean, pulseRate, respRate, venMean, timestamp,
                            hl7Message.BedNumber, hl7Message.Location
                        );

                        // Step 5: บันทึกผลลัพธ์ แยกตามเตียง
                        if (success)
                        {
                            var processedMessage = ParseHL7Message(processedData);
                            string hnOnly = processedMessage.PatientId?.Split('^')[0] ?? "";
                            string customFileName;
                            
                            if (string.IsNullOrEmpty(hnOnly))
                            {
                                customFileName = $"{timestampForFile}.hl7";  // ← ไม่มี underscore นำหน้า
                            }
                            else
                            {
                                customFileName = $"{hnOnly}_{timestampForFile}.hl7";
                            }
                            
                            // แยกตามเตียง ใน datasuccess folder
                            string successBedFolder = _successFolder;
                            if (hl7Message.BedNumber > 0)
                            {
                                successBedFolder = Path.Combine(_successFolder, $"Bed {hl7Message.BedNumber}");
                                Directory.CreateDirectory(successBedFolder);
                            }
                            
                            await SaveHL7ToFile(processedData, processedMessage, successBedFolder, customFileName);
                            LogHelper.Success($"Saved to success folder: {successBedFolder}\\{customFileName}");
                        }
                        else
                        {
                            var processedMessage = ParseHL7Message(processedData);
                            string hnOnly = processedMessage.PatientId?.Split('^')[0] ?? "";
                            string customFileName;
                            
                            if (string.IsNullOrEmpty(hnOnly))
                            {
                                customFileName = $"{timestampForFile}.hl7";  
                            }
                            else
                            {
                                customFileName = $"{hnOnly}_{timestampForFile}.hl7";
                            }
                            
                            // แยกตามเตียง ใน errorHL7 folder
                            string errorBedFolder = _errorFolder;
                            if (hl7Message.BedNumber > 0)
                            {
                                errorBedFolder = Path.Combine(_errorFolder, $"Bed {hl7Message.BedNumber}");
                                Directory.CreateDirectory(errorBedFolder);
                            }
                            
                            await SaveHL7ToFile(processedData, processedMessage, errorBedFolder, customFileName);
                            LogHelper.Warning($"Hospital forwarding failed. Saved processed payload to error folder: {errorBedFolder}\\{customFileName}");
                        }
                    }
                    
                    LogHelper.Separator();
                    LogHelper.Success($"HL7 processing complete for {patientId}");
                }
            }
            catch (Exception ex)
            {
                LogHelper.Error("Error processing HL7 message", ex);
                if (!string.IsNullOrEmpty(filePath))
                {
                    CopyHL7File(filePath, _errorFolder);
                    LogHelper.Warning($"File copied to error folder due to exception");
                }
            }
        }

        // แปลง HL7 string เป็น object HL7Message เพื่อใช้งานภายใน
        private HL7Message ParseHL7Message(string rawMessage)
        {
            var message = new HL7Message { RawMessage = rawMessage };

            // Preprocess: remove MLLP framing characters and normalize line endings
            if (string.IsNullOrEmpty(rawMessage)) return message;
            var cleaned = rawMessage.Replace("\u000B", "").Replace("\u001C", "");
            cleaned = cleaned.Replace("\r\n", "\r").Replace("\n", "\r");

            var lines = cleaned.Split(new[] { '\r' }, StringSplitOptions.RemoveEmptyEntries);
            DateTime obsTime = DateTime.MinValue;

            foreach (var rawLine in lines)
            {
                var line = rawLine.Trim();
                if (string.IsNullOrWhiteSpace(line)) continue;

                var segments = line.Split('|');
                if (segments.Length == 0) continue;

                switch (segments[0])
                {
                    case "MSH":
                        message.MessageType = segments.Length > 8 ? segments[8] : "";
                        if (segments.Length > 6 && !string.IsNullOrWhiteSpace(segments[6]))
                        {
                            var rawDt = segments[6];
                            var dtPart = rawDt.Length >= 14 ? rawDt.Substring(0, 14) : rawDt;
                            if (DateTime.TryParseExact(dtPart, "yyyyMMddHHmmss", null, System.Globalization.DateTimeStyles.None, out var msgTime))
                            {
                                // ignore timezone/fractional part for now
                            }
                        }
                        break;

                    case "PID":
                        message.PatientId = segments.Length > 3 ? segments[3].Trim() : "";
                        message.PatientName = segments.Length > 5 ? segments[5] : "";
                        break;

                    case "PV1":
                        message.Location = segments.Length > 3 ? segments[3] : "";
                        // ดึงเลข bed จาก Location เช่น "^5" → 5
                        if (!string.IsNullOrEmpty(message.Location) && message.Location.Contains("^"))
                        {
                            string bedStr = message.Location.Split('^')[1];
                            if (int.TryParse(bedStr, out int bedNum))
                            {
                                message.BedNumber = bedNum;
                            }
                        }
                        break;

                    case "OBR":
                        if (segments.Length > 6 && !string.IsNullOrWhiteSpace(segments[6]))
                        {
                            var rawDt = segments[6];
                            var dtPart = rawDt.Length >= 14 ? rawDt.Substring(0, 14) : rawDt;
                            if (DateTime.TryParseExact(dtPart, "yyyyMMddHHmmss", null, System.Globalization.DateTimeStyles.None, out var parsed))
                            {
                                obsTime = parsed;
                            }
                        }
                        message.ObservationTime = obsTime;
                        break;

                    case "OBX":
                        {
                            string label = segments.Length > 3 ? segments[3] : "";
                            if (label.Contains('^')) label = label.Split('^')[0];
                            string value = segments.Length > 5 ? segments[5] : "";
                            string unit = segments.Length > 6 ? segments[6] : "";

                            var observation = new HL7Observation
                            {
                                Label = label,
                                Value = value,
                                Unit = unit,
                                Timestamp = message.ObservationTime
                            };
                            message.Observations.Add(observation);
                        }
                        break;
                }
            }

            return message;
        }

        // สร้างไฟล์ HL7 ในโฟลเดอร์ที่กำหนด
        private async Task<string> SaveHL7ToFile(string rawMessage, HL7Message parsedMessage, string folder, string? customFileName = null)
        {
            try
            {
                Directory.CreateDirectory(folder);
                var fileName = customFileName ?? $"HL7_{parsedMessage.PatientId}_{DateTime.Now:yyyyMMdd_HHmmss}.hl7";
                var filePath = Path.Combine(folder, fileName);
                await File.WriteAllTextAsync(filePath, rawMessage, Encoding.UTF8);
                LogHelper.MessageSaved(filePath);
                return filePath;
            }
            catch (Exception ex)
            {
                LogHelper.Error($"Error saving HL7 file to {folder}", ex);
                throw;
            }
        }

        // copy ไฟล์ HL7 ไปยังโฟลเดอร์ success หรือ error
        private void CopyHL7File(string sourcePath, string targetFolder)
        {
            try
            {
                Directory.CreateDirectory(targetFolder);
                var fileName = Path.GetFileName(sourcePath);
                var destPath = Path.Combine(targetFolder, fileName);
                File.Copy(sourcePath, destPath, true);
                LogHelper.Info($"File copied to {targetFolder}");
            }
            catch (Exception ex)
            {
                LogHelper.Error($"Error copying HL7 file to {targetFolder}", ex);
            }
        }

        // ดึง Device ID จาก MSH segment
        private string? ExtractDeviceId(string hl7Message)
        {
            try
            {
                var lines = hl7Message.Replace("\u000B", "").Replace("\u001C", "").Split('\r');
                foreach (var line in lines)
                {
                    if (line.StartsWith("MSH"))
                    {
                        var segments = line.Split('|');
                        if (segments.Length > 3)
                        {
                            // MSH-3 = Sending Application
                            return segments[3]?.Trim();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.Warning($"Error extracting device ID: {ex.Message}");
            }
            return null;
        }

        // ค้นหาและรวม vital signs จากไฟล์ที่มี PatientId เดียวกัน
        private string ExtractMessageControlId(string hl7Message)
        {
            try
            {
                var lines = hl7Message.Replace("\u000B", "").Replace("\u001C", "").Split('\r');
                foreach (var line in lines)
                {
                    if (!line.StartsWith("MSH")) continue;
                    var segments = line.Split('|');
                    return segments.Length > 9 && !string.IsNullOrWhiteSpace(segments[9])
                        ? segments[9].Trim()
                        : "(missing)";
                }
            }
            catch (Exception ex)
            {
                LogHelper.Warning($"Error extracting message control id: {ex.Message}");
            }

            return "(missing)";
        }

        private void LogIfMessageLooksIncomplete(string rawMessage, HL7Message parsedMessage)
        {
            var cleaned = rawMessage.Replace("\u000B", "").Replace("\u001C", "").TrimStart('\r', '\n');
            if (!cleaned.StartsWith("MSH|"))
            {
                LogHelper.Warning($"HL7 message does not start with MSH. This may be a partial TCP chunk. Preview={PreviewText(cleaned, 300)}");
            }

            if (string.IsNullOrWhiteSpace(parsedMessage.PatientId))
            {
                LogHelper.Warning("HL7 message has empty PatientId/HN (PID-3). Hospital API may reject or ignore this payload.");
            }

            if (parsedMessage.Observations.Count == 0)
            {
                LogHelper.Warning("HL7 message has no OBX observations.");
            }
        }

        private void LogPatientAndBedDiagnostics(HL7Message message)
        {
            using (LogHelper.BeginIndent())
            {
                string hn = message.PatientId?.Trim() ?? "";
                string location = message.Location?.Trim() ?? "";

                LogHelper.Info("Patient/bed diagnostics:");
                LogHelper.Info($"HN value: {(string.IsNullOrWhiteSpace(hn) ? "(empty)" : hn)}");
                LogHelper.Info($"HN length: {hn.Length}");
                LogHelper.Info($"Source bed number: {(message.BedNumber > 0 ? message.BedNumber.ToString() : "(not detected)")}");
                LogHelper.Info($"Source PV1 location: {(string.IsNullOrWhiteSpace(location) ? "(empty)" : location)}");

                if (string.IsNullOrWhiteSpace(hn))
                {
                    LogHelper.Warning("Diagnostic: PID-3/HN is empty. Hospital may reject the request or accept it but not display patient data.");
                }
                else if (hn.Length < 7)
                {
                    LogHelper.Warning($"Diagnostic: HN '{hn}' has {hn.Length} digits. If the hospital master/admission expects 7 digits, this can make the data accepted by API but not shown.");
                }

                if (message.BedNumber <= 0)
                {
                    LogHelper.Warning("Diagnostic: Bed number could not be parsed from PV1-3. Bed mapping on hospital side may fail.");
                }
            }
        }

        private void LogVitalDiagnostics(string sys, string dias, string mean, string hr, string spo2, string pulseRate, string respRate)
        {
            var missing = new List<string>();
            if (string.IsNullOrWhiteSpace(sys)) missing.Add("SYS");
            if (string.IsNullOrWhiteSpace(dias)) missing.Add("DIAS");
            if (string.IsNullOrWhiteSpace(mean)) missing.Add("MEAN");
            if (string.IsNullOrWhiteSpace(hr)) missing.Add("HR");
            if (string.IsNullOrWhiteSpace(spo2)) missing.Add("SPO2");
            if (string.IsNullOrWhiteSpace(pulseRate)) missing.Add("PULSE");
            if (string.IsNullOrWhiteSpace(respRate)) missing.Add("RR");

            using (LogHelper.BeginIndent())
            {
                LogHelper.Info($"Vital diagnostics: missingCount={missing.Count}, missingFields={(missing.Count == 0 ? "(none)" : string.Join(", ", missing))}");

                if (missing.Count == 7)
                {
                    LogHelper.Warning("Diagnostic: All mapped vital fields are empty. Hospital API is likely to reject this payload or store nothing useful.");
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(sys) || string.IsNullOrWhiteSpace(dias) || string.IsNullOrWhiteSpace(mean))
                    {
                        LogHelper.Warning("Diagnostic: One or more NIBP values are empty. Some hospital views may require complete SYS/DIAS/MEAN to display blood pressure.");
                    }

                    if (string.IsNullOrWhiteSpace(spo2))
                    {
                        LogHelper.Warning("Diagnostic: SpO2 is empty. If the hospital display requires SpO2, the record may be hidden or partially shown.");
                    }

                    if (string.IsNullOrWhiteSpace(hr) && string.IsNullOrWhiteSpace(pulseRate))
                    {
                        LogHelper.Warning("Diagnostic: Both HR and pulse rate are empty. This is a high-risk payload for hospital validation.");
                    }
                }
            }
        }

        private string FormatDateTime(DateTime value)
        {
            return value == DateTime.MinValue ? "(empty)" : value.ToString("yyyy-MM-dd HH:mm:ss");
        }

        private string PreviewText(string value, int maxLength = 250)
        {
            if (string.IsNullOrEmpty(value)) return "(empty)";
            var normalized = value
                .Replace("\u000B", "<VT>")
                .Replace("\u001C", "<FS>")
                .Replace("\r", "\\r")
                .Replace("\n", "\\n");
            return normalized.Length <= maxLength ? normalized : normalized.Substring(0, maxLength) + "...";
        }

        private (string sys, string dias, string mean, string hr, string spo2, string pulseRate, string respRate) 
            AggregateVitalSignsFromRelatedFiles(
                string patientId, 
                string sys, string dias, string mean, string hr, string spo2, string pulseRate, string respRate)
        {
            if (string.IsNullOrEmpty(patientId) || string.IsNullOrEmpty(_incomingFolder))
                return (sys, dias, mean, hr, spo2, pulseRate, respRate);

            try
            {
                using (LogHelper.BeginIndent())
                {
                    LogHelper.Info($"Searching for related files with PatientId: {patientId}");

                    // ค้นหาไฟล์ในincommingHL7ที่มี PatientId เดียวกัน
                    // รูปแบบ: HL7_<PatientId>_<timestamp>.hl7
                    var pattern = $"HL7_{patientId}_*.hl7";
                    var relatedFiles = Directory.GetFiles(_incomingFolder, pattern)
                        .OrderByDescending(f => f)  // Sort ล่าสุดก่อน
                        .Take(3)  // เอา 3 ไฟล์ล่าสุด
                        .ToList();

                    if (relatedFiles.Count == 0)
                    {
                        LogHelper.Info("No related files found");
                        return (sys, dias, mean, hr, spo2, pulseRate, respRate);
                    }

                    LogHelper.Info($"Found {relatedFiles.Count} related files");

                    // Parse แต่ละไฟล์เพื่อดึง vital signs
                    foreach (var filePath in relatedFiles)
                    {
                        try
                        {
                            var fileContent = File.ReadAllText(filePath);
                            var parsedMessage = ParseHL7Message(fileContent);

                            string GetObsByLabel(params string[] labels)
                            {
                                foreach (var label in labels)
                                {
                                    var obs = parsedMessage.Observations.FirstOrDefault(o =>
                                        string.Equals(o.Label?.Trim(), label, StringComparison.OrdinalIgnoreCase));
                                    if (obs != null && !string.IsNullOrEmpty(obs.Value))
                                        return obs.Value;
                                }
                                return "";
                            }

                            // Merge vital signs: ถ้าค่าปัจจุบันว่าง ใช้จากไฟล์นี้
                            if (string.IsNullOrEmpty(sys)) sys = GetObsByLabel("NBP-S", "NBP-SYS");
                            if (string.IsNullOrEmpty(dias)) dias = GetObsByLabel("NBP-D", "NBP-DIA");
                            if (string.IsNullOrEmpty(mean)) mean = GetObsByLabel("NBP-M", "NBP-MEAN");
                            if (string.IsNullOrEmpty(hr)) hr = GetObsByLabel("HR", "NBP-R");
                            if (string.IsNullOrEmpty(spo2)) spo2 = GetObsByLabel("SPO2-%", "SPO2", "SpO2");
                            if (string.IsNullOrEmpty(pulseRate)) pulseRate = GetObsByLabel("SPO2-R", "HR");
                            if (string.IsNullOrEmpty(respRate)) respRate = GetObsByLabel("RR");

                            // ถ้ารวมค่าครบแล้ว หยุดค้นหา
                            if (!string.IsNullOrEmpty(sys) && !string.IsNullOrEmpty(spo2) && !string.IsNullOrEmpty(hr))
                            {
                                LogHelper.Success($"Aggregated vitals from: {Path.GetFileName(filePath)}");
                                break;
                            }

                            LogHelper.Info($"Checked: {Path.GetFileName(filePath)}");
                        }
                        catch (Exception ex)
                        {
                            LogHelper.Warning($"Error reading related file {Path.GetFileName(filePath)}: {ex.Message}");
                        }
                    }

                    return (sys, dias, mean, hr, spo2, pulseRate, respRate);
                }
            }
            catch (Exception ex)
            {
                LogHelper.Warning($"Error aggregating vital signs: {ex.Message}");
                return (sys, dias, mean, hr, spo2, pulseRate, respRate);
            }
        }

        // Task background สำหรับลบไฟล์เก่า ทุก 2 ชั่วโมง
        private async Task AutoCleanupTask()
        {
            try
            {
                // ลบไฟล์เก่าครั้งแรกทันที
                await CleanupOldFiles(_incomingFolder, daysToKeep: 3);
                await CleanupOldFiles(_successFolder, daysToKeep: 3);
                await CleanupOldFiles(_errorFolder, daysToKeep: 7);

                // ทำซ้ำทุก 2 ชั่วโมง
                while (true)
                {
                    await Task.Delay(TimeSpan.FromHours(2));  // รอ 2 ชั่วโมง
                    
                    try
                    {
                        await CleanupOldFiles(_incomingFolder, daysToKeep: 3);
                        await CleanupOldFiles(_successFolder, daysToKeep: 3);
                        await CleanupOldFiles(_errorFolder, daysToKeep: 7);
                    }
                    catch (Exception ex)
                    {
                        LogHelper.Warning($"Cleanup error: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.Error("AutoCleanupTask error", ex);
            }
        }

        // ลบไฟล์ HL7 ที่เก่าเกินกว่า daysToKeep วัน
        private async Task CleanupOldFiles(string folderPath, int daysToKeep = 3)
        {
            try
            {
                if (!Directory.Exists(folderPath)) return;

                var cutoffDate = DateTime.Now.AddDays(-daysToKeep);
                var directory = new DirectoryInfo(folderPath);
                int deletedCount = 0;
                long deletedSize = 0;

                // ลบไฟล์เก่าจากตัวท่าง folder + subfolder (Bed X/)
                foreach (var file in directory.GetFiles("*.hl7", SearchOption.AllDirectories))
                {
                    if (file.LastWriteTime < cutoffDate)
                    {
                        try
                        {
                            deletedSize += file.Length;
                            file.Delete();
                            deletedCount++;
                        }
                        catch (Exception ex)
                        {
                            LogHelper.Warning($"Failed to delete {file.FullName}: {ex.Message}");
                        }
                    }
                }

                if (deletedCount > 0)
                {
                    LogHelper.Info($"Cleanup: Deleted {deletedCount} files from {Path.GetFileName(folderPath)} " +
                        $"(older than {daysToKeep} days, freed {deletedSize / 1024} KB)");
                }
            }
            catch (Exception ex)
            {
                LogHelper.Error($"Error cleaning up {folderPath}", ex);
            }
        }

        // สร้างข้อความ ACK สำหรับตอบกลับ InforwareG
        private string GenerateHL7Ack()
        {
            var timestamp = DateTime.Now.ToString("yyyyMMddHHmmss");
            var controlId = DateTime.Now.ToString("yyyyMMddHHmmss") + "0001";
            
            return $"\x0B\r" +
                   $"MSH|^~\\&|YM9000||||{timestamp}||ORU^R01|{controlId}|P|2.3\r" +
                   $"MSA|CA|{controlId}\r" +
                   $"\x1C\r";
        }
    }
}
