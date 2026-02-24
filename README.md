# ReceiverHL7Api - HL7 TCP Listener & Forwarding Service

## 📋 ภาพรวมโปรเจกต์

**ReceiverHL7Api** เป็น ASP.NET Core Web API ที่ทำหน้าที่รับข้อมูล HL7 ผ่าน TCP/IP (MLLP Protocol), บันทึกไฟล์ข้อมูลลงเครื่อง, ประมวลผลข้อมูล vital signs และส่งต่อข้อมูลไปยัง External API

โปรเจกต์นี้เป็นตัวอย่างสถาปัตยกรรมสำหรับ:

- การรับข้อมูล HL7 ผ่าน TCP (MLLP)
- การทำ TCP Listener ด้วย .NET
- การจัดเก็บไฟล์แบบแยกสถานะ (success / error)
- การประมวลผลข้อมูลจาก OBX segments
- การส่งต่อข้อมูลไปยัง API ภายนอก
- การจัดการ concurrent connections
- การทำ background cleanup task

> ⚠️ Repository นี้ใช้ configuration ตัวอย่างเท่านั้น  
> ไม่มี production endpoint, internal IP หรือ credential ใด ๆ

---

## 🎯 ภาพรวมการทำงานของระบบ

```
อุปกรณ์ทางการแพทย์ (HL7 over TCP)
            ↓
      TCP Listener
            ↓
      บันทึกไฟล์ .hl7
            ↓
      ประมวลผลข้อมูล
            ↓
      ส่งต่อไปยัง External API
            ↓
   ┌─────────────┬──────────────┐
   ↓             ↓
 สำเร็จ        ล้มเหลว
   ↓             ↓
success/        error/
```

---

## 📁 โครงสร้างโปรเจกต์

```
ReceiverHL7Api/
├── Program.cs
├── appsettings.json
├── appsettings.Development.json
├── Controllers/
├── Models/
├── Services/
├── Helpers/
├── incomingHL7/
├── datasuccess/
├── errorHL7/
└── deviceData/
```

---

## 🔍 คำอธิบายส่วนประกอบหลัก

### 🔹 HL7ReceiverService

ทำหน้าที่:

- เปิด TCP Listener ตาม port ที่กำหนด
- รับข้อมูล HL7 ที่ถูกห่อด้วย MLLP (`0x0B` ... `0x1C 0x0D`)
- แยกและ parse segments เช่น MSH, PID, PV1, OBX
- ดึงข้อมูล vital signs
- บันทึกไฟล์ดิบ (.hl7)
- ส่งข้อมูลต่อไปยัง External API
- ย้ายไฟล์ไป success หรือ error ตามผลลัพธ์
- ทำ background cleanup ลบไฟล์เก่าอัตโนมัติ

---

### 🔹 HL7ForwarderService

ทำหน้าที่:

- สร้าง payload สำหรับส่งออก
- เรียก HTTP POST ไปยัง External API
- คืนค่า success หรือ failure
- เก็บ processed data ไว้เพื่อ debug กรณีล้มเหลว

---

## ⚙️ Configuration

การตั้งค่าทั้งหมดอยู่ใน `appsettings.json`

### ตัวอย่าง Configuration (ปลอดภัยสำหรับ Public)

```json
{
  "HL7Listener": {
    "Port": 2575,
    "IncomingFolder": "incomingHL7",
    "SuccessFolder": "datasuccess",
    "ErrorFolder": "errorHL7",
    "DeviceFolder": "deviceData",
    "MaxConcurrentConnections": 10,
    "ConnectionTimeout": 30000,
    "BufferSize": 4096,
    "Cleanup": {
      "IncomingAndSuccessDays": 3,
      "ErrorDays": 7,
      "CleanupIntervalHours": 2
    }
  },
  "ExternalApi": {
    "Url": "http://localhost:5000/api/receive"
  }
}
```

---

## 🔐 แนวทางด้านความปลอดภัย

เพื่อความปลอดภัย ห้าม commit:

- Production API URL
- Internal IP Address
- Credential หรือ API Key
- Database Connection String

ควร:

- ใช้ Environment Variables
- ใช้ `appsettings.Development.json` สำหรับค่าภายใน
- เพิ่มไฟล์ที่มีข้อมูลสำคัญใน `.gitignore`

ตัวอย่าง:

```
appsettings.Development.json
```

---

## 📂 ความหมายของแต่ละโฟลเดอร์

### incomingHL7/
เก็บไฟล์ HL7 ดิบที่รับเข้ามา

### datasuccess/
เก็บไฟล์ที่ส่งต่อ API สำเร็จ

### errorHL7/
เก็บไฟล์ที่ส่งล้มเหลว เพื่อ debug หรือ retry

### deviceData/
ใช้แยกไฟล์ตามอุปกรณ์หรือเตียง (ถ้ามีการจัดกลุ่ม)

---

## 🚀 วิธีรันโปรเจกต์

### สิ่งที่ต้องมี

- .NET 6.0 หรือสูงกว่า
- TCP port ที่ว่าง (ค่า default คือ 2575)

### คำสั่งรัน

```bash
dotnet build
dotnet run
```

เมื่อรันสำเร็จจะเห็น log เช่น:

```
TCP Listener started on port 2575
```

---

## 🔄 ลำดับการทำงานของข้อมูล

1. อุปกรณ์ส่ง HL7 ผ่าน TCP
2. ระบบตรวจจับ end marker ของ MLLP
3. แปลงข้อความเป็นข้อมูลที่ใช้งานได้
4. บันทึกไฟล์ดิบ
5. ส่งข้อมูลไปยัง External API
6. ย้ายไฟล์ไป success หรือ error

---

## 🧪 การตรวจสอบปัญหา

หากพบปัญหา ให้ตรวจสอบ:

- Console logs
- Port ที่ตั้งค่าไว้
- Permission ของโฟลเดอร์
- External API endpoint สามารถเรียกได้หรือไม่

---

## 🔧 แนวทางพัฒนาต่อในอนาคต

- เพิ่มการบันทึกลงฐานข้อมูล
- เพิ่ม retry mechanism
- เพิ่ม message queue (เช่น RabbitMQ)
- เพิ่ม secure hash/digest
- เพิ่ม authentication (API Key / JWT)
- เพิ่ม rate limiting

---

## 📌 หมายเหตุ

Repository นี้จัดทำขึ้นเพื่อสาธิตสถาปัตยกรรมการรับและส่งต่อข้อมูล HL7 เท่านั้น  
ไม่มีข้อมูล production หรือ infrastructure จริงถูกเปิดเผย