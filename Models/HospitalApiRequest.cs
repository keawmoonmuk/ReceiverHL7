// Models/HospitalApiRequest.cs
// โครงสร้างข้อมูลสำหรับ POST ไปยัง API โรงพยาบาล

namespace Models
{
    // ใช้สำหรับส่งข้อมูล HL7 ไปยัง API โรงพยาบาล
    public class HospitalApiRequest
    {
        public string data { get; set; } = ""; // HL7 ข้อมูลที่ส่ง
        public string digest { get; set; } = ""; // MD5 digest สำหรับตรวจสอบความถูกต้อง
    }
} 