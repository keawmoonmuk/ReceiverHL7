// Controllers/HL7Controller.cs
// Controller สำหรับให้ client เรียกดูสถานะและไฟล์ HL7 ที่รับมาแล้ว

using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using System.Text;
using System.IO;
using System.Linq;
using System;
using Services;
using ReceiverHL7Api.Helpers;

namespace Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class HL7Controller : ControllerBase
    {
        private readonly ILogger<HL7Controller> _logger;

        // Constructor รับ ILogger สำหรับ logging
        public HL7Controller(ILogger<HL7Controller> logger)
        {
            _logger = logger;
        }

        // GET: api/hl7/status
        // คืนค่าสถานะของ HL7 Receiver API
        [HttpGet("status")]
        public IActionResult GetStatus()
        {
            LogHelper.Info("✅ API Status Check");
            return Ok(new { status = "HL7 Receiver is running", timestamp = DateTime.Now });
        }

        // GET: api/hl7/files
        // คืนรายชื่อไฟล์ HL7 ทั้งหมดในโฟลเดอร์ data
        [HttpGet("files")]
        public IActionResult GetHL7Files()
        {
            try
            {
                var dataFolder = Path.Combine(Directory.GetCurrentDirectory(), "data");
                if (!Directory.Exists(dataFolder))
                {
                    LogHelper.Warning("Data folder not found");
                    return Ok(new { files = new string[0] });
                }

                var files = Directory.GetFiles(dataFolder, "*.hl7")
                    .Select(f => new
                    {
                        name = Path.GetFileName(f),
                        size = new FileInfo(f).Length,
                        created = System.IO.File.GetCreationTime(f)
                    })
                    .OrderByDescending(f => f.created)
                    .ToArray();

                LogHelper.Info($"Retrieved {files.Length} HL7 files");
                return Ok(new { files });
            }
            catch (Exception ex)
            {
                LogHelper.Error("Error getting HL7 files", ex);
                return StatusCode(500, new { error = "Internal server error" });
            }
        }

        // GET: api/hl7/files/{filename}
        // คืนเนื้อหาของไฟล์ HL7 ตามชื่อไฟล์ที่ระบุ
        [HttpGet("files/{filename}")]
        public IActionResult GetHL7File(string filename)
        {
            try
            {
                var dataFolder = Path.Combine(Directory.GetCurrentDirectory(), "data");
                var filePath = Path.Combine(dataFolder, filename);

                if (!System.IO.File.Exists(filePath))
                {
                    LogHelper.Warning($"File not found: {filename}");
                    return NotFound(new { error = "File not found" });
                }

                var content = System.IO.File.ReadAllText(filePath, Encoding.UTF8);
                LogHelper.Info($"Retrieved file: {filename} ({content.Length} bytes)");
                return Ok(new { filename, content });
            }
            catch (Exception ex)
            {
                LogHelper.Error($"Error reading file: {filename}", ex);
                return StatusCode(500, new { error = "Internal server error" });
            }
        }

        // POST: api/hl7/replay-incoming
        // ส่งไฟล์ทั้งหมดใน incommingHL7 ไปยัง API โรงพยาบาล
        [HttpPost("replay-incoming")]
        public async Task<IActionResult> ReplayIncoming([FromServices] HL7ForwarderService forwarder)
        {
            LogHelper.Section("Replaying Incoming HL7 Files");
            var folder = Path.Combine(Directory.GetCurrentDirectory(), "incommingHL7");
            
            if (!Directory.Exists(folder))
            {
                LogHelper.Warning("incommingHL7 folder not found");
                return NotFound(new { error = "incommingHL7 folder not found" });
            }

            var files = Directory.GetFiles(folder, "*.hl7");
            LogHelper.Info($"Found {files.Length} files to replay");
            
            int success = 0, fail = 0;
            using (LogHelper.BeginIndent())
            {
                foreach (var file in files)
                {
                    try
                    {
                        string hl7Data = System.IO.File.ReadAllText(file);
                        var (result, processedData) = await forwarder.ForwardToHospital(hl7Data, null);
                        if (result) success++; else fail++;
                        LogHelper.Info($"File {Path.GetFileName(file)}: {(result ? "✅ Success" : "❌ Failed")}");
                    }
                    catch (Exception ex)
                    {
                        fail++;
                        LogHelper.Error($"Error processing {Path.GetFileName(file)}", ex);
                    }
                }
            }
            
            LogHelper.Success($"Replay Complete: {success} success, {fail} failed");
            return Ok(new { total = files.Length, success, fail });
        }
    }
} 