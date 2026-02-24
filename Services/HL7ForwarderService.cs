// Services/HL7ForwarderService.cs
// Service สำหรับส่งข้อมูล HL7 ไปยัง API โรงพยาบาล

using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using Models;
using ReceiverHL7Api.Helpers;

namespace Services
{
    public class HL7ForwarderService
    {
        private readonly ILogger<HL7ForwarderService> _logger; // สำหรับบันทึก log
        private readonly HttpClient _httpClient; // ใช้สำหรับ POST ข้อมูล
        private readonly string _hospitalApiUrl; // URL API โรงพยาบาล (อ่านจาก config)

        // Constructor รับ logger และ config, เตรียม HttpClient
        public HL7ForwarderService(ILogger<HL7ForwarderService> logger, IConfiguration config)
        {
            _logger = logger;
            _httpClient = new HttpClient();
            _httpClient.Timeout = TimeSpan.FromSeconds(30); // เพิ่ม timeout 30 วินาที
            _hospitalApiUrl = config.GetValue<string>("HospitalApi:Url") ?? throw new Exception("HospitalApi:Url not configured");
        }

        // รับ HL7 string และ optional digest → ปรับ HN → สร้าง digest (ถ้าไม่มี) → ส่ง JSON ไป API โรงพยาบาล
        // คืนค่า true ถ้าส่งสำเร็จ, false ถ้าไม่สำเร็จ
        public async Task<(bool success, string processedData)> ForwardToHospital(
            string hl7Data,
            string? digest = null,
            string? hn = null,
            string? sys = null,
            string? dias = null,
            string? hr = null,
            string? spo2 = null,
            string? patientName = null,
            string? mean = null,
            string? pulseRate = null,
            string? respRate = null,
            string? venMean = null,
            string? timestamp = null
        )
        {
            string processedData = ""; // Initialize ที่นอก try-catch เพื่อให้ catch ได้ใช้
            try
            {
                using (LogHelper.BeginIndent())
                {
                    LogHelper.Section("Forwarding HL7 to Hospital");
                    
                    // Step 1: Build HL7 message
                    LogHelper.Info("Building HL7 message...");
                    processedData = BuildHL7MessageFull(
                        hn ?? "", patientName ?? "", sys ?? "", dias ?? "", mean ?? "",
                        hr ?? "", spo2 ?? "", pulseRate ?? "", respRate ?? "", venMean ?? "", timestamp ?? ""
                    );
                    
                    // Step 2: Create digest
                    string digestToSend = "12345"; // Fixed digest for now
                    LogHelper.Info($"Digest: {digestToSend}");
                    
                    // Step 3: Create JSON request
                    LogHelper.Info("Creating JSON request...");
                    var request = new HospitalApiRequest { data = processedData, digest = digestToSend };
                    var json = JsonSerializer.Serialize(request);
                    var content = new StringContent(json, Encoding.UTF8, "application/json");
                    
                    // Step 4: POST to hospital
                    LogHelper.Info($"Posting to hospital API: {_hospitalApiUrl}");
                    var response = await _httpClient.PostAsync(_hospitalApiUrl, content);
                    string responseBody = await response.Content.ReadAsStringAsync();
                    
                    if (response.IsSuccessStatusCode)
                    {
                        LogHelper.MessageForwarded(_hospitalApiUrl, (int)response.StatusCode);
                        return (true, processedData);
                    }
                    else
                    {
                        LogHelper.Warning($"Hospital API returned: {(int)response.StatusCode} {response.ReasonPhrase}");
                        return (false, processedData);  //  ส่ง processedData ที่สร้างได้
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.Error("Error forwarding to hospital", ex);
                return (false, processedData);  // ส่ง processedData แม้ว่า processedData อาจจะเก็บข้อมูลบางส่วน
            }
        }

        // แปลง HL7 string ให้ตรงกับรูปแบบโรงพยาบาล (mapping HN เป็น Char7, รองรับ mapping อื่นในอนาคต)
        private string ConvertToHospitalFormat(string hl7Data)
        {
            LogHelper.Info("[HL7ForwarderService] ConvertToHospitalFormat called");
            LogHelper.Info("convert data hl7 to hospital format: " + hl7Data);
            var lines = hl7Data.Split('\r');
            var processedLines = new List<string>();

            foreach (var line in lines)
            {
                if (line.StartsWith("PID"))
                {
                    var segments = line.Split('|');
                    if (segments.Length > 3)
                    {
                        // Pad HN (PID-3) เป็น 7 ตัวอักษร (ซ้ายมือ)
                        var hn = segments[3]?.Trim() ?? "";
                        segments[3] = hn.PadLeft(7, ' ');
                    }
                    processedLines.Add(string.Join("|", segments));
                }
                else
                {
                    // TODO: mapping/เติม field อื่นๆ ตามตัวอย่างโรงพยาบาล 
                    processedLines.Add(line);
                }
            }

            // TODO: mapping เพิ่มเติม เช่น เปลี่ยนรหัส, เติม field, ปรับ segment ฯลฯ

            return string.Join("\r", processedLines);
        }

        // สร้าง MD5 hash ของ HL7 string สำหรับ digest
        private string GenerateMD5Hash(string input)
        {
            using (var md5 = MD5.Create())
            {
                byte[] inputBytes = Encoding.UTF8.GetBytes(input);
                byte[] hashBytes = md5.ComputeHash(inputBytes);
                return Convert.ToHexString(hashBytes).ToLower();
            }
        }
        public string BuildHL7MessageFull(
        string hn, string patientName, string sys, string dias, string mean, string hr, string spo2, string pulseRate, string respRate, string venMean, string timestamp, string obrId = "1", string deviceId = "Meditop^00A037002785300C^EUI-64", string observationId = "182777000^monitoring of patient^SCT", string? obrDate = null)
        {
            LogHelper.Info($"[BuildHL7MessageFull] called with hn={hn}, patientName={patientName}, sys={sys}, dias={dias}, mean={mean}, hr={hr}, spo2={spo2}, pulseRate={pulseRate}, respRate={respRate}, venMean={venMean}, timestamp={timestamp}, obrId={obrId}, deviceId={deviceId}, observationId={observationId}, obrDate={obrDate}");
            
            // แปลง timestamp เป็นรูปแบบ Mindray
            string mindrayTimestamp = DateTime.Now.ToString("yyyyMMddHHmmss.0000+0700");
            obrDate = mindrayTimestamp; // ใช้ mindrayTimestamp เสมอ
            
            // ฟังก์ชันสำหรับแปลงค่า null/ว่าง เป็น 0
            string ConvertToNumeric(string value)
            {
                if (string.IsNullOrWhiteSpace(value) || value.Trim().ToLower() == "null")
                    return "";
                return value.Trim();
            }
            
            // แปลงค่าต่างๆ
            string sysValue = ConvertToNumeric(sys);
            string meanValue = ConvertToNumeric(mean);
            string diasValue = ConvertToNumeric(dias);
            string pulseRateValue = ConvertToNumeric(pulseRate);
            string spo2Value = ConvertToNumeric(spo2);
            string respRateValue = ConvertToNumeric(respRate);
            string hrValue = ConvertToNumeric(hr);
            
            LogHelper.Info($"[BuildHL7MessageFull] Converted values: sys={sysValue}, mean={meanValue}, dias={diasValue}, pulseRate={pulseRateValue}, spo2={spo2Value}, respRate={respRateValue}, hr={hrValue}");
            
            var hl7Lines = new List<string>
            {
                $"MSH|^~\\&|{deviceId}|Meditop|||{mindrayTimestamp}||ORU^R01^ORU_R01|{obrId}|P|2.6|||AL|NE|||||IHE_PCD_001^IHE PCD^1.3.6.1.4.1.19376.1.6.1.1.1^ISO",
                $"PID|||{hn}^^^Hospital^PI||{patientName}^^^^^^L|||||unknownrace",
                "PV1||I|Sicu^^A8^^^^^^00-0F-14-37-A7-CC",
                $"OBR|{obrId}|{obrId}^{deviceId}|{obrId}^{deviceId}|{observationId}|||{obrDate}",
                // Vital Signs หลัก (8 segments)
                $"OBX|1|NM|150021^MDC_PRESS_BLD_NONINV_SYS^MDC|1.1.9.150021|{sysValue}|266016^MDC_DIM_MMHG^MDC|||||R|||{obrDate}|||^APERIODIC|000F14049B37A7CC^BIG_DIPPER^000F14049B37A7CC^EUI-64",
                $"OBX|2|NM|150023^MDC_PRESS_BLD_NONINV_MEAN^MDC|1.1.9.150023|{meanValue}|266016^MDC_DIM_MMHG^MDC|||||R|||{obrDate}|||^APERIODIC",
                $"OBX|3|NM|150022^MDC_PRESS_BLD_NONINV_DIA^MDC|1.1.9.150022|{diasValue}|266016^MDC_DIM_MMHG^MDC|||||R|||{obrDate}|||^APERIODIC",
                $"OBX|4|NM|149546^MDC_PULS_RATE_NON_INV^MDC|1.1.9.149546|{pulseRateValue}|264864^MDC_DIM_BEAT_PER_MIN^MDC|||||R|||{obrDate}|||^APERIODIC",
                $"OBX|5|NM|150456^MDC_PULS_OXIM_SAT_O2^MDC|1.3.1.150456|{spo2Value}|262688^MDC_DIM_PERCENT^MDC|||||R|||{mindrayTimestamp}",
                $"OBX|6|NM|149530^MDC_PULS_OXIM_PULS_RATE^MDC|1.3.1.149530|{pulseRateValue}|264864^MDC_DIM_BEAT_PER_MIN^MDC|||||R|||{mindrayTimestamp}",
                $"OBX|7|NM|150488^MDC_BLD_PERF_INDEX^MDC|1.3.1.150488|0.73|262688^MDC_DIM_PERCENT^MDC|||||R|||{mindrayTimestamp}",
                $"OBX|8|NM|151578^MDC_TTHOR_RESP_RATE^MDC|1.7.1.151578|{respRateValue}|264928^MDC_DIM_RESP_PER_MIN^MDC|||||R|||{mindrayTimestamp}",
                // ECG Parameters (8 segments) - ใช้ค่า default หรือ 0
                $"OBX|9|NM|148066^MDC_ECG_V_P_C_RATE^MDC|1.7.2.148066|0|264864^MDC_DIM_BEAT_PER_MIN^MDC|||||R|||{mindrayTimestamp}",
                $"OBX|10|NM|108^MNDRY_ECG_PAUSE_RATE^99MNDRY|1.7.2.108|0|264864^MDC_DIM_BEAT_PER_MIN^MDC|||||R|||{mindrayTimestamp}",
                $"OBX|11|NM|352^MNDRY_ECG_VPB_RATE^99MNDRY|1.7.2.352|0|264864^MDC_DIM_BEAT_PER_MIN^MDC|||||R|||{mindrayTimestamp}",
                $"OBX|12|NM|579^MNDRY_ECG_RHY_V_P_C_CPLT_RATE^99MNDRY|1.7.2.579|0|264864^MDC_DIM_BEAT_PER_MIN^MDC|||||R|||{mindrayTimestamp}",
                $"OBX|13|NM|580^MNDRY_ECG_RHY_MISSB_RATE^99MNDRY|1.7.2.580|0|264864^MDC_DIM_BEAT_PER_MIN^MDC|||||R|||{mindrayTimestamp}",
                $"OBX|14|NM|581^MNDRY_ECG_BEAT_V_P_C_RonT_RATE^99MNDRY|1.7.2.581|0|264864^MDC_DIM_BEAT_PER_MIN^MDC|||||R|||{mindrayTimestamp}",
                $"OBX|15|NM|148216^MDC_ECG_SV_BEATS^MDC|1.7.2.148216|4|262656^MDC_DIM_DIMLESS^MDC|||||R|||{mindrayTimestamp}",
                $"OBX|16|NM|147842^MDC_ECG_HEART_RATE^MDC|1.7.4.147842|{hrValue}|264864^MDC_DIM_BEAT_PER_MIN^MDC|||||R|||{mindrayTimestamp}"
            };
            LogHelper.Info($"[BuildHL7MessageFull] HL7 string generated (first 200 chars): {string.Join("\\r", hl7Lines).Substring(0, Math.Min(200, string.Join("\\r", hl7Lines).Length))}");
            return string.Join("\r", hl7Lines);
        }
    }
}