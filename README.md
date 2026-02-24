# ReceiverHL7Api - HL7 Data Receiver & Forwarder

## 📋 ภาพรวมโปรเจค

**ReceiverHL7Api** เป็น ASP.NET Core Web API ที่ทำหน้าที่รับข้อมูล HL7 จากเครื่อง **InforwareG** ผ่าน TCP/IP connection และส่งต่อไปยัง API ของโรงพยาบาล

### 🎯 หลักการทำงาน

```
InforwareG (Medical Device)
         ↓ (TCP/IP)
   API รับข้อมูล
         ↓
   บันทึกไฟล์ .hl7
         ↓
   Forward → Hospital API
         ↓
    ┌─────────────┬──────────────┐
    ↓             ↓
  ✅ สำเร็จ      ❌ ล้มเหลว
    ↓             ↓
datasuccess/    errorHL7/
```

---

## 📁 โครงสร้างโปรเจค

```
ReceiverHL7Api/
├── Program.cs                    # Entry point & DI configuration
├── appsettings.json              # Base configuration
├── appsettings.Development.json  # Development-specific settings
├── ReceiverHL7Api.csproj         # Project file
├── ReceiverHL7Api.http           # Test endpoints (VS REST Client)
│
├── Controllers/
│   └── HL7Controller.cs          # API endpoints สำหรับรับข้อมูล
│
├── Models/
│   └── HL7Message.cs             # HL7 message data model (มี BedNumber)
│
├── Services/
│   ├── HL7ReceiverService.cs     # TCP Listener, parsing, per-bed folders, cleanup task
│   └── HL7ForwarderService.cs    # Forward ข้อมูลไปโรงพยาบาล (returns processedData on error)
│
├── Helpers/
│   └── LogHelper.cs              # Logging utilities
│
├── incommingHL7/                 # ✅ ไฟล์ดิบที่รับจาก InforwareG (แยกเป็น Bed X/)
├── datasuccess/                  # ✅ ไฟล์ที่ forward สำเร็จ (แยกเป็น Bed X/)
├── errorHL7/                     # ❌ ไฟล์ที่ forward ล้มเหลว (แยกเป็น Bed X/)
└── deviceData/                   # 📱 ไฟล์แยกตามเตียง (Bed X/)
```

---

## 🔍 คำอธิบายแต่ละส่วน

### **Program.cs**
- Configure HTTP server ที่ port 5000
- Register services (DI): `HL7ReceiverService`, `HL7ForwarderService`, logging
- Start TCP listener เพื่อรับข้อมูลจาก InforwareG
- Configure Kestrel server

### **Controllers/HL7Controller.cs**
- `GET /api/health` - Health check endpoint
- `POST /api/hl7/receive` - ถ้ากำหนดให้รับข้อมูลจาก HTTP (ปกติคือ TCP)

### **Services/HL7ReceiverService.cs**
จัดการการรับและประมวลผลข้อมูล HL7

**ขั้นตอนการทำงาน (สรุป):**
1. **TCP Listener** - รับข้อมูล raw HL7 จาก InforwareG
2. **ตรวจจับ End Marker** - เมื่อพบ `\x1C` (FS) ตัวสิ้นสุด
3. **Parse HL7** - แปลงข้อความเป็น `HL7Message` (ตอนนี้มี `BedNumber` ถูกดึงจาก `PV1` เช่น `^5` → 5)
4. **บันทึก Incoming File** - เก็บไฟล์ original แยกเป็น `incommingHL7/Bed {N}/`
5. **Save per-bed deviceData** - เก็บสำเนาใน `deviceData/Bed {N}/` เพื่อดูการเชื่อมต่อ
6. **Extract Vital Signs** - ดึงค่า vital signs (HR, SPO2, BP, RR เป็นต้น) และรวมจากไฟล์ที่เกี่ยวข้องถ้ามี
7. **Forward to Hospital** - ส่งต่อไป hospital API
8. **บันทึก Result File**:
   - ✅ Success → `datasuccess/Bed {N}/`
   - ❌ Error → `errorHL7/Bed {N}/`

**Key Features (updated):**
- Concurrent connections ด้วย Semaphore (configurable)
- Device grouping by bed number (`Bed {N}` folders)
- Background cleanup task: ลบไฟล์เก่าอัตโนมัติ (config: 3 วัน สำหรับ incoming/datasuccess, 7 วัน สำหรับ error)
- AggregateVitalSignsFromRelatedFiles: รวมค่าจากไฟล์ที่มี `PatientId` เดียวกัน (up to 3 latest)
- เมื่อเกิด exception ขณะ forward จะแสดง/คืน `processedData` (ไม่คืน string ว่าง) เพื่อให้ไฟล์ `errorHL7` มีข้อมูลสำหรับ debug

### **Services/HL7ForwarderService.cs**
ส่งต่อข้อมูล HL7 ไปยัง hospital API

**ขั้นตอน (สรุป):**
1. Build HL7 message (สร้าง full request ตามรูปแบบโรงพยาบาล)
2. Create digest (ขณะนี้เป็น fixed value "12345" — ควรเปลี่ยนเป็น MD5/secure hash หากต้องการความสมบูรณ์)
3. Create JSON request
4. POST ไป hospital API
5. Return `(success: bool, processedData: string)` — ถ้าเกิด exception จะคืน `processedData` ที่สร้างได้เพื่อให้บันทึกและ debug

### **Models/HL7Message.cs**
Data structure สำหรับเก็บข้อมูล HL7 ที่ parse แล้ว

```csharp
public class HL7Message
{
    public string RawMessage { get; set; }
    public string MessageType { get; set; }
    public string PatientId { get; set; }
    public string PatientName { get; set; }
    public DateTime ObservationTime { get; set; }
    public List<Observation> Observations { get; set; }
}

public class Observation
{
    public string Label { get; set; }
    public string Value { get; set; }
    public string Unit { get; set; }
}
```

### **Helpers/LogHelper.cs**
Logging utilities สำหรับพิมพ์ข้อมูล console ที่ readable

ฟังก์ชันสำคัญ:
- `Section()` - แสดง section header
- `Info()`, `Success()`, `Warning()`, `Error()`
- `BeginIndent()` - Indent nested logs
- `ConnectionAccepted()`, `MessageForwarded()` - Specific log messages

---

## ⚙️ Configuration

### **appsettings.json**

```json
{
   "HL7Listener": {
   "Port": 2575,
   "IncomingFolder": "incommingHL7",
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
  "HospitalApi": {
    "Url": "http://localhost:9030/api/hl7/receive"
  },
  "Logging": {
    "LogLevel": {
      "Default": "Information"
    }
  }
}
```

### คำอธิบาย Config Keys:
- **Port**: TCP listener port (InforwareG จะเชื่อมต่อที่นี่)
- **IncomingFolder**: เก็บไฟล์ดิบจาก InforwareG
- **SuccessFolder**: เก็บไฟล์ที่ forward สำเร็จ
- **ErrorFolder**: เก็บไฟล์ที่ forward ล้มเหลว
- **DeviceFolder**: เก็บไฟล์แยกตามเครื่อง (optional)
- **MaxConcurrentConnections**: จำนวน connection พร้อมกันสูงสุด
- **ConnectionTimeout**: Timeout per connection (ms)
- **BufferSize**: ขนาด buffer อ่านข้อมูล (bytes)
- **HospitalApi:Url**: URL ของ hospital API target

---

## 📊 Folder Purposes (updated)

- **incommingHL7/**
   - เก็บไฟล์ดิบที่รับจาก InforwareG
   - โครงสร้าง: `incommingHL7/Bed {N}/HL7_<...>.hl7`

- **datasuccess/**
   - ไฟล์ที่ forward สำเร็จ จะถูกเก็บแยกตาม `Bed {N}`
   - โครงสร้าง: `datasuccess/Bed {N}/<HN>_<timestamp>.hl7` หรือ `<timestamp>.hl7` เมื่อไม่มี HN

- **errorHL7/**
   - ไฟล์ที่ forward ล้มเหลว (เก็บเพื่อ debug / retry)
   - โครงสร้าง: `errorHL7/Bed {N}/...` (auto-cleanup หลัง 7 วัน ตามค่า default)

- **deviceData/**
   - เก็บสำเนาไฟล์แยกตามเตียงเพื่อดูการเชื่อมต่อของอุปกรณ์
   - โครงสร้าง: `deviceData/Bed {N}/Bed{N}_<HN>_<timestamp>.hl7`

หมายเหตุ: การจัดหมวดหมู่ตาม `Bed {N}` ช่วยให้ค้นหาและตรวจสอบได้ง่ายขึ้นเมื่อมีหลายเตียง/หลายอุปกรณ์เชื่อมต่อพร้อมกัน
---

## 🚀 วิธีรัน

### **Prerequisites**
- .NET 6.0 หรือสูงกว่า
- TCP port 2575 ว่าง (หรือแก้ไข appsettings.json)
- Hospital API กำลังทำงาน (หรือแก้ไข HospitalApi:Url)

### **Run**

```bash
# Build
dotnet build

# Run
dotnet run

# Output ควรเป็น:
# info: ReceiverHL7Api.Services.HL7ReceiverService[0]
#       HL7ReceiverService Initialization
#       TCP Listener started on port 2575
```

### **ทดสอบ**

ใช้ `ReceiverHL7Api.http` ใน VS Code (REST Client extension):

```http
### Health Check
GET http://localhost:5000/api/health

### Send HL7 (ถ้ารองรับ HTTP endpoint)
POST http://localhost:5000/api/hl7/receive
Content-Type: text/plain

MSH|^~\&|InforwareG|||...
```

---

## 🔄 ขั้นตอน Data Flow (ตัวอย่าง)

1. InforwareG → ส่ง HL7 (OBX segments)
   - ไฟล์ถูกบันทึกไปที่ `incommingHL7/Bed {N}/`

2. API แปลงข้อมูล → ดึง `BedNumber` จาก `PV1` (ถ้ามี) และดึง vital signs

3. ส่งข้อมูลไปยัง Hospital API

4.A หากสำเร็จ (HTTP 200)
   - บันทึกไฟล์ที่ `datasuccess/Bed {N}/`

4.B หากล้มเหลว
   - บันทึกไฟล์ที่ `errorHL7/Bed {N}/` (ไฟล์จะยังมี `processedData` สำหรับ debug)

---

## 🐛 Debug & Troubleshooting

### ❓ ทำไม errorHL7/ ว่างเปล่า?
**Cause:** Exception ใน `ForwardToHospital` → return `(false, "")`

**Fix:** โค้ดได้อัปเดตแล้ว ให้ return `processedData` แทน empty string

### ❓ TCP connection หมด?
**Check:**
- `MaxConcurrentConnections` ใน config
- ใช้ Semaphore เพื่อจำกัดจำนวน concurrent connections

### ❓ ไฟล์ไม่ถูกบันทึก?
**Check:**
- Folder permissions (IncomingFolder, SuccessFolder, ErrorFolder)
- Disk space
- File name format (ตรวจสอบ PatientId ว่างเปล่าหรือไม่)

### ❓ Hospital API ไม่รับข้อมูล?
**Check:**
- `HospitalApi:Url` ถูกต้องหรือไม่
- Hospital API กำลังทำงาน
- Port 9030 เปิดหรือไม่
- Request format ถูกต้องหรือไม่ (JSON structure)

---

## 📝 Important Notes

1. **MLLP Wrapper**: HL7 data ห่อด้วย MLLP characters (`\x0B` + data + `\x1C` + `\x0D`)
   - API จัดการเองตอน parse

2. **Vital Signs Labels**: API ดึงค่าจาก OBX label variants:
   - Blood Pressure: `NBP-S`, `NBP-SYS` (systolic)
   - Heart Rate: `HR`, `NBP-R`
   - SpO2: `SPO2-%`, `SPO2`, `SpO2`

3. **Digest**: ปัจจุบัน fixed value "12345" (ควรอัปเดตเป็น MD5 hash ของข้อมูลจริง)

4. **File Naming**: 
   - Incoming: `HL7_<HN>_<timestamp>.hl7`
   - Success/Error: `<HN>_<timestamp>.hl7`
   - Exception: `HL7__<timestamp>.hl7` (HN ว่าง เมื่อ parse fail)

---

## 🔧 Future Improvements

- [ ] Add database persistence (SQL Server)
- [ ] Add retry mechanism สำหรับ failed forwards
- [ ] Add WebSocket support สำหรับ real-time monitoring
- [ ] Add MD5 digest generation ที่ถูกต้อง
- [ ] Add rate limiting per device
- [ ] Add authentication (API key/JWT)
- [ ] Implement message queue (RabbitMQ) สำหรับ high volume

---

## 📞 Support

สำหรับคำถามหรือปัญหา ตรวจสอบ:
1. Console logs ของ API
2. ไฟล์ใน `incommingHL7/`, `datasuccess/`, `errorHL7/`
3. Configuration ใน `appsettings.json` และ `appsettings.Development.json`
