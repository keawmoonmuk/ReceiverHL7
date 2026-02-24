namespace Models
{
    // ข้อมูล HL7 ที่แปลงแล้ว (ใช้ในระบบภายใน)
    public class HL7Message
    {
        public string MessageType { get; set; } = ""; // ประเภทข้อความ HL7 (เช่น ORU^R01)
        public string PatientId { get; set; } = ""; // รหัสผู้ป่วย
        public string PatientName { get; set; } = ""; // ชื่อผู้ป่วย
        public string Location { get; set; } = ""; // ตำแหน่ง/หอผู้ป่วย (PV1 segment)
        public int BedNumber { get; set; } = 0; // เลขเตียง (ดึงจาก PV1 เช่น ^5 → 5)
        public DateTime ObservationTime { get; set; } // เวลาที่สังเกตการณ์
        public List<HL7Observation> Observations { get; set; } = new(); // รายการผลตรวจ
        public string RawMessage { get; set; } = ""; // ข้อความ HL7 ดิบ
    }

    // ผลตรวจแต่ละรายการใน HL7
    public class HL7Observation
    {
        public string Label { get; set; } = ""; // ชื่อผลตรวจ
        public string Value { get; set; } = ""; // ค่าผลตรวจ
        public string Unit { get; set; } = ""; // หน่วย
        public DateTime Timestamp { get; set; } // เวลาที่บันทึกผลตรวจ
    }
} 